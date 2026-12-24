using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// What an importer is given for one import: which source it imports, with which settings and within which limits, and
/// what it may read; and where it hands over what it made (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>
/// <para>
/// Only this library creates contexts, one per import. An importer uses its context only during the
/// <see cref="IImporter.Import"/> call it is passed to, on the thread of that call: a context isn't thread-safe.
/// </para>
/// <para>
/// <b>Reads.</b> <see cref="ReadSource"/> and <see cref="ReadFile"/> read a whole file into new memory, which belongs to
/// the caller: the context keeps no file contents. <see cref="ResolveAsset"/> reads the sidecar of another source, and
/// <see cref="ListDirectory"/> the entries of a directory. Each file they read or refuse for its length, each directory
/// they list, and each path where they didn't find what they looked for is recorded as an <see cref="ImportRead"/>, once
/// however often it is read. What is recorded is what the outputs depend on, so an import that asked for something and
/// never got it fails, even when the importer returns success: <see cref="ReadFile"/> says when.
/// </para>
/// <para>
/// <b>Limits.</b> A successful <see cref="ReadSource"/> or <see cref="ReadFile"/> costs its bytes of
/// <see cref="ImportLimits.MaxReadBytes"/>, every time the file is read; a failed one costs none, so a file that is too
/// long for what is left doesn't stop a shorter one after it. The other two cost no bytes. Each <see cref="ReadFile"/>,
/// <see cref="ResolveAsset"/> and <see cref="ListDirectory"/> costs one of <see cref="ImportLimits.MaxReadFiles"/> as soon
/// as it asks the file system for the file or the directory, whatever comes of it. One that is refused before that costs
/// none, and neither does <see cref="ReadSource"/>.
/// </para>
/// <para>
/// <b>Changes.</b> What is read again must still be what it was. If a file has other bytes, a directory has other entries,
/// or either is gone or has appeared since, the read fails, because the outputs would mix two versions; the record stays
/// as it was.
/// </para>
/// <para>
/// <b>Outputs.</b> <see cref="AddOutput"/> takes what the import made, <see cref="GetOutputId"/> gives an output's id, and
/// <see cref="Report"/> takes what people should know about the source. What is the importer's mistake, such as a name that
/// no output can have, throws; what comes from the source, such as too many outputs, is a failure.
/// </para>
/// <para>
/// <b>The end.</b> The context is closed once <see cref="IImporter.Import"/> has returned or thrown. Every method then
/// throws, so an importer that kept its context, or a thread that it left behind, can't change what the import made. A call
/// that such a thread is making at that moment is finished first and counts, and the run waits for it. Only the data of an
/// output can still change, because it isn't copied. On a thread that the importer started, nobody catches the
/// <see cref="InvalidOperationException"/>, and it ends the process: wait for every thread you start, and catch what it
/// throws.
/// </para>
/// <para><b>Allocation.</b> Every method may allocate; the properties don't.</para>
/// </remarks>
public sealed class ImportContext
{
    // A read's first buffer. What a stream claims about its length is believed no further than this until its bytes come.
    private const int FirstBufferBytes = 64 * 1024;

    private readonly VirtualFileSystem _files;
    private readonly ReadRecorder _reads;

    // What the reads so far have cost of MaxReadBytes and MaxReadFiles.
    private long _readBytes;
    private int _readFiles;

    // Held during each call, so that closing waits for one that a thread of the importer is still making.
    private readonly Lock _calls = new();
    private bool _isClosed;

    // What the importer asked for, in that order: null once it has its answer, until then the first failure it was told. Each
    // of these calls cost one of MaxReadFiles, except for the source's, so there is no more here than that and one.
    private readonly OrderedDictionary<(VfsPath Path, FileRole Role), EngineError?> _asked = [];

    // The first path of a call that was refused and had no answer before, because the import is cancelled or has no reads
    // left. Neither passes, so there is none later, and no call after it can come before it in the order.
    private (VfsPath Path, EngineError Failure)? _refused;

    /// <summary>Creates the context of one import.</summary>
    /// <param name="files">Where files are read from.</param>
    /// <param name="reads">Where they are recorded.</param>
    /// <param name="sourcePath">The source's path.</param>
    /// <param name="id">The id of the source's main asset.</param>
    /// <param name="settings">The settings as <see cref="IImporter.NormalizeSettings"/> gave them.</param>
    /// <param name="limits">The limits, checked here.</param>
    /// <param name="sidecar">The assets in the source's sidecar, the main one with <paramref name="id"/> first.</param>
    /// <param name="mainKind">The importer's <see cref="ImporterInfo.MainKind"/>.</param>
    /// <param name="allowNewOutputs">Whether an output that isn't in the sidecar gets an id.</param>
    /// <param name="cancellationToken">Cancelled when the import's result is no longer wanted.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is outside its range. The exception names its property.</exception>
    internal ImportContext(
        VirtualFileSystem files,
        ReadRecorder reads,
        VfsPath sourcePath,
        AssetId id,
        JsonElement settings,
        ImportLimits limits,
        IReadOnlyList<AssetMetaEntry> sidecar,
        AssetKind mainKind,
        bool allowNewOutputs,
        CancellationToken cancellationToken)
    {
        limits.Validate();
        _files = files;
        _reads = reads;
        SourcePath = sourcePath;
        Id = id;
        Settings = settings;
        Limits = limits;
        Outputs = new OutputCollector(sidecar, mainKind, allowNewOutputs, limits);
        CancellationToken = cancellationToken;
    }

    /// <summary>Gets the path of the source being imported.</summary>
    /// <value>A <c>res://</c> path.</value>
    public VfsPath SourcePath { get; }

    /// <summary>Gets the id of the source's main asset, the output named <c>""</c>.</summary>
    /// <value>The id in the source's <c>.meta</c> sidecar.</value>
    public AssetId Id { get; }

    /// <summary>Gets the importer's settings for this source.</summary>
    /// <value>
    /// A JSON object in the canonical form <see cref="IImporter.NormalizeSettings"/> gives, at the importer's current
    /// <see cref="ImporterInfo.SettingsVersion"/>. A setting that has its default value is left out.
    /// </value>
    public JsonElement Settings { get; }

    /// <summary>Gets the limits of this import.</summary>
    /// <value>Limits that are each inside their range.</value>
    public ImportLimits Limits { get; }

    /// <summary>
    /// Gets the token that is cancelled when the import's result is no longer wanted. An importer with long work checks
    /// it, and stops early with <see cref="ErrorKind.Cancelled"/>.
    /// </summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Gets what the import has made so far, for whoever runs it.</summary>
    internal OutputCollector Outputs { get; }

    /// <summary>Reads the source: the file at <see cref="SourcePath"/>.</summary>
    /// <returns>
    /// Its bytes, read again on every call; or a failure, as <see cref="ReadFile"/> returns it. The source is also held to
    /// <see cref="ImportLimits.MaxSourceBytes"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    /// What <see cref="ReadFile"/> says about the length a stream claims, and about exceptions, holds here too.
    /// </para>
    /// <para>
    /// An import that asked for its source's bytes, here or with <see cref="ReadFile"/>, and never got them fails with the
    /// first failure it was told, also when the importer returns success. One that tries again and gets them doesn't.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    public Result<ReadOnlyMemory<byte>> ReadSource()
    {
        using Lock.Scope call = Enter();
        return Read(SourcePath, FileRole.Source);
    }

    /// <summary>Reads another file the source needs, such as an image that a tileset names.</summary>
    /// <param name="path">The file's path. Only <c>res://</c> files can be read in an import.</param>
    /// <returns>
    /// The file's bytes, in memory that belongs to the caller; or a failure:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.NotFound"/>, the file system's own: there is no file at the path (nothing, or a directory), or
    /// nothing is mounted at <c>res://</c>. Recorded as <see cref="ImportReadKind.Absent"/>, because the import may give
    /// something else once the file is there.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: the path isn't a <c>res://</c> one, or the import has made the
    /// <see cref="ImportLimits.MaxReadFiles"/> reads it may. A failure and not an exception, because both can come from a
    /// source. The file isn't opened, and nothing is recorded.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: the file is longer than what is left of
    /// <see cref="ImportLimits.MaxReadBytes"/>, or than <see cref="Array.MaxLength"/>. The message names the file's length
    /// and the tightest limit. A file whose stream knows its length is refused before it is read, any other one as soon
    /// as one byte too many has come. Recorded with that length and without a hash.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Unavailable"/>, "... changed during the import": the path was read before, and what is there
    /// now isn't what was there then.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Cancelled"/>: the <see cref="CancellationToken"/> was cancelled before the read. The file isn't
    /// opened, and nothing is recorded. A read that has begun isn't stopped.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.Io"/> when reading or closing the file fails, and any other failure to open it as the file
    /// system gives it, such as <see cref="ErrorKind.Unavailable"/>. Nothing is recorded: it says nothing about the file.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// <para>
    /// The length a stream claims can only refuse a file. What is returned, counted and recorded are the bytes that come
    /// until its end, which is the first read that gives none.
    /// </para>
    /// <para>
    /// An importer that is told a failure may go on without the file only when it is missing or too long, because that is
    /// recorded, or when another call of this method gets it, before or after. Otherwise the import fails with the first such
    /// failure, also when the importer returns success: its outputs were made without the file, and nothing would import the
    /// source again once the file can be read. That something else reads the path isn't enough: <see cref="ResolveAsset"/>,
    /// or the run itself, which reads the source and its sidecar. Dropping the failure for another scheme than
    /// <c>res://</c> is fine, because no import can read such a path.
    /// </para>
    /// <para>
    /// An exception of the file's stream other than an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/> isn't turned into a failure, and neither is any exception that the file
    /// system throws instead of opening the file: it reaches the caller. A stream that was opened is closed, and nothing is
    /// recorded. An importer that catches it and goes on was told a failure like any other, so the import fails unless it gets
    /// the file after all. Only a <see cref="NotSupportedException"/> from the stream's length has a meaning: it isn't known.
    /// </para>
    /// </remarks>
    public Result<ReadOnlyMemory<byte>> ReadFile(VfsPath path)
    {
        using Lock.Scope call = Enter();
        ThrowIfDefault(path, nameof(path));
        return Read(path, FileRole.File);
    }

    /// <summary>
    /// Finds the id of an asset that another source cooks to, such as the image beside this source: reads the source's
    /// sidecar, <c>&lt;source&gt;.meta</c>.
    /// </summary>
    /// <param name="source">The other source's path. It isn't opened, and need not exist. Only its sidecar is read.</param>
    /// <param name="name">
    /// The asset's name in the sidecar's <see cref="AssetMeta.Assets"/>, compared ordinally; <c>""</c> for the main asset.
    /// </param>
    /// <returns>
    /// The id in the sidecar; or a failure:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.NotFound"/>, the file system's own: there is no sidecar. Its path is recorded as
    /// <see cref="ImportReadKind.Absent"/>, because the import may give something else once the sidecar is there.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.NotFound"/>: the sidecar lists no asset with that name. The sidecar is recorded as the file it
    /// is, so adding the asset to it changes a recorded read too.
    /// </description></item>
    /// <item><description>
    /// The failure of <see cref="AssetMeta.Read(ReadOnlySpan{byte}, VfsPath)"/>, which names the sidecar, when it is
    /// malformed (<see cref="ErrorKind.InvalidData"/>) or has a newer version (<see cref="ErrorKind.Unsupported"/>).
    /// Recorded like any file that was read.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: the sidecar is longer than 1 MiB, the most a sidecar may have. That is its only
    /// limit: it costs nothing of <see cref="ImportLimits.MaxReadBytes"/>. Recorded with its length and without a hash, as
    /// <see cref="ReadFile"/> records a file that is too long.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>: <paramref name="source"/> can't have a sidecar, because it is the root of a
    /// mount or its sidecar's path would be too long for a <see cref="VfsPath"/>. Nothing is read or recorded.
    /// </description></item>
    /// <item><description>
    /// Every other failure of <see cref="ReadFile"/>, for the sidecar's path: another scheme than <c>res://</c>, too many
    /// reads, a sidecar that changed during the import, a cancelled import, and an error of the file system.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// What <see cref="ReadFile"/> says about exceptions, and about going on after a failure, holds here too, for the
    /// sidecar's path. Going on without the id of a source that can't have a sidecar is fine.
    /// </remarks>
    public Result<AssetId> ResolveAsset(VfsPath source, string name = "")
    {
        using Lock.Scope call = Enter();
        ThrowIfDefault(source, nameof(source));
        ArgumentNullException.ThrowIfNull(name);

        // The root is tested on its own: res://.meta is a path, but not the sidecar of anything.
        VfsPath sidecar = default;
        bool isRoot = source.RelativePath.Length == 0;
        if (isRoot || !VfsPath.TryParse($"{source}.meta", out sidecar))
        {
            string why = isRoot ? "it is the root of a mount" : "the sidecar's path would be too long";
            return RefuseCall(source, isCounted: false)
                ?? new EngineError(ErrorKind.InvalidData, $"'{source}' can't have a .meta sidecar: {why}");
        }

        Result<ReadOnlyMemory<byte>> read = Read(sidecar, FileRole.Sidecar);
        if (!read.TryGetValue(out ReadOnlyMemory<byte> contents))
        {
            return read.Error;
        }

        Result<AssetMeta> parsed = AssetMeta.Read(contents.Span, sidecar);
        if (!parsed.TryGetValue(out AssetMeta? meta))
        {
            return parsed.Error;
        }

        foreach (AssetMetaEntry entry in meta.Assets)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                return entry.Id;
            }
        }

        // No sidecar could list a name that isn't quotable.
        return new EngineError(
            ErrorKind.NotFound,
            IsQuotable(name) ? $"'{sidecar}' lists no asset named '{name}'" : $"'{sidecar}' lists no asset with the name that was asked for");
    }

    /// <summary>Lists a directory's direct children, such as the images that an atlas takes from a folder.</summary>
    /// <param name="directory">
    /// The directory's path; <c>res://</c> for the root. Only <c>res://</c> directories can be listed in an import.
    /// </param>
    /// <returns>
    /// The entries, in ordinal order of their names whatever order the file system gives them in, in a new list that
    /// belongs to the caller; empty for an empty directory. Or a failure:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ErrorKind.NotFound"/>, the file system's own: there is no directory at the path (nothing, or a file), or
    /// nothing is mounted at <c>res://</c>. Recorded as <see cref="ImportReadKind.Absent"/>.
    /// </description></item>
    /// <item><description>
    /// <see cref="ErrorKind.InvalidData"/>, <see cref="ErrorKind.Unavailable"/> and <see cref="ErrorKind.Cancelled"/>, as
    /// <see cref="ReadFile"/> returns them: another scheme than <c>res://</c>, too many reads, a directory whose entries
    /// changed during the import, and a cancelled import.
    /// </description></item>
    /// <item><description>
    /// Any other failure, as the file system gives it, such as <see cref="ErrorKind.Io"/>. Nothing is recorded.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// <para>
    /// Recorded as an <see cref="ImportReadKind.Listing"/> of the entries' names and kinds. What the files hold and how
    /// long they are isn't part of it: a file the import uses is read, and so recorded, on its own. Temporary files that
    /// another program hasn't renamed yet are entries like any other.
    /// </para>
    /// <para>
    /// The list holds every name that the file system reports, also one that no <see cref="VfsPath"/> can have, such as
    /// <c>a:b.png</c>, <c>nul.png</c> or <c>end.</c> on Linux. <see cref="VfsPath.Combine"/> throws for such a name, so
    /// build an entry's path with <see cref="VfsPath.TryParse"/>. No import can read such a file.
    /// </para>
    /// <para>
    /// Don't ask for one path both as a file and as a directory in one import. The first call records what it found or
    /// that it found nothing, and the second then fails with <see cref="ErrorKind.Unavailable"/>, "... changed during the
    /// import", in either order and although nothing changed: a directory that <see cref="ReadFile"/> didn't find as a file
    /// can't be told from one that has just appeared. That fails the import too, unless the second call had its answer before.
    /// </para>
    /// <para>
    /// An exception that the file system throws reaches the caller, and nothing is recorded. What <see cref="ReadFile"/>
    /// says about going on after a failure, and after such an exception, holds here too.
    /// </para>
    /// </remarks>
    public Result<IReadOnlyList<VfsEntry>> ListDirectory(VfsPath directory)
    {
        using Lock.Scope call = Enter();
        ThrowIfDefault(directory, nameof(directory));
        if (RefuseCall(directory, isCounted: true) is { } refused)
        {
            Note(directory, FileRole.Directory, refused, isRefused: true);
            return refused;
        }

        try
        {
            Result<IReadOnlyList<VfsEntry>> listed = _files.List(directory);
            if (!listed.TryGetValue(out IReadOnlyList<VfsEntry>? entries))
            {
                EngineError failure = RecordIfAbsent(_reads, directory, listed.Error);
                Note(directory, FileRole.Directory, failure.Kind == ErrorKind.NotFound ? null : failure);
                return failure;
            }

            // The list is the file system's own, so reading it can throw too.
            VfsEntry[] sorted = DirectoryListing.Sort(entries);
            bool isChanged = _reads.AddListing(directory, sorted).TryGetError(out EngineError changed);
            Note(directory, FileRole.Directory, isChanged ? changed : null);
            return isChanged ? changed : sorted;
        }
        catch (Exception exception)
        {
            Note(directory, FileRole.Directory, Threw(directory, exception));
            throw;
        }
    }

    /// <summary>Gets the id of one of this source's outputs, for example to write it into another one that refers to it.</summary>
    /// <param name="name">
    /// The output's name: <c>""</c> for the main asset; otherwise 1 to 64 lower-case ASCII letters, digits, <c>.</c>,
    /// <c>_</c> and <c>-</c>, the first a letter or digit.
    /// </param>
    /// <returns>
    /// The id that the source's sidecar gives the name. For a name that isn't in the sidecar, a new random id, the same on
    /// every call of this import, when the import may have new outputs. Or a failure, <see cref="ErrorKind.InvalidData"/>:
    /// <list type="bullet">
    /// <item><description>
    /// The name isn't in the sidecar and the import may not have new outputs: "output 'page-1' has no id: run brutal-cook
    /// assets". Also reported as an error with the code <c>BEC1011</c>, once per name.
    /// </description></item>
    /// <item><description>
    /// The name isn't in the sidecar, and either the import has used <see cref="ImportLimits.MaxOutputs"/> other new names
    /// or the sidecar would list more than 1,024 assets with this one. The message names the limit. A new name counts from
    /// when it is first asked for, even if it gets no id or no output.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or not such a name.</exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// Asking for an id doesn't promise the output, and a new name is only added to the sidecar when its output is. A name
    /// that has no id fails the import, as every reported error does. One that is refused for a limit does so only if the
    /// importer returns the failure.
    /// </remarks>
    public Result<AssetId> GetOutputId(string name)
    {
        using Lock.Scope call = Enter();
        return Outputs.GetId(name);
    }

    /// <summary>Hands over one cooked asset that the import made.</summary>
    /// <param name="output">
    /// The output. Its name is one that <see cref="GetOutputId"/> takes, but need not have been asked for: a new one gets its
    /// id here. The list of dependencies is copied, and the ids in it are checked once the importer has returned. The data
    /// isn't copied: don't change its memory afterwards.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A mistake of the importer: the name is <see langword="null"/> or not a valid one, or an output with it has been
    /// added; the kind is <c>default(AssetKind)</c>, or the main output's isn't the importer's
    /// <see cref="ImporterInfo.MainKind"/>; the dependencies are <see langword="null"/>; or the name has no id and the import
    /// may not have new outputs. Nothing has changed then, and the outputs added before are kept.
    /// </exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// <para>
    /// An output can also be more than the import may have, because of what is in the source: one more than
    /// <see cref="ImportLimits.MaxOutputs"/>, one whose data is longer than <see cref="ImportLimits.MaxOutputBytes"/>, or
    /// one with a new name that <see cref="GetOutputId"/> refuses for a limit. It isn't kept, and the import fails with
    /// <see cref="ErrorKind.InvalidData"/>, even when the importer returns success. This method doesn't say so, and an
    /// importer needn't find out.
    /// </para>
    /// <para>
    /// The first such failure is the one that counts. The outputs after it are checked and kept as before, and so is
    /// another one with the refused one's name, but the import has failed. An id that the refused one's name had stays.
    /// </para>
    /// </remarks>
    public void AddOutput(ImportOutput output)
    {
        using Lock.Scope call = Enter();
        Outputs.Add(output);
    }

    /// <summary>Reports a problem that people should see: a warning, an info, or the error that a failure goes with.</summary>
    /// <param name="diagnostic">
    /// The problem. Its <see cref="ImportDiagnostic.Code"/> is 1 to 32 ASCII letters and digits, so an importer outside the
    /// engine can have codes of its own. Its file, line, column and offset are kept as they are given, and so is its
    /// message: it can have line breaks and control characters and be of any length, so whoever prints it has to deal with
    /// that.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The severity isn't a <see cref="DiagnosticSeverity"/>, the code isn't such a code, or the message is
    /// <see langword="null"/> or empty. The exception names the first of these. Nothing is kept or counted then.
    /// </exception>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    /// <remarks>
    /// The first 1,000 diagnostics of an import are kept, in the order they are reported in, those of
    /// <see cref="GetOutputId"/> included. The ones after them are only counted, because a crafted source could cause one for
    /// every byte. The first warning and the first error are kept however late they come, behind the 1,000 if need be. The
    /// first error also fails the import: with <see cref="ErrorKind.InvalidData"/> and its message, unless the importer
    /// returns a failure of its own. An importer that can't go on returns one.
    /// </remarks>
    public void Report(ImportDiagnostic diagnostic)
    {
        using Lock.Scope call = Enter();
        Outputs.Report(diagnostic);
    }

    /// <summary>Ends the importer's use of this context: every call on it that starts after this one throws.</summary>
    /// <remarks>
    /// A call that another thread is making at this moment is finished first, and what it did counts. So nothing changes
    /// what the import made and read once this has returned.
    /// </remarks>
    internal void Close()
    {
        lock (_calls)
        {
            _isClosed = true;
        }
    }

    /// <summary>Makes sure that the source was read whole, as every import that succeeds needs: its record has a hash then.</summary>
    /// <returns>
    /// Success when it was. Otherwise the first failure that the importer was told when it asked for the source's bytes,
    /// whatever the reason: what it made was made without them. When it never asked, what reading the source now gives.
    /// That read is held to <see cref="ImportLimits.MaxSourceBytes"/> alone and costs nothing of
    /// <see cref="ImportLimits.MaxReadBytes"/>.
    /// </returns>
    /// <remarks>For whoever runs the import, once its importer has returned. A cancelled import doesn't stop it.</remarks>
    internal Result RequireSource()
    {
        return _asked.GetValueOrDefault((SourcePath, FileRole.Source)) is { } failure ? failure
            : _reads.Find(SourcePath) is { Kind: ImportReadKind.File, Sha256.IsEmpty: false } ? Result.Success
            : ReadWhole(_files, _reads, SourcePath, Limits.MaxSourceBytes, SourceLimit).TryGetError(out EngineError unread) ? unread
            : Result.Success;
    }

    /// <summary>Finds what the importer asked for and never got.</summary>
    /// <returns>
    /// The first such path, and what the importer was told; or <see langword="null"/>. What the import made was then made
    /// without it, although something else may have recorded the path.
    /// </returns>
    /// <remarks>For whoever runs the import, once <see cref="RequireSource"/> has succeeded.</remarks>
    internal (VfsPath Path, EngineError Failure)? FindUnread()
    {
        foreach (((VfsPath Path, FileRole Role) asked, EngineError? failure) in _asked)
        {
            if (failure is { } unread)
            {
                return (asked.Path, unread);
            }
        }

        return _refused;
    }

    /// <summary>Remembers what came of a call of the importer, unless no import can read the path.</summary>
    /// <param name="path">What was asked for.</param>
    /// <param name="role">As what: a path is asked for as each of them on its own.</param>
    /// <param name="failure">What the importer is told; <see langword="null"/> when it has its answer.</param>
    /// <param name="isRefused">Whether <see cref="RefuseCall"/> gave the failure.</param>
    private void Note(VfsPath path, FileRole role, EngineError? failure, bool isRefused = false)
    {
        if (!IsReadable(path))
        {
            return;
        }

        if (failure is not { } told)
        {
            _asked[(path, role)] = null;
        }
        else if (!isRefused || role == FileRole.Source)
        {
            _ = _asked.TryAdd((path, role), told);
        }
        else if (!_asked.ContainsKey((path, role)))
        {
            _refused ??= (path, told);
        }
    }

    /// <summary>What the importer was told when the file system threw instead of failing.</summary>
    private static EngineError Threw(VfsPath path, Exception exception) =>
        new(ErrorKind.Unspecified, $"'{path}' can't be read: the file system threw {exception.GetType()}");

    /// <summary>Whether an import can read a path at all, whatever is there.</summary>
    private static bool IsReadable(VfsPath path) => string.Equals(path.Scheme, "res", StringComparison.Ordinal);

    /// <summary>Lets a call of the importer in, unless the context is closed.</summary>
    /// <returns>What the caller disposes when it is done.</returns>
    /// <exception cref="InvalidOperationException">The import has ended.</exception>
    private Lock.Scope Enter()
    {
        Lock.Scope call = _calls.EnterScope();
        if (_isClosed)
        {
            call.Dispose();
            throw new InvalidOperationException($"The import of '{SourcePath}' has ended: an importer uses its context only during its Import call.");
        }

        return call;
    }

    /// <summary>What a path is read as, which decides the limits it is held to.</summary>
    private enum FileRole
    {
        Source,
        File,
        Sidecar,
        Directory,
    }

    /// <summary>Whether a message can quote a name, which can come from a source: it is short, and all printable ASCII.</summary>
    internal static bool IsQuotable(string name) => name.Length <= 64 && !name.AsSpan().ContainsAnyExceptInRange(' ', '~');

    private static void ThrowIfDefault(VfsPath path, string paramName)
    {
        if (path.IsDefault)
        {
            throw new ArgumentException("The path is default(VfsPath), which is not a path.", paramName);
        }
    }

    /// <summary>Refuses a call that may not reach the file system, and counts one that may.</summary>
    /// <param name="path">What is asked for.</param>
    /// <param name="isCounted">Whether the call costs one of <see cref="ImportLimits.MaxReadFiles"/>.</param>
    /// <returns>Why it is refused, or <see langword="null"/>.</returns>
    private EngineError? RefuseCall(VfsPath path, bool isCounted)
    {
        if (CancellationToken.IsCancellationRequested)
        {
            return new EngineError(ErrorKind.Cancelled, $"'{path}' wasn't read: the import was cancelled");
        }

        if (!IsReadable(path))
        {
            return new EngineError(ErrorKind.InvalidData, $"'{path}' can't be read in an import: only res:// files can");
        }

        if (isCounted)
        {
            if (_readFiles == Limits.MaxReadFiles)
            {
                return new EngineError(
                    ErrorKind.InvalidData,
                    $"'{path}' can't be read: the import has made the {Limits.MaxReadFiles} reads that MaxReadFiles allows");
            }

            _readFiles++;
        }

        return null;
    }

    /// <summary>Records that nothing was found at a path, when that is what the file system's failure says.</summary>
    /// <param name="reads">Where it is recorded.</param>
    /// <param name="path">The path.</param>
    /// <param name="error">The file system's failure.</param>
    /// <returns>That failure; or that something was there before.</returns>
    private static EngineError RecordIfAbsent(ReadRecorder reads, VfsPath path, EngineError error) =>
        error.Kind == ErrorKind.NotFound && reads.AddAbsent(path).TryGetError(out EngineError changed) ? changed : error;

    /// <summary>Reads a file and records what was found, or refuses to.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="role">What it is read as.</param>
    /// <returns>As <see cref="ReadFile"/> documents.</returns>
    private Result<ReadOnlyMemory<byte>> Read(VfsPath path, FileRole role)
    {
        // The source's bytes are the same thing for both calls that read them.
        FileRole asked = path == SourcePath && role == FileRole.File ? FileRole.Source : role;
        bool isRecorded = false;
        EngineError? refused = RefuseCall(path, isCounted: role != FileRole.Source);
        Result<ReadOnlyMemory<byte>> read;
        try
        {
            read = refused is { } reason ? reason : ReadWithinLimits(path, role, out isRecorded);
        }
        catch (Exception exception)
        {
            // A file system shouldn't throw, but an importer that catches it has no more of the file than after a failure.
            Note(path, asked, Threw(path, exception));
            throw;
        }

        // That a file is missing or too long is an answer, but no import does without its source.
        bool isAnswer = read.IsSuccess || (isRecorded && asked != FileRole.Source);
        Note(path, asked, isAnswer ? null : read.Error, isRefused: refused is not null);
        return read;
    }

    /// <summary>Reads a file that may be opened, held to the limits of its role.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="role">What it is read as.</param>
    /// <param name="isRecorded">Whether what came of it is recorded: the bytes, that the file is missing, or that it is too long.</param>
    /// <returns>As <see cref="ReadFile"/> documents.</returns>
    private Result<ReadOnlyMemory<byte>> ReadWithinLimits(VfsPath path, FileRole role, out bool isRecorded)
    {
        long left = Limits.MaxReadBytes - _readBytes;
        long max = role switch
        {
            FileRole.Source => Math.Min(Limits.MaxSourceBytes, left),
            FileRole.File => Math.Min(left, Array.MaxLength),
            _ => AssetMeta.MaxBytes,
        };
        string limit = role == FileRole.Sidecar ? SidecarLimit
            : role == FileRole.Source && max == Limits.MaxSourceBytes ? SourceLimit
            : max == left ? $"the {left} left of the MaxReadBytes of {Limits.MaxReadBytes}"
            : $"the {max} that an array can hold";
        Result<ReadOnlyMemory<byte>> read = ReadWhole(_files, _reads, path, max, limit);
        if (read.TryGetValue(out ReadOnlyMemory<byte> contents))
        {
            // A sidecar is held to its own limit alone.
            _readBytes += role == FileRole.Sidecar ? 0 : contents.Length;
        }

        // The file system has failures of the same kind as a file that is too long, but then the record isn't longer than allowed.
        isRecorded = read.IsSuccess || read.Error.Kind == ErrorKind.NotFound
            || (read.Error.Kind == ErrorKind.InvalidData && _reads.Find(path) is { Kind: ImportReadKind.File } file && file.Length > max);
        return read;
    }

    /// <summary>What the message about a sidecar that is too long says it is over.</summary>
    internal static string SidecarLimit => $"the {AssetMeta.MaxBytes} that a sidecar may have";

    private string SourceLimit => $"the MaxSourceBytes of {Limits.MaxSourceBytes}";

    /// <summary>Reads a whole file and records what was found, whatever import it is for.</summary>
    /// <param name="files">Where it is read from.</param>
    /// <param name="reads">Where it is recorded.</param>
    /// <param name="path">The file's path.</param>
    /// <param name="max">The most bytes it may have: at most <see cref="Array.MaxLength"/>.</param>
    /// <param name="limit">That limit in words, for the message.</param>
    /// <returns>As <see cref="ReadFile"/> documents, for a file that may be opened.</returns>
    internal static Result<ReadOnlyMemory<byte>> ReadWhole(VirtualFileSystem files, ReadRecorder reads, VfsPath path, long max, string limit)
    {
        Result<Stream> opened = files.OpenRead(path);
        if (!opened.TryGetValue(out Stream? stream))
        {
            return RecordIfAbsent(reads, path, opened.Error);
        }

        Result<byte[]?> read = ReadToEnd(stream, path, max, out long length, out bool isExact);
        if (!read.TryGetValue(out byte[]? contents))
        {
            return read.Error;
        }

        // Recorded only now that the stream is closed: a file that couldn't be closed is an I/O failure like any other.
        Result recorded = contents is null ? reads.AddTooLong(path, length, isExact) : reads.AddFile(path, contents);
        if (recorded.TryGetError(out EngineError changed))
        {
            return changed;
        }

        return contents is null
            ? new EngineError(
                ErrorKind.InvalidData,
                $"'{path}' is too long: its length is {(isExact ? string.Empty : "at least ")}{length}, over {limit}")
            : new ReadOnlyMemory<byte>(contents);
    }

    /// <summary>Reads a stream to its end, or until it is too long, and disposes it, whatever happens.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="path">The file's path, for the message.</param>
    /// <param name="max">The most bytes it may have: at most <see cref="Array.MaxLength"/>.</param>
    /// <param name="length">How many bytes it has. When it is too long, what it claims or how many were read.</param>
    /// <param name="isExact">Whether <paramref name="length"/> is all of it, rather than what was read of it.</param>
    /// <returns>
    /// Its bytes in an array of their own; <see langword="null"/> when it is too long; or <see cref="ErrorKind.Io"/>.
    /// </returns>
    private static Result<byte[]?> ReadToEnd(Stream stream, VfsPath path, long max, out long length, out bool isExact)
    {
        length = 0;
        isExact = true;
        try
        {
            using (stream)
            {
                long claimed = ClaimedLength(stream);
                if (claimed > max)
                {
                    length = claimed;
                    return (byte[]?)null;
                }

                byte[] buffer = new byte[Math.Min(claimed < 0 ? max : claimed, FirstBufferBytes)];
                int count = 0;
                while (true)
                {
                    if (count < buffer.Length)
                    {
                        int read = stream.Read(buffer, count, buffer.Length - count);
                        if (read == 0)
                        {
                            break;
                        }

                        count += read;
                        continue;
                    }

                    // The buffer is full, which it is at the end of a stream that told the truth: one more byte decides.
                    int next = stream.ReadByte();
                    if (next < 0)
                    {
                        break;
                    }

                    if (count == max)
                    {
                        length = max + 1;
                        isExact = false;
                        return (byte[]?)null;
                    }

                    // Doubled, but not past the claim, and past the claim not past the limit: both are above count.
                    Array.Resize(ref buffer, (int)Math.Min(claimed > count ? claimed : max, Math.Max(count * 2L, FirstBufferBytes)));
                    buffer[count++] = (byte)next;
                }

                length = count;
                Array.Resize(ref buffer, count);
                return buffer;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new EngineError(ErrorKind.Io, $"'{path}' can't be read: {exception.Message}", exception.HResult);
        }
    }

    /// <summary>Gives the length a stream claims, which may be wrong.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The length, or a negative number when the stream doesn't know it.</returns>
    internal static long ClaimedLength(Stream stream)
    {
        try
        {
            return stream.CanSeek ? stream.Length : -1;
        }
        catch (NotSupportedException)
        {
            return -1;
        }
    }
}
