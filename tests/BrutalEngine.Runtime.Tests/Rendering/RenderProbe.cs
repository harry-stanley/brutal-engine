using System;
using System.Collections.Generic;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Tests.Rendering;

/// <summary>
/// A frame module that journals each hook ("extract a"), after syncing the fake backend's frame calls into the journal,
/// and keeps the frame context each hook got and every render target <see cref="Record"/> got, with the frame number.
/// </summary>
internal sealed class RenderProbe(GraphicsHarness harness, string name, params string[] dependsOn)
    : EngineModule(new ModuleInfo { Name = name, DependsOn = dependsOn })
{
    public List<(long Frame, RenderTarget Target)> Targets { get; } = [];

    public List<(string Hook, FrameContext Frame)> Frames { get; } = [];

    // Runs in Record with the command list and the target; and in EndFrame with the frame.
    public Action<CommandList, RenderTarget>? OnRecord { get; init; }

    public Action<FrameContext>? OnEnd { get; init; }

    public override void BeginFrame(in FrameContext frame) => Journal("begin", frame);

    public override void Extract(in FrameContext frame) => Journal("extract", frame);

    public override void Prepare(in FrameContext frame) => Journal("prepare", frame);

    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        Journal("record", frame, " " + target.Status);
        Targets.Add((frame.FrameNumber, target));
        OnRecord?.Invoke(commands, target);
    }

    public override void EndFrame(in FrameContext frame)
    {
        Journal("end", frame);
        OnEnd?.Invoke(frame);
    }

    private void Journal(string hook, in FrameContext frame, string detail = "")
    {
        harness.SyncBackend();
        harness.Journal.Add(hook + " " + name + detail);
        Frames.Add((hook, frame));
    }
}
