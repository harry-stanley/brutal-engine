using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Tests.Modules;

/// <summary>
/// A module that records its starts and stops in a shared journal ("start a", "stop a") and starts, fails or throws as
/// configured.
/// </summary>
internal class ProbeModule(ModuleInfo info, List<string> journal) : IEngineModule
{
    private readonly ModuleInfo _info = info;

    public int InfoReads { get; private set; }

    public Result StartResult { get; init; } = Result.Success;

    public Exception? StartThrows { get; init; }

    public Exception? StopThrows { get; init; }

    public EngineContext? StartContext { get; private set; }

    public EngineContext? StopContext { get; private set; }

    public ModuleInfo Info
    {
        get
        {
            InfoReads++;
            return _info;
        }
    }

    public string Name => _info.Name;

    public Result Start(EngineContext context)
    {
        journal.Add("start " + _info.Name);
        StartContext = context;
        return StartThrows is null ? StartResult : throw StartThrows;
    }

    public void Stop(EngineContext context)
    {
        journal.Add("stop " + _info.Name);
        StopContext = context;
        if (StopThrows is not null)
        {
            throw StopThrows;
        }
    }
}

/// <summary>A second probe type, so lookups by type can tell modules apart.</summary>
internal sealed class OtherProbeModule(ModuleInfo info, List<string> journal) : ProbeModule(info, journal);

/// <summary>A module whose <see cref="IEngineModule.Info"/> is null: misuse the registry rejects.</summary>
internal sealed class NullInfoModule : IEngineModule
{
    public ModuleInfo Info => null!;

    public Result Start(EngineContext context) => Result.Success;

    public void Stop(EngineContext context)
    {
    }
}
