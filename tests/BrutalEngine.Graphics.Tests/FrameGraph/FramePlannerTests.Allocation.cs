using System;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using Xunit;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>Planning steady frames allocates no managed memory (docs/design/graphics.md sections 10 and 14).</summary>
public sealed partial class FramePlannerTests
{
    private const int SteadyFrames = 1000;

    [Fact]
    public void Plan_DoesNotAllocate()
    {
        // Frame groups and a mipped, layered texture beside the persistent ones; staging blocks 90 and 91 are dropped and
        // re-added every frame, as the device's are.
        _kit.Texture(10, 20, mips: 3, layers: 2);
        _kit.Planner.States.AddBuffer(3);
        _kit.Group(45, ResourceUse.Buffer(3, ResourceState.UniformRead, ShaderStages.Vertex), ResourceUse.Texture(10, ResourceState.SampledRead, new SubresourceRange(0, 3, 0, 2), F));
        RecordSteadyFrame();
        long checksum = 0;
        for (int i = 0; i < 8; i++)
        {
            checksum += SteadyFrame();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < SteadyFrames; i++)
        {
            checksum += SteadyFrame();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(checksum > 0);
    }

    // Uploads, then 20 passes: render passes with attachments, groups, vertex and index buffers, compute passes writing
    // storage, copies between buffers and textures. Recorded once: planning reads the streams and leaves them as they are.
    private void RecordSteadyFrame()
    {
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 1);
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 1);
        CommandRecords.CopyToTexture(_kit.Uploads, 91, 10, mip: 2, layer: 1);
        for (int pass = 0; pass < 20; pass++)
        {
            switch (pass % 5)
            {
                case 0:
                    CommandRecords.RenderPass(Commands, [15, 16], groups: [41, 45], vertex: 1, index: 2);
                    break;
                case 1:
                    CommandRecords.ComputePass(Commands, 40, 42);
                    break;
                case 2:
                    CommandRecords.CopyTexture(Commands, 10, 7, sourceMip: 1, destinationMip: 1, sourceLayer: 1);
                    break;
                case 3:
                    CommandRecords.CopyBuffer(Commands, 1, 2);
                    break;
                default:
                    CommandRecords.RenderPass(Commands, [20], groups: [43], vertex: 2);
                    break;
            }
        }
    }

    // One frame of the recorded streams with the acquired image cleared and presented, ended as a submission ends it.
    private long SteadyFrame()
    {
        FramePlan plan = _kit.Planner.Plan(0, 0, _kit.Uploads, Commands, [new AcquiredTexture(8, Clear: true)]);
        int length = plan.Commands.Length;
        _kit.Planner.EndFrame();
        return length;
    }
}
