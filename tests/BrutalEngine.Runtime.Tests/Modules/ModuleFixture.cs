using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

/// <summary>
/// A context over a logger that records every entry, and a journal the probe modules write to. Modules are described with
/// <see cref="ModuleSpec"/>'s "name:dep1,dep2" entries; a trailing '?' makes a module degradable.
/// </summary>
internal sealed class ModuleFixture : IDisposable
{
    private readonly Logger _logger;

    public ModuleFixture()
    {
        _logger = new Logger(new LoggerOptions { MinimumLevel = LogLevel.Trace, Sinks = [Log] });
        Context = new EngineContext(_logger);
    }

    public EngineContext Context { get; }

    public ModuleRegistry Registry => Context.Modules;

    public List<string> Journal { get; } = [];

    public RecordingLogSink Log { get; } = new();

    public static ModuleInfo Info(string entry)
    {
        bool degradable = entry.EndsWith('?');
        string[] parts = entry.TrimEnd('?').Split(':');
        return new ModuleInfo
        {
            Name = parts[0],
            DependsOn = parts.Length == 1 ? [] : parts[1].Split(','),
            OnStartFailure = degradable ? ModuleFailurePolicy.Degradable : ModuleFailurePolicy.Fatal,
        };
    }

    public static EngineError Failure(string name) => new(ErrorKind.Unavailable, name + " has no device", 7);

    /// <summary>
    /// Adds a probe per entry, in order. Entries named in <paramref name="failing"/> return <see cref="Failure"/> from Start.
    /// </summary>
    public ProbeModule[] AddProbes(string spec, string failing = "")
    {
        string[] failingNames = failing.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ProbeModule[] probes = [.. spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(entry =>
        {
            ModuleInfo info = Info(entry);
            return new ProbeModule(info, Journal)
            {
                StartResult = failingNames.Contains(info.Name) ? Result.Failure(Failure(info.Name)) : Result.Success,
            };
        })];
        AddAll(probes);
        return probes;
    }

    public void AddAll(params IEngineModule[] modules)
    {
        Registry.OpenConfiguration();
        foreach (IEngineModule module in modules)
        {
            Registry.Add(module);
        }
    }

    public string Statuses() => string.Join(' ', Registry.Statuses.Select(status => $"{status.Name}={status.State}"));

    public string JournalText() => string.Join(", ", Journal);

    public void Dispose() => _logger.Dispose();

    /// <summary>Runs an action on a new thread and returns what it threw, or null.</summary>
    public static Exception? RunOnOtherThread(Action action)
    {
        Exception? caught = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return caught;
    }
}

/// <summary>A log sink that keeps every entry's level, category and message.</summary>
internal sealed class RecordingLogSink : ILogSink
{
    private readonly Lock _lock = new();
    private readonly List<(LogLevel Level, string Category, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Category, string Message)> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public void Write(scoped in LogEntry entry)
    {
        lock (_lock)
        {
            _entries.Add((entry.Level, entry.Category, Encoding.UTF8.GetString(entry.Message)));
        }
    }

    public void Flush()
    {
    }
}
