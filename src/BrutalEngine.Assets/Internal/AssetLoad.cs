using System;
using System.Collections.Generic;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Assets.Internal;

/// <summary>Who has an <see cref="AssetLoad"/>. Only <see cref="AssetWorkers"/> changes it, under its lock.</summary>
internal enum AssetLoadStage
{
    /// <summary>The thread that made it, or took it back.</summary>
    Owned,

    /// <summary>The queue of the workers. It can be taken back at once.</summary>
    Queued,

    /// <summary>A worker. It comes back when that one is done with it.</summary>
    Started,

    /// <summary>The list of results, until the owner thread takes it.</summary>
    Arrived,
}

/// <summary>
/// One load of an asset, in two steps: reading its content (<see cref="Read"/>), and calling its loader
/// (<see cref="CallLoader"/>). It has everything the steps need, and carries what came of them.
/// </summary>
/// <remarks>
/// <para>
/// No step throws. After the second one, exactly one of <see cref="Asset"/>, <see cref="Error"/> and <see cref="Exception"/>
/// is set; after the first one, only when that failed, and the second does nothing then.
/// </para>
/// <para>
/// An asset that comes from a source needs two loads. The first one is its import, which ends with
/// <see cref="Imported"/> set instead of an object, or with one of the other two, and never calls the loader. The second one
/// has what was imported.
/// </para>
/// <para>
/// A load that has a <see cref="Cancellation"/> can be cancelled at any time. It looks at the token before each step, and
/// between reading and decompressing, and does nothing more once that is cancelled. What came of it by then is still there.
/// </para>
/// <para>
/// It needs nothing of the asset database, so any thread can run a step, and the two steps can run on different threads,
/// one after the other.
/// </para>
/// </remarks>
/// <param name="pack">The pack that has the asset, or <see langword="null"/> when there is a <paramref name="source"/>.</param>
/// <param name="index">
/// The asset's entry in <paramref name="pack"/>. It is uncompressed when <paramref name="loader"/> takes its content as a stream.
/// </param>
/// <param name="loader">The loader of the entry's kind.</param>
/// <param name="dependencies">What the loader is given of the entry's dependencies: all of them, and no others.</param>
/// <param name="log">Gets one <see cref="LogLevel.Error"/> line, with the stack, when the loader throws.</param>
/// <param name="source">What the load needs of an asset that comes from a source; <see langword="null"/> for one in a pack.</param>
internal sealed class AssetLoad(
    AssetPack? pack, int index, LoaderSlot loader, LoadedDependencies dependencies, LogCategory log, SourceLoad? source = null)
{
    // The content for a loader that takes bytes, between the two steps.
    private ReadOnlyMemory<byte> _data;

    private CancellationToken Token => Cancellation?.Token ?? CancellationToken.None;

    // Nobody gets to see it, because the asset is gone.
    private EngineError Stopped => new(ErrorKind.Cancelled, $"asset {Id}: its load was cancelled");

    /// <summary>The asset's id.</summary>
    internal AssetId Id { get; } = source?.Id ?? pack!.GetEntry(index).Id;

    /// <summary>
    /// Whether it's the first load of an asset from a source, which calls the importer, and never the loader.
    /// </summary>
    internal bool IsImport => source is not null && source.Imported is null;

    /// <summary>What the import made, once it has succeeded. Whoever takes the result keeps it for the second load.</summary>
    internal ImportedContent? Imported { get; private set; }

    /// <summary>
    /// What the load is made for, which only the owner thread uses: once it's cancelled, the database finds that asset by its
    /// id no more, or a later one. <see langword="null"/> for a load without a database.
    /// </summary>
    internal AssetRecord? Record { get; init; }

    /// <summary>
    /// The source of the loader's token, for a load that is handed over. Whoever takes its result disposes it, once no step
    /// runs any more; that of a load which no worker has started has nothing to dispose. <see langword="null"/> for a load
    /// that nothing can cancel.
    /// </summary>
    internal CancellationTokenSource? Cancellation { get; init; }

    /// <summary>
    /// Whether <see cref="Cancel"/> was called. Only for the owner thread, which decides by this what becomes of the result:
    /// the steps may have ended before they could see the token.
    /// </summary>
    internal bool IsCancelled { get; private set; }

    /// <summary>Who has it.</summary>
    internal AssetLoadStage Stage { get; set; }

    /// <summary>
    /// How many bytes it counts while it's on its way: the stored and the uncompressed length of its content, and 0 for a
    /// loader that takes a stream, for which nothing is read. Also 0 for a source: how much its import gives shows only
    /// when it returns, and the load after that reads nothing.
    /// </summary>
    internal long Size { get; } =
        source is not null || loader.Traits.Content == AssetContentMode.Stream ? 0 : pack!.GetEntry(index).StoredLength + pack.GetEntry(index).Length;

    /// <summary>
    /// How many bytes it counts now: its <see cref="Size"/> from when a worker starts it until its result is done with, and
    /// those of <see cref="Imported"/> from when the import has returned; otherwise 0. Only <see cref="AssetWorkers"/> changes it, under its lock.
    /// </summary>
    internal long InFlightBytes { get; set; }

    /// <summary>
    /// Its node for the queue of the workers and for the list of results, made when it's handed over. Once it has come back,
    /// the node is empty, so that a queue which still has the node doesn't keep the load's object alive.
    /// </summary>
    internal LinkedListNode<AssetLoad?>? Arrival { get; set; }

    /// <summary>The object the loader made. Whoever takes it releases it through the loader.</summary>
    internal object? Asset { get; private set; }

    /// <summary>
    /// The source of a loader that takes a stream, which whoever takes the object ends once that is released. When the load
    /// fails, it has ended already. <see langword="null"/> for a loader that takes bytes.
    /// </summary>
    internal AssetContentSource? Content { get; private set; }

    /// <summary>
    /// The error of the pack or of the loader, as it was given; <see cref="ErrorKind.Unavailable"/> when the pack is disposed;
    /// <see cref="ErrorKind.Unspecified"/> when the loader threw, or returned <see langword="null"/> as its object;
    /// <see cref="ErrorKind.Cancelled"/> when the load noticed that it was cancelled.
    /// </summary>
    internal EngineError? Error { get; private set; }

    /// <summary>
    /// An exception that isn't the loader's: from the pack's own stream, or from the log call for a loader's exception. It
    /// is for whoever asked for the load.
    /// </summary>
    internal Exception? Exception { get; private set; }

    /// <summary>
    /// Reads and checks the content for a loader that takes bytes, into a buffer of its size, or makes the source for one that
    /// takes a stream.
    /// </summary>
    internal void Read() => Run(reads: true);

    /// <summary>Whether nothing has come of it yet. After <see cref="Read"/>, the loader is still to be called then.</summary>
    internal bool IsOpen => Asset is null && Error is null && Exception is null && Imported is null;

    /// <summary>
    /// Cancels the load, on the owner thread, while another thread may run a step. This calls what the loader has registered
    /// with the token.
    /// </summary>
    /// <exception cref="AggregateException">What that threw. The load is cancelled all the same.</exception>
    internal void Cancel()
    {
        IsCancelled = true;
        Cancellation!.Cancel();
    }

    /// <summary>
    /// Runs what a worker does of a load: everything for a loader that runs on workers, and only the reading for one that
    /// runs on the owner thread.
    /// </summary>
    internal void RunOnWorker()
    {
        Read();
        if (loader.Traits.Thread == AssetLoadThread.Worker)
        {
            CallLoader();
        }
    }

    /// <summary>
    /// Calls the loader, unless reading failed or it was called already. The buffer is let go of either way.
    /// </summary>
    internal void CallLoader()
    {
        if (IsOpen)
        {
            Run(reads: false);
        }

        _data = default;
    }

    private void Run(bool reads)
    {
        try
        {
            if (Token.IsCancellationRequested)
            {
                Error = Stopped;
            }
            else if (reads)
            {
                ReadContent();
            }
            else
            {
                MakeAsset();
            }
        }
#pragma warning disable CA1031 // Nothing is lost: the exception goes to whoever asked for the load, which can be on another thread (docs/design/assets.md section 5).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Exception = exception;
        }

        if (Error is not null || Exception is not null)
        {
            // The loader may have kept it.
            Content?.Release();
        }
    }

    private void ReadSource(SourceLoad from)
    {
        if (from.Imported is not ImportedContent content)
        {
            Result<ImportedContent> made = from.Importer.Import(from.Id, from.Asset, Token);
            Imported = made.GetValueOrDefault(null!);
            Error = made.IsSuccess ? null : made.Error;
        }
        else if (loader.Traits.Content == AssetContentMode.Stream)
        {
            Content = new AssetContentSource(from.Id, content.Data);
        }
        else
        {
            _data = content.Data;
        }
    }

    private void ReadContent()
    {
        if (source is not null)
        {
            ReadSource(source);
            return;
        }

        try
        {
            if (loader.Traits.Content == AssetContentMode.Stream)
            {
                // Reads nothing: this only checks that the pack isn't disposed.
                Content = new AssetContentSource(pack!, index);
                pack!.ReadView(0, []);
                return;
            }

            // Opening the pack checked that Length is at most Array.MaxLength.
            byte[] data = GC.AllocateUninitializedArray<byte>((int)pack!.GetEntry(index).Length);
            _data = data;
            if (pack.ReadUnlessCancelled(index, data, Token).TryGetError(out EngineError unread))
            {
                Error = unread;
            }
        }
        catch (ObjectDisposedException)
        {
            Error = new EngineError(
                ErrorKind.Unavailable,
                $"asset {Id}: its content can't be read, because its pack {pack!.Name}, or the pack's stream, is disposed");
        }
    }

    private void MakeAsset()
    {
        (AssetKind kind, string name) = source is not null
            ? (source.Asset.Kind, source.Asset.Path.RelativePath)
            : (pack!.GetEntry(index).Kind, pack.GetEntry(index).Path ?? Id.ToString());
        AssetLoadContext context = new(Id, kind, name, _data.Span, Content, dependencies.Ids, dependencies, Token);
        try
        {
            Result<object> made = loader.Load(in context);
            if (made.TryGetError(out EngineError error))
            {
                Error = error;
                return;
            }

            Asset = made.Value;
            if (Asset is null)
            {
                Error = new EngineError(
                    ErrorKind.Unspecified, $"asset {Id}: its loader {loader.LoaderType} returned null as the loaded object");
            }
        }
        catch (OperationCanceledException) when (Token.IsCancellationRequested)
        {
            // Whichever token it names: a loader can have linked its own to this one.
            Error = Stopped;
        }
#pragma warning disable CA1031 // A loader is the game's code, and its bugs fail one asset (docs/design/assets.md section 4): any exception becomes the asset's error, and is logged.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            log.Error($"Asset {Id} failed to load, because its loader {loader.LoaderType} threw: {ExceptionText.Full(exception)}");
            Error = new EngineError(
                ErrorKind.Unspecified, $"asset {Id}: its loader {loader.LoaderType} threw: {ExceptionText.Message(exception)}");
        }
    }
}
