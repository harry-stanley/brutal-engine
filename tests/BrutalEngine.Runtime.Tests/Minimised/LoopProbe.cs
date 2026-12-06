using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Tests.Rendering;

namespace BrutalEngine.Runtime.Tests.Minimised;

/// <summary>
/// A frame module that journals its start, stop and every frame hook (<c>"begin p"</c>), after syncing the fake backend's
/// frame calls into the journal, keeps the frame context each hook got and the event kinds of the batch each
/// <see cref="BeginFrame"/> saw, and can register a GPU resource owner that journals its callbacks. It requests an exit
/// at its 100th <see cref="EndFrame"/>, so a loop that never leaves the minimised wait fails its test instead of hanging.
/// </summary>
internal sealed class LoopProbe(GraphicsHarness harness, string name) : EngineModule(new ModuleInfo { Name = name }), IGpuResourceOwner
{
    private const int MaxIterations = 100;

    private GpuOwnerRegistration? _registration;
    private int _ends;

    public List<(string Hook, FrameContext Frame)> Frames { get; } = [];

    public List<PlatformEventKind[]> Batches { get; } = [];

    public List<(long Frame, RenderTarget Target)> Targets { get; } = [];

    // Registers the probe as a GPU resource owner at start, and unregisters it at stop.
    public bool OwnsGpuResources { get; init; }

    // What OnDeviceRecreated returns.
    public Result Recreated { get; init; } = Result.Success;

    public Action<FrameContext>? OnBegin { get; init; }

    public Action<FrameContext>? OnRecord { get; init; }

    public Action<FrameContext>? OnEnd { get; init; }

    public Action<EngineContext>? OnStop { get; init; }

    public override Result Start(EngineContext context)
    {
        harness.Journal.Add("start " + name);
        if (OwnsGpuResources)
        {
            _registration = context.Graphics!.RegisterOwner(this);
        }

        return Result.Success;
    }

    public override void Stop(EngineContext context)
    {
        harness.Journal.Add($"stop {name}, device lost {context.Graphics?.IsLost}");
        _registration?.Dispose();
        OnStop?.Invoke(context);
    }

    public override void BeginFrame(in FrameContext frame)
    {
        List<PlatformEventKind> kinds = [];
        foreach (ref readonly PlatformEvent platformEvent in frame.Engine.Platform.Events.Events)
        {
            kinds.Add(platformEvent.Kind);
        }

        Batches.Add([.. kinds]);
        Journal("begin", frame);
        OnBegin?.Invoke(frame);
    }

    public override void Extract(in FrameContext frame) => Journal("extract", frame);

    public override void Prepare(in FrameContext frame) => Journal("prepare", frame);

    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        Journal("record", frame);
        Targets.Add((frame.FrameNumber, target));
        OnRecord?.Invoke(frame);
    }

    public override void EndFrame(in FrameContext frame)
    {
        Journal("end", frame);
        OnEnd?.Invoke(frame);
        if (++_ends == MaxIterations)
        {
            frame.Engine.RequestExit();
        }
    }

    public void OnDeviceLost(GraphicsDevice device) => harness.Journal.Add("owner lost");

    public Result OnDeviceRecreated(GraphicsDevice device)
    {
        harness.Journal.Add("owner recreated");
        return Recreated;
    }

    private void Journal(string hook, in FrameContext frame)
    {
        harness.SyncBackend();
        harness.Journal.Add(hook + " " + name);
        Frames.Add((hook, frame));
    }
}
