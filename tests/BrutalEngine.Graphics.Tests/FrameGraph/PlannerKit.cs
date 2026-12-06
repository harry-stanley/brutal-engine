using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// A frame planner on a tracking allocator with its two input streams (recorded with <see cref="CommandRecords"/>), helpers
/// that register textures and groups, and frames returned in <see cref="TransitionText"/>'s form.
/// </summary>
internal sealed class PlannerKit : IDisposable
{
    private long _frame;

    public PlannerKit()
    {
        Allocator = new TrackingAllocator(new HeapAllocator(), "planner-kit");
        Uploads = new CommandWriter(Allocator);
        Commands = new CommandWriter(Allocator);
        Planner = new FramePlanner(Allocator);
    }

    public TrackingAllocator Allocator { get; }

    public CommandWriter Uploads { get; }

    public CommandWriter Commands { get; }

    public FramePlanner Planner { get; }

    public void Texture(ulong texture, ulong defaultView, int mips = 1, int layers = 1)
    {
        Planner.States.AddTexture(texture, mips, layers, "tex" + texture.ToString(CultureInfo.InvariantCulture));
        Planner.Uses.AddView(defaultView, texture, new SubresourceRange(0, mips, 0, layers));
    }

    public void Group(ulong group, params ResourceUse[] uses) => Planner.Uses.Groups.AddPersistent(group, uses);

    /// <summary>Plans a frame, ends it as a submission does, empties both streams and returns the plan's lines.</summary>
    public List<string> Frame(params AcquiredTexture[] acquired)
    {
        List<string> lines = TransitionText.Lines(Planner.Plan(0, _frame++, Uploads, Commands, acquired).Commands);
        Planner.EndFrame();
        Uploads.Reset();
        Commands.Reset();
        return lines;
    }

    public void Dispose()
    {
        Planner.Dispose();
        Uploads.Dispose();
        Commands.Dispose();
        Allocator.ThrowIfLeaks();
    }
}
