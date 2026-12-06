using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

/// <summary>
/// Runs the real host over a <see cref="FakePlatform"/> wrapped in a <see cref="RecordingPlatform"/>, with a journal that
/// the platform, <see cref="ProbeGame"/>, <see cref="JournalModule"/> and <see cref="JournalSystem"/> write to. Entries
/// that end a service's use record whether the world and the logger were still alive at that moment.
/// </summary>
internal sealed class HostHarness : IDisposable
{
    public List<string> Journal { get; } = [];

    // The platform the run created; the options the host gave its factory; the context the first module or the game saw.
    public RecordingPlatform? Platform { get; private set; }

    public PlatformOptions? PlatformOptions { get; private set; }

    public Logger? Logger => PlatformOptions?.Logger;

    public EngineContext? Context { get; set; }

    // A failure the platform factory returns instead of a platform; a script for the platform it creates.
    public EngineError? PlatformFailure { get; init; }

    public Action<RecordingPlatform>? Setup { get; init; }

    public static EngineError Error(string what) => new(ErrorKind.Unavailable, what + " failed", 42);

    // Options for a run of one frame on this harness's platform, changed further by configure.
    public EngineOptions Options(Func<EngineOptions, EngineOptions>? configure = null)
    {
        EngineOptions options = new()
        {
            Organization = "BrutalEngine",
            Application = "LifecycleTests",
            Headless = HeadlessMode.NoSurface,
            FrameLimit = 1,
            Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose, while a log file is open
            Backends = new HostBackends { CreatePlatform = CreatePlatform },
        };
        return configure is null ? options : configure(options);
    }

    public HostRunResult Run(IGame game, Func<EngineOptions, EngineOptions>? configure = null) =>
        GameHost.Execute(game, Options(configure));

    public string WorldState() => Context is null ? "none" : IsDisposed(() => _ = Context.World.ArchetypeCount);

    public string LoggerState() => Logger is null ? "none" : IsDisposed(Logger.Flush);

    // The memory log tail's entries: the context's, or the given sink's (a run that failed before the context existed).
    public List<(LogLevel Level, string Category, string Message)> LogTail(MemoryLogSink? sink = null)
    {
        MemoryLogSink tail = sink ?? Context!.LogTail;
        var records = new MemoryLogRecord[tail.CapacityEntries];
        int count = tail.CopyTo(records, new byte[tail.CapacityBytes]);
        List<(LogLevel, string, string)> entries = [];
        for (int i = 0; i < count; i++)
        {
            entries.Add((records[i].Level, records[i].Category, Encoding.UTF8.GetString(records[i].Message.Span)));
        }

        return entries;
    }

    // Disposes the fake platform if the run left it (an exception abandons it on purpose).
    public void Dispose() => Platform?.Inner.Dispose();

    private static string IsDisposed(Action use)
    {
        try
        {
            use();
            return "alive";
        }
        catch (ObjectDisposedException)
        {
            return "disposed";
        }
    }

    private Result<IPlatform> CreatePlatform(PlatformOptions options)
    {
        PlatformOptions = options;
        Journal.Add($"create platform {options.Organization}/{options.Application} {options.Headless}, logger {LoggerState()}");
        if (PlatformFailure is { } failure)
        {
            return failure;
        }

        Platform = new RecordingPlatform(new FakePlatform(new FakePlatformOptions()), this);
        Setup?.Invoke(Platform);
        return Platform;
    }
}

/// <summary>A game that journals its callbacks and adds the given modules.</summary>
internal sealed class ProbeGame(HostHarness harness, params IEngineModule[] modules) : IGame
{
    public Result InitializeResult { get; init; } = Result.Success;

    public Action<EngineContext>? OnInitialize { get; init; }

    public void ConfigureModules(ModuleRegistry registry)
    {
        harness.Journal.Add("configure modules");
        foreach (IEngineModule module in modules)
        {
            registry.Add(module);
        }
    }

    public Result Initialize(EngineContext context)
    {
        harness.Context ??= context;
        harness.Journal.Add($"initialize {context.Phase}");
        OnInitialize?.Invoke(context);
        return InitializeResult;
    }

    public void Shutdown(EngineContext context) => harness.Journal.Add($"shutdown {context.Phase}, world {harness.WorldState()}");
}

/// <summary>A module that journals its start and stop, and starts with the given result.</summary>
internal sealed class JournalModule(HostHarness harness, string name, Result? start = null, bool degradable = false)
    : IEngineModule
{
    public ModuleInfo Info { get; } = new()
    {
        Name = name,
        OnStartFailure = degradable ? ModuleFailurePolicy.Degradable : ModuleFailurePolicy.Fatal,
    };

    public Result Start(EngineContext context)
    {
        harness.Context ??= context;
        harness.Journal.Add($"start {name}, world {harness.WorldState()}");
        return start ?? Result.Success;
    }

    public void Stop(EngineContext context) => harness.Journal.Add($"stop {name}, world {harness.WorldState()}");
}

/// <summary>A system that journals when its schedule builds (configures) it and, optionally, each run.</summary>
internal sealed class JournalSystem(List<string> journal, string name, bool journalRuns = false) : ISystem
{
    public Action<SystemContext>? OnRun { get; init; }

    public void Configure(SystemBuilder builder) => journal.Add("build " + name);

    public void Run(in SystemContext context)
    {
        if (journalRuns)
        {
            journal.Add(name);
        }

        OnRun?.Invoke(context);
    }
}
