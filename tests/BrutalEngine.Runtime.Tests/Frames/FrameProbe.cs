using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Tests.Frames;

/// <summary>
/// An <see cref="EngineModule"/> that journals its start, stop and frame hooks ("start a", "begin a", "end a") and keeps
/// every frame context its hooks got.
/// </summary>
internal sealed class FrameProbe(List<string> journal, string name, params string[] dependsOn)
    : EngineModule(new ModuleInfo { Name = name, DependsOn = dependsOn, OnStartFailure = ModuleFailurePolicy.Degradable })
{
    public Result StartResult { get; init; } = Result.Success;

    public Action<FrameContext>? OnBegin { get; init; }

    public List<FrameContext> Begun { get; } = [];

    public List<FrameContext> Ended { get; } = [];

    public override Result Start(EngineContext context)
    {
        journal.Add("start " + name);
        return StartResult;
    }

    public override void Stop(EngineContext context) => journal.Add("stop " + name);

    public override void BeginFrame(in FrameContext frame)
    {
        journal.Add("begin " + name);
        Begun.Add(frame);
        OnBegin?.Invoke(frame);
    }

    public override void EndFrame(in FrameContext frame)
    {
        journal.Add("end " + name);
        Ended.Add(frame);
    }
}

/// <summary>An <see cref="EngineModule"/> that overrides nothing.</summary>
internal sealed class BareModule(ModuleInfo info) : EngineModule(info);

/// <summary>
/// A frame module written against the two interfaces directly, without <see cref="EngineModule"/>, that only counts its
/// hooks, so calling it allocates nothing.
/// </summary>
internal sealed class CountingModule(string name) : IEngineModule, IFrameModule
{
    public ModuleInfo Info { get; } = new() { Name = name };

    public long Begins { get; private set; }

    public long Ends { get; private set; }

    public long FrameNumbers { get; private set; }

    public Result Start(EngineContext context) => Result.Success;

    public void Stop(EngineContext context)
    {
    }

    public void BeginFrame(in FrameContext frame)
    {
        Begins++;
        FrameNumbers += frame.FrameNumber;
    }

    public void Extract(in FrameContext frame) => throw new InvalidOperationException("Extract isn't called without a surface.");

    public void Prepare(in FrameContext frame) => throw new InvalidOperationException("Prepare isn't called without a surface.");

    public void Record(in FrameContext frame, Graphics.CommandList commands, in RenderTarget target) =>
        throw new InvalidOperationException("Record isn't called without a surface.");

    public void EndFrame(in FrameContext frame) => Ends++;
}
