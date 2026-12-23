using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>What a <see cref="TestLoader"/> makes of an asset: a hero with the asset's name.</summary>
internal sealed record Hero(string Name);

/// <summary>What a <see cref="TestLoader"/> saw in the context of one load. <c>Data</c> is in hexadecimal.</summary>
internal sealed record LoadCall(AssetId Id, AssetKind Kind, string Name, string Data, bool HasContent, int Dependencies, bool IsCancelled);

/// <summary>What a <see cref="TestLoader"/> does with the context of a load.</summary>
internal delegate Result<Hero>? LoadScript(in AssetLoadContext context);

/// <summary>
/// A loader the rows script: what its getters give on the first read and on later ones, what every member does first, and
/// what <see cref="Load"/> returns. It counts the reads and its disposals, and logs the loads and releases. Several threads
/// may call <see cref="Load"/> at once, but the lists are read when none does.
/// </summary>
internal sealed class TestLoader(string? kind) : IAssetLoader<Hero>, IDisposable
{
    public AssetLoaderTraits TraitsToGive { get; init; }

    public string? LaterKind { get; init; }

    public AssetLoaderTraits? LaterTraits { get; init; }

    public Action? OnKind { get; init; }

    public Action? OnTraits { get; init; }

    /// <summary>Called first by every <see cref="Load"/> and <see cref="Release"/>.</summary>
    public Action? OnCall { get; set; }

    /// <summary>Called by every <see cref="Release"/>, once it is logged.</summary>
    public Action<Hero, AssetReleaseReason>? OnRelease { get; init; }

    /// <summary>
    /// Called by every <see cref="Load"/> with its context. What it returns is the result, unless that is
    /// <see langword="null"/>.
    /// </summary>
    public LoadScript? OnLoad { get; set; }

    /// <summary>What <see cref="Load"/> returns; <see langword="null"/> for a new hero.</summary>
    public Result<Hero>? ResultToGive { get; set; }

    public int KindReads { get; private set; }

    public int TraitsReads { get; private set; }

    public int Disposals { get; private set; }

    /// <summary>Every load, the failed ones included, in order.</summary>
    public List<LoadCall> Calls { get; } = [];

    /// <summary>The thread of each of <see cref="Calls"/>.</summary>
    public List<Thread> Threads { get; } = [];

    /// <summary>How many <see cref="Calls"/> there are, also while other threads load.</summary>
    public int CallCount
    {
        get
        {
            lock (Calls)
            {
                return Calls.Count;
            }
        }
    }

    /// <summary>The content source of every load that had one, in order.</summary>
    public List<AssetContentSource> Sources { get; } = [];

    /// <summary>The heroes made, in order.</summary>
    public List<Hero> Loaded { get; } = [];

    public List<(Hero Asset, AssetReleaseReason Reason)> Released { get; } = [];

    public AssetKind Kind
    {
        get
        {
            OnKind?.Invoke();
            string? code = ++KindReads > 1 ? LaterKind ?? kind : kind;
            return code is null ? default : AssetKind.FromCode(code);
        }
    }

    public AssetLoaderTraits Traits
    {
        get
        {
            OnTraits?.Invoke();
            return ++TraitsReads > 1 ? LaterTraits ?? TraitsToGive : TraitsToGive;
        }
    }

    // A row looks for this method in a logged stack, and an inlined one has no line there.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Result<Hero> Load(in AssetLoadContext context)
    {
        LoadCall call = new(
            context.Id,
            context.Kind,
            context.Name,
            Convert.ToHexString(context.Data),
            context.Content is not null,
            context.Dependencies.Length,
            context.CancellationToken.IsCancellationRequested);
        lock (Calls)
        {
            Calls.Add(call);
            Threads.Add(Thread.CurrentThread);
            if (context.Content is AssetContentSource source)
            {
                Sources.Add(source);
            }
        }

        OnCall?.Invoke();
        if (OnLoad?.Invoke(in context) is Result<Hero> scripted)
        {
            return scripted;
        }

        if (ResultToGive is Result<Hero> given)
        {
            return given;
        }

        if (context.Name.Length == 0)
        {
            return new EngineError(ErrorKind.InvalidData, "a hero needs a name", 7);
        }

        Hero hero = new(context.Name);
        lock (Calls)
        {
            Loaded.Add(hero);
        }

        return hero;
    }

    public void Release(Hero asset, AssetReleaseReason reason)
    {
        OnCall?.Invoke();
        Released.Add((asset, reason));
        OnRelease?.Invoke(asset, reason);
    }

    public void Dispose() => Disposals++;
}

/// <summary>
/// An exception of a loader whose message and full text are scripted: <see cref="Throws"/> for one that throws when it is
/// read, or <see langword="null"/>, or empty.
/// </summary>
internal sealed class TextlessException(string? message, string? text) : Exception
{
    public const string Throws = "throws";

    public override string Message => message == Throws ? throw new NotSupportedException("no message") : message!;

    public override string ToString() => text == Throws ? throw new TimeoutException("no text") : text!;
}

/// <summary>A log sink that runs out of memory, which is the exception a log call lets through to its caller.</summary>
internal sealed class FullSink : ILogSink
{
    /// <summary>What it threw, in order.</summary>
    public List<Exception> Thrown { get; } = [];

    // A row looks for this method in a stack, as for TestLoader.Load.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Write(scoped in LogEntry entry)
    {
        Thrown.Add(new InsufficientMemoryException());
        throw Thrown[^1];
    }

    public void Flush()
    {
    }
}

/// <summary>Keeps every log entry as <c>Level Category: message</c>.</summary>
internal sealed class RecordingSink : ILogSink
{
    public List<string> Entries { get; } = [];

    public void Write(scoped in LogEntry entry) =>
        Entries.Add($"{entry.Level} {entry.Category}: {Encoding.UTF8.GetString(entry.Message)}");

    public void Flush()
    {
    }
}
