using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Tests.Planning;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>Retained batches when the device is lost and recovered, and disposed in any order with their renderer.</summary>
public sealed class RetainedBatchLossTests
{
    // Three batches with 1, 2 and 3 instances. The second is disposed while the device is lost.
    [Theory]
    [InlineData("drawn")]
    [InlineData("never drawn")]
    [InlineData("edited while lost")]
    [InlineData("replaced while lost")]
    [InlineData("lost while it uploads")]
    [InlineData("lost twice")]
    public void Recovery_DrawsAgain(string when)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        Sprite2D[][] sprites = [Sprites(0, 1), Sprites(10, 2), Sprites(20, 3)];
        RetainedBatch2D[] batches = [.. sprites.Select(each => rig.NewBatch(each))];
        BufferDescription[] buffers = Buffers(rig);
        if (when == "lost while it uploads")
        {
            rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.Unavailable, "scripted loss"));
            Assert.Equal("scripted loss", Draw(rig, swapchain, batches).Result.Error.Message);
        }
        else
        {
            Assert.True(when == "never drawn" || Draw(rig, swapchain, batches).Result.IsSuccess);
            rig.LoseDevice();
        }

        batches[1].Dispose();
        if (when == "edited while lost")
        {
            batches[2].SetInstance(1, sprites[2][1] = RendererRig.At(99f, default));
        }
        else if (when == "replaced while lost")
        {
            batches[2].SetInstances(sprites[2] = Sprites(30, 5));
        }

        int made = Buffers(rig).Length;
        Assert.True(rig.Device.Recover().IsSuccess);
        if (when == "lost twice")
        {
            rig.LoseDevice();
            made = Buffers(rig).Length;
            Assert.True(rig.Device.Recover().IsSuccess);
        }

        // The buffers as they were, in the order the batches were made in, and nothing for the disposed one.
        Assert.Equal([buffers[0], buffers[2]], Buffers(rig)[made..]);
        Assert.Equal((2, true, true), (rig.Renderer.RetainedBatches, batches[0].IsDirty, batches[2].IsDirty));
        RecordedFrame drawn = Draw(rig, swapchain, batches[0], batches[2]);
        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        Assert.Equal([(0L, 48L), (0L, sprites[2].Length * 48L)], drawn.Uploads.Select(upload => (upload.Offset, upload.Size)));
        AssertDrawn(drawn, sprites[0], sprites[2]);
        RecordedFrame next = Draw(rig, swapchain, batches[0], batches[2]);
        Assert.Empty(next.Uploads);
        AssertDrawn(next, sprites[0], sprites[2]);
    }

    // The buffer of the second of three can't be made: the first batch draws, and the others are refused until a recovery that
    // makes all of them.
    [Fact]
    public void FailedRecovery_ReturnsTheFirstError()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();

        RetainedBatch2D[] batches = FailTheSecondBuffer(rig);

        AssertDrawn(Draw(rig, swapchain, batches[0]), Sprites(0, 1));
        foreach (RetainedBatch2D batch in batches[1..])
        {
            ArgumentException e = Assert.Throws<ArgumentException>(() => Draw(rig, swapchain, batch));
            Assert.Equal("Renderer2D.Record: the batch of retained draw 0 of packet 'World' has no buffer: the last recovery of the device hasn't made it.", e.Message);
            Assert.Empty(rig.LastPasses());
        }

        rig.LoseDevice();
        Assert.True(rig.Device.Recover().IsSuccess);
        AssertDrawn(Draw(rig, swapchain, batches), Sprites(0, 1), Sprites(1, 1), Sprites(2, 1));
    }

    // The first of three batches has its buffer, and the others have none. A view that draws the first alone comes before the
    // one with the mistakes, which are looked for draw by draw, in each the disposal first.
    [Theory]
    [InlineData("no buffer", "retained draw 1 of packet 'World' has no buffer")]
    [InlineData("no buffer, not drawn", "retained draw 1 of packet 'World' has no buffer")]
    [InlineData("no buffer, no instances", "retained draw 1 of packet 'World' has no buffer")]
    [InlineData("no buffer, then disposed", "retained draw 1 of packet 'World' has no buffer")]
    [InlineData("disposed, then no buffer", "retained draw 1 of packet 'World' was disposed after Prepare")]
    [InlineData("disposed and no buffer", "retained draw 1 of packet 'World' was disposed after Prepare")]
    [InlineData("no buffer, packet changed", "the packet 'World' was changed after Prepare")]
    public void BatchWithoutABuffer_IsRefusedBeforeTheFirstPass(string mistakes, string message)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D[] batches = FailTheSecondBuffer(rig);
        RetainedDraw2D draw = new() { Texture = rig.Renderer.WhiteTexture, Transform = Matrix3x2.Identity };
        FramePacket2D good = rig.NewPacket();
        good.AddRetained(batches[0], draw);
        FramePacket2D bad = rig.NewPacket();
        bad.AddRetained(batches[0], draw);
        bad.AddRetained(batches[1], mistakes == "no buffer, not drawn" ? draw with { Transform = default } : draw);
        bad.AddRetained(batches[2], draw);
        if (mistakes == "no buffer, no instances")
        {
            batches[1].SetInstances([]);
        }

        rig.Renderer.Prepare([RendererRig.View(swapchain, good), RendererRig.View(swapchain, bad)]);
        switch (mistakes)
        {
            case "no buffer, then disposed":
                batches[2].Dispose();
                break;
            case "disposed, then no buffer" or "disposed and no buffer":
                batches[1].Dispose();
                break;
            case "no buffer, packet changed":
                bad.Clear();
                break;
            default:
                break;
        }

        int groups = rig.Recorder.BindGroups.Count;
        Exception e = Assert.ThrowsAny<Exception>(() => rig.Record());

        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Equal(
            message.EndsWith("buffer", StringComparison.Ordinal) ? typeof(ArgumentException)
                : mistakes.StartsWith("disposed", StringComparison.Ordinal) ? typeof(ObjectDisposedException) : typeof(InvalidOperationException),
            e.GetType());

        // Nothing is recorded or uploaded, not even for the view before it.
        Assert.Empty(rig.LastPasses());
        Assert.Equal((0, true, groups), (rig.Renderer.RetainedUploadBytes, batches[0].IsDirty, rig.Recorder.BindGroups.Count));
        Assert.Contains("there is no plan", Assert.Throws<InvalidOperationException>(() => rig.Record()).Message, StringComparison.Ordinal);
        AssertDrawn(Draw(rig, swapchain, batches[0]), Sprites(0, 1));

        rig.LoseDevice();
        Assert.True(rig.Device.Recover().IsSuccess);
        RetainedBatch2D[] left = [.. batches.Where(batch => !batch.IsDisposed && batch.Count > 0)];
        AssertDrawn(Draw(rig, swapchain, left), [.. left.Select(batch => Sprites(Array.IndexOf(batches, batch), 1))]);
    }

    // Lost again before a recovery that works: that isn't the game's mistake.
    [Fact]
    public void BatchWithoutABuffer_OnALostDevice_IsUnavailable()
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D[] batches = FailTheSecondBuffer(rig);
        FramePacket2D packet = rig.NewPacket();
        packet.AddRetained(batches[1], new RetainedDraw2D { Texture = rig.Renderer.WhiteTexture, Transform = Matrix3x2.Identity });
        rig.Renderer.Prepare([RendererRig.View(swapchain, packet)]);
        rig.LoseDevice();

        Assert.Equal(ErrorKind.Unavailable, rig.Record().Result.Error.Kind);
    }

    // What another owner of the device does in its callbacks. The device calls the older owners last when it is lost, when the
    // batches have forgotten their buffers, and first when it is back, before the batches get new ones.
    [Theory]
    [InlineData("dispose", true)]
    [InlineData("dispose", false)]
    [InlineData("create", true)]
    [InlineData("create", false)]
    [InlineData("edit", true)]
    [InlineData("edit", false)]
    public void OtherOwner_InTheRecovery(string what, bool isOlder)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D? batch = null;
        RetainedBatch2D? added = null;
        int destroyed = 0;
        Owner owner = new(OnLost, OnRecreated);
        using GpuOwnerRegistration? older = isOlder ? rig.Device.RegisterOwner(owner) : null;
        batch = rig.NewBatch(Sprites(5, 2));
        RetainedBatch2D other = rig.NewBatch(Sprites(0, 1));
        using GpuOwnerRegistration? newer = isOlder ? null : rig.Device.RegisterOwner(owner);
        Assert.True(Draw(rig, swapchain, batch, other).Result.IsSuccess);
        int objects = rig.Device.Statistics.LiveObjects;
        rig.LoseDevice();

        Assert.True(rig.Device.Recover().IsSuccess);

        // One buffer for each batch there is, and a destroyed one only while the batch still had it.
        Assert.Equal(objects + (what == "dispose" ? -1 : what == "create" ? 1 : 0), rig.Device.Statistics.LiveObjects);
        Assert.Equal(what == "dispose" && !isOlder ? 1 : 0, destroyed);
        RecordedFrame drawn = Draw(rig, swapchain, [other, .. new[] { batch, added }.OfType<RetainedBatch2D>().Where(each => !each.IsDisposed)]);
        Assert.True(drawn.Result.IsSuccess, drawn.Result.ToString());
        AssertDrawn(drawn, [Sprites(0, 1), .. what switch
        {
            "dispose" => Array.Empty<Sprite2D[]>(),
            "create" => [Sprites(5, 2), Sprites(8, 1)],
            _ => [[.. Sprites(5, 1), .. Sprites(70, 1)]],
        }]);

        void OnLost()
        {
            int before = rig.Device.Statistics.LiveObjects;
            if (what == "dispose")
            {
                batch!.Dispose();
            }
            else if (what == "edit")
            {
                batch!.SetInstance(1, Sprites(70, 1)[0]);
            }

            destroyed = before - rig.Device.Statistics.LiveObjects;
        }

        void OnRecreated()
        {
            if (what == "create")
            {
                added = rig.NewBatch(Sprites(8, 1));
            }
        }
    }

    [Theory]
    [InlineData("live", false)]
    [InlineData("live", true)]
    [InlineData("lost", false)]
    [InlineData("lost", true)]
    [InlineData("recovered", false)]
    [InlineData("recovered", true)]
    [InlineData("recovery failed", false)]
    [InlineData("recovery failed", true)]
    public void Dispose_InAnyOrder(string device, bool rendererFirst)
    {
        using RendererRig rig = new();
        SwapchainHandle swapchain = rig.NewSwapchain();
        RetainedBatch2D[] batches = [.. Enumerable.Range(0, 3).Select(i => rig.NewBatch(Sprites(i, 1)))];
        Assert.True(Draw(rig, swapchain, batches).Result.IsSuccess);
        if (device != "live")
        {
            rig.LoseDevice();
        }

        if (device.StartsWith("recover", StringComparison.Ordinal))
        {
            // The first object that a recovery makes is the renderer's, so then no batch gets a buffer.
            rig.Recorder.FailAt = device == "recovery failed" ? rig.Recorder.Created.Count : -1;
            Assert.Equal(device == "recovered", rig.Device.Recover().IsSuccess);
            rig.Recorder.FailAt = -1;
        }

        Action[] disposals = [batches[2].Dispose, batches[0].Dispose, rig.Renderer.Dispose, batches[1].Dispose];
        foreach (Action dispose in rendererFirst ? disposals.Reverse() : disposals)
        {
            dispose();
        }

        // Neither the device nor the allocator has anything of them, on a device that stays lost too. Again does nothing.
        rig.DestroySwapchains();
        rig.RendererMemory.ThrowIfLeaks();
        rig.Device.ThrowIfLeaks();
        Assert.Equal(0, rig.Renderer.RetainedBatches);
        Assert.All(disposals, dispose => dispose());
        Assert.All(batches, batch => Assert.True(batch.IsDisposed));
    }

    [Fact]
    public void Batches_ShareOneOwner()
    {
        using RendererRig rig = new();
        _ = rig.Renderer;
        int owners = OwnerCount(rig.Device);

        _ = rig.NewBatch();
        rig.NewBatch().Dispose();
        _ = rig.NewBatch();

        Assert.Equal(owners + 1, OwnerCount(rig.Device));
        rig.Renderer.Dispose();
        Assert.Equal(0, OwnerCount(rig.Device));
    }

    // The renderer has no objects of its own left that could say so: only a batch that was made after a failed recovery.
    [Fact]
    public void DeviceDisposedFirst_AfterAFailedRecovery_Throws()
    {
        using RendererRig rig = new();
        PlanningAllocator memory = new();
        GraphicsDevice device = GraphicsDevice.Create(rig.Recorder, new GraphicsDeviceOptions { Logger = rig.Options.Logger }).Value;
        Renderer2D renderer = Renderer2D.Create(rig.Options with { Device = device, Allocator = memory }).Value;
        rig.Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss"));
        _ = device.BeginFrame(out CommandList commands);
        _ = device.SubmitFrame(commands);
        rig.Recorder.FailAt = rig.Recorder.Created.Count;
        Assert.True(device.Recover().IsFailure);
        RetainedBatch2D batch = renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = 1 }).Value;
        device.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(renderer.Dispose);

        Assert.Equal((typeof(GraphicsDevice).FullName, true), (e.ObjectName, batch.IsDisposed));
        memory.ThrowIfLeaks();
    }

    // Three batches after a recovery that made the first one's buffer and failed at the second's.
    private static RetainedBatch2D[] FailTheSecondBuffer(RendererRig rig)
    {
        RetainedBatch2D[] batches = [.. Enumerable.Range(0, 3).Select(i => rig.NewBatch(Sprites(i, 1)))];
        int objects = rig.Recorder.Created.Count;
        rig.LoseDevice();
        rig.Recorder.FailAt = rig.Recorder.Created.Count + objects - 2;
        Assert.Equal(rig.Recorder.Error, rig.Device.Recover().Error);
        Assert.Equal(rig.Recorder.FailAt + 1, rig.Recorder.Created.Count);
        return batches;
    }

    // Draws batches where their instances are, in the order given.
    private static RecordedFrame Draw(RendererRig rig, SwapchainHandle swapchain, params RetainedBatch2D[] batches)
    {
        FramePacket2D packet = rig.NewPacket();
        foreach (RetainedBatch2D batch in batches)
        {
            packet.AddRetained(batch, new RetainedDraw2D { Texture = rig.Renderer.WhiteTexture, Transform = Matrix3x2.Identity });
        }

        return rig.Draw(RendererRig.View(swapchain, packet));
    }

    private static void AssertDrawn(RecordedFrame drawn, params Sprite2D[][] expected) => Assert.Equal(
        expected.Select(sprites => sprites.Select(sprite => SpriteInstance.Create(sprite, 0)).ToArray()), Assert.Single(drawn.Passes).Draws.Select(draw => draw.Instances));

    private static Sprite2D[] Sprites(int first, int count) => [.. Enumerable.Range(first, count).Select(x => RendererRig.At(x, default))];

    // The buffers asked for so far, without the device's own upload memory.
    private static BufferDescription[] Buffers(RendererRig rig) =>
        [.. rig.Recorder.All<BufferDescription>().Where(buffer => buffer.Memory == MemoryIntent.GpuOnly)];

    // Internal to Graphics. A new name for it fails here at run time, not in the build.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_RegisteredOwnerCount")]
    private static extern int OwnerCount(GraphicsDevice device);

    private sealed class Owner(Action lost, Action recreated) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => lost();

        public Result OnDeviceRecreated(GraphicsDevice device)
        {
            recreated();
            return Result.Success;
        }
    }
}
