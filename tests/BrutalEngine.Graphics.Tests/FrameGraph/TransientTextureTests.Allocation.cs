using System;
using BrutalEngine.Core;
using Xunit;
using Op = BrutalEngine.TestUtilities.FakeBackendOperation;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>Frames that create transient textures from a warm pool allocate no managed memory, on a lost device too.</summary>
public sealed partial class TransientTextureTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WarmFrames_DoNotAllocate(int framesInFlight)
    {
        const int Frames = 1000;
        _fixture.Script.RecordCalls = false;
        _fixture.Script.RecordPlans = false;
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { FramesInFlight = framesInFlight });
        TextureDescription[] descriptions =
        [
            _light,
            _light with { Width = 128, DebugName = "bloom" },
            _light with { Format = TextureFormat.Rgba8Unorm, DebugName = "ui" },
            _light with { Height = 64, DebugName = "blur" },
        ];
        var attachments = new ColorAttachment[descriptions.Length];

        // Every frame creates the four targets, clears them in one pass, loads them in a second, and submits, which makes
        // their handles stale. The pool is warm once every frame slot has run a frame: the frames in flight each hold
        // their own targets, and the warm-up frames also grow the tables and every slot's stream.
        int warmUpFrames = framesInFlight;
        long checksum = 0;
        long before = 0;
        for (int i = 0; i < Frames + warmUpFrames; i++)
        {
            if (i == warmUpFrames)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
            }

            _ = device.BeginFrame(out CommandList commands);
            for (int t = 0; t < descriptions.Length; t++)
            {
                Result<TextureHandle> created = commands.CreateTransientTexture(descriptions[t]);
                checksum += created.IsSuccess ? 1 : -100_000;
                attachments[t] = new ColorAttachment(device.GetDefaultView(created.Value), LoadOp.Clear, StoreOp.Store);
            }

            commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments }).End();
            for (int t = 0; t < attachments.Length; t++)
            {
                attachments[t] = attachments[t] with { Load = LoadOp.Load };
            }

            commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments }).End();
            checksum += (long)device.SubmitFrame(commands);
        }

        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocatedBytes);
        Assert.Equal((Frames + warmUpFrames) * (long)descriptions.Length, checksum);

        // On a lost device every request is refused without allocating, warm or not.
        _ = device.BeginFrame(out CommandList lostFrame);
        _fixture.Script.FailNext(Op.CreateBuffer, new EngineError(ErrorKind.Unavailable, "lost", -4));
        Assert.True(device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }).IsFailure);
        _ = device.SubmitFrame(lostFrame);
        long refusals = 0;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            _ = device.BeginFrame(out CommandList commands);
            refusals += commands.CreateTransientTexture(descriptions[i % descriptions.Length]).IsFailure ? 1 : 0;
            refusals += commands.CreateTransientTexture(_light with { Width = 5 }).IsFailure ? 1 : 0;
            _ = device.SubmitFrame(commands);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(2 * Frames, refusals);
    }
}
