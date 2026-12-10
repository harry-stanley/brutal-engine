using System;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>Frames that create transient textures from a warm pool allocate no managed memory, on a lost device too.</summary>
public sealed partial class TransientTextureTests
{
    [Fact]
    public void WarmFrames_DoNotAllocate()
    {
        const int Frames = 1000;
        const int WarmUpFrames = 8;
        _fixture.Script.RecordCalls = false;
        _fixture.Script.RecordPlans = false;
        TextureDescription[] descriptions =
        [
            _light,
            _light with { Width = 128, DebugName = "bloom" },
            _light with { Format = TextureFormat.Rgba8Unorm, DebugName = "ui" },
            _light with { Height = 64, DebugName = "blur" },
        ];
        var attachments = new ColorAttachment[descriptions.Length];

        // Every frame creates the four targets, clears them in one pass, loads them in a second, and submits, which makes
        // their handles stale; the warm-up frames create them and grow the tables and both slots' streams.
        long checksum = 0;
        long before = 0;
        for (int i = 0; i < Frames + WarmUpFrames; i++)
        {
            if (i == WarmUpFrames)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
            }

            _ = _device.BeginFrame(out CommandList commands);
            for (int t = 0; t < descriptions.Length; t++)
            {
                Result<TextureHandle> created = commands.CreateTransientTexture(descriptions[t]);
                checksum += created.IsSuccess ? 1 : -100_000;
                attachments[t] = new ColorAttachment(_device.GetDefaultView(created.Value), LoadOp.Clear, StoreOp.Store);
            }

            commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments }).End();
            for (int t = 0; t < attachments.Length; t++)
            {
                attachments[t] = attachments[t] with { Load = LoadOp.Load };
            }

            commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = attachments }).End();
            checksum += (long)_device.SubmitFrame(commands);
        }

        long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocatedBytes);
        Assert.Equal((Frames + WarmUpFrames) * (long)descriptions.Length, checksum);

        // On a lost device every request is refused without allocating, warm or not.
        _ = _device.BeginFrame(out CommandList lostFrame);
        LoseInFrame();
        _ = _device.SubmitFrame(lostFrame);
        long refusals = 0;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            _ = _device.BeginFrame(out CommandList commands);
            refusals += commands.CreateTransientTexture(descriptions[i % descriptions.Length]).IsFailure ? 1 : 0;
            refusals += commands.CreateTransientTexture(_light with { Width = 5 }).IsFailure ? 1 : 0;
            _ = _device.SubmitFrame(commands);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(2 * Frames, refusals);
    }
}
