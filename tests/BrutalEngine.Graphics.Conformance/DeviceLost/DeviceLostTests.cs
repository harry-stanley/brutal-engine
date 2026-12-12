using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Conformance.Lifetimes;
using BrutalEngine.Graphics.Conformance.Swapchain;
using BrutalEngine.Graphics.Internal;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.DeviceLost;

/// <summary>
/// The Device lost category (docs/design/graphics.md section 15; the contract is section 12): a loss forced through the
/// front end's fault seam at a fence wait, a submit, an acquire, a present and a resource creation, on a device with two
/// presenting windows. Each row checks the documented contract on the backend under test: the detecting call answers
/// with the loss and raises <see cref="GraphicsDevice.DeviceLost"/> once, naming itself; nothing raises it again;
/// <see cref="GraphicsDevice.Recover"/> calls the owners' <c>OnDeviceLost</c> newest first on the lost device and their
/// <c>OnDeviceRecreated</c> oldest first on the recovered one; every old handle of every kind is stale, the swapchain
/// images' included; and both swapchains keep their handles and come back, recreated at their next acquire.
/// </summary>
/// <remarks>
/// The Vulkan backend's own side of a recovery (the old device, instance and allocations released) is pinned by
/// Graphics.Vulkan.Tests' <c>RecoveryTests</c>; these rows hold for every backend. The seam is internal to Graphics,
/// which grants the suite its internals for this (section 12, "Who may use the seam").
/// </remarks>
[Collection(SwapchainGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class DeviceLostTests(ITestOutputHelper output)
{
    // The native code the injected loss carries (VK_ERROR_DEVICE_LOST's value); the front end must report it unchanged.
    private const int LossCode = -4;
    private const int SettleFrames = 10;
    private const int FramesAfterRecovery = 3;

    private static readonly Dictionary<string, (FaultSeam.Operation Seam, string Operation)> _points = new()
    {
        ["FenceWait"] = (FaultSeam.Operation.WaitForFrame, "BeginFrame"),
        ["Submit"] = (FaultSeam.Operation.Execute, "SubmitFrame"),
        ["Acquire"] = (FaultSeam.Operation.AcquireImage, "AcquireSwapchainImage"),
        ["Present"] = (FaultSeam.Operation.Present, "SubmitFrame"),
        ["ResourceCreation"] = (FaultSeam.Operation.CreateBuffer, "CreateBuffer"),
    };

    // The handle kinds the kit doesn't make as base objects; with its base objects, one object of every kind.
    private static readonly BackendObjectKind[] _derived =
    [
        BackendObjectKind.TextureView, BackendObjectKind.BindGroup, BackendObjectKind.GraphicsPipeline, BackendObjectKind.ComputePipeline,
    ];

    public static TheoryData<string> Points => new(_points.Keys);

    [Theory]
    [MemberData(nameof(Points))]
    public void ForcedAt_RaisesOnce_RecoverRecreatesSwapchainsAndOwners_OldHandlesStale(string point) => ConformanceFixture.Run(fixture =>
    {
        using var rig = LossRig.Open(fixture, output);
        GraphicsDevice device = rig.Device;
        (FaultSeam.Operation seam, string operation) = _points[point];
        List<(string Owner, string Call, bool Lost)> journal = [];
        Owner first = new("first", journal, device);
        Owner second = new("second", journal, device);
        using GpuOwnerRegistration firstRegistration = device.RegisterOwner(first);
        using GpuOwnerRegistration secondRegistration = device.RegisterOwner(second);
        var kit = new HandleKit(device);
        List<object> kept = [kit.Buffer, kit.Texture, kit.Sampler, kit.Module, kit.GroupLayout, kit.Layout];
        foreach (BackendObjectKind kind in _derived)
        {
            kept.Add(kit.Create(kind, $"kept {kind}"));
        }

        SwapchainImage[] images = Settle(rig);
        BufferHandle firstBuffer = first.Buffer;
        BufferHandle secondBuffer = second.Buffer;

        device.Faults.InjectLoss(seam, 1, new EngineError(ErrorKind.Unavailable, "injected loss", LossCode));
        rig.Log.ExpectLossLine(operation);
        Lose(rig, point);
        Assert.True(device.IsLost);
        DeviceLostEventArgs loss = Assert.Single(rig.Losses);
        Assert.Equal((operation, LossCode, false), (loss.Operation, loss.NativeCode, loss.TimedOut));
        AssertLostCallsRaiseNothing(rig);
        Assert.Empty(journal);

        Result recovered = device.Recover();

        Assert.True(recovered.IsSuccess, recovered.ToString());
        Assert.False(device.IsLost);
        Assert.Equal([("second", "lost", true), ("first", "lost", true), ("first", "recreated", false), ("second", "recreated", false)], journal);
        Assert.Single(rig.Losses);
        foreach (object handle in kept)
        {
            Assert.Equal(HandleKit.Value(handle), Assert.Throws<StaleHandleException>(() => kit.Destroy(handle)).Handle);
        }

        Assert.Equal(firstBuffer.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(firstBuffer)).Handle);
        Assert.Equal(secondBuffer.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(secondBuffer)).Handle);
        foreach (SwapchainImage image in images)
        {
            Assert.Equal(image.Texture.Value, Assert.Throws<StaleHandleException>(() => device.GetDefaultView(image.Texture)).Handle);
            Assert.Equal(image.View.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(image.View)).Handle);
        }

        AssertSwapchainsComeBack(rig);
        first.Release();
        second.Release();
        rig.Finish();
    });

    // Frames until both swapchains acquire twice in a row without recreating (bounded), so the loss frame starts from
    // swapchains whose first size has settled and both frame slots have been used; returns the last frame's images.
    private static SwapchainImage[] Settle(LossRig rig)
    {
        int acquired = 0;
        SwapchainImage[] images = [];
        for (int frame = 0; frame < SettleFrames && acquired < 2; frame++)
        {
            (FrameStatus begun, AcquireStatus a, AcquireStatus b, FrameStatus submitted, images) = rig.Frame();
            Assert.True(begun == FrameStatus.Ready && submitted == FrameStatus.Ready, $"settle frame {frame}: {begun}, {submitted}");
            acquired = a == AcquireStatus.Acquired && b == AcquireStatus.Acquired ? acquired + 1 : 0;
        }

        Assert.True(acquired == 2, $"The swapchains didn't settle in {SettleFrames} frames.");
        return images;
    }

    // Runs the call the armed point meets: a creation answers Unavailable with the loss's code; a frame answers with the
    // documented statuses per point and submits as DeviceLost.
    private static void Lose(LossRig rig, string point)
    {
        if (point == "ResourceCreation")
        {
            Result<BufferHandle> created = rig.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform, DebugName = "lost buffer" });
            Assert.Equal((ErrorKind.Unavailable, LossCode), (created.Error.Kind, created.Error.NativeCode));
            return;
        }

        (FrameStatus begun, AcquireStatus a, AcquireStatus b, FrameStatus submitted, _) = rig.Frame();
        (FrameStatus, AcquireStatus, AcquireStatus) expected = point switch
        {
            "FenceWait" => (FrameStatus.DeviceLost, AcquireStatus.DeviceLost, AcquireStatus.DeviceLost),
            "Acquire" => (FrameStatus.Ready, AcquireStatus.DeviceLost, AcquireStatus.DeviceLost),
            _ => (FrameStatus.Ready, AcquireStatus.Acquired, AcquireStatus.Acquired),
        };
        Assert.Equal(expected, (begun, Settled(a), Settled(b)));
        Assert.Equal(FrameStatus.DeviceLost, submitted);
    }

    // On the lost device a frame, a creation, a write and an idle wait answer with the loss and raise no second event.
    private static void AssertLostCallsRaiseNothing(LossRig rig)
    {
        GraphicsDevice device = rig.Device;
        (FrameStatus begun, AcquireStatus a, AcquireStatus b, FrameStatus submitted, _) = rig.Frame();
        Assert.Equal((FrameStatus.DeviceLost, AcquireStatus.DeviceLost, AcquireStatus.DeviceLost, FrameStatus.DeviceLost), (begun, a, b, submitted));
        Result<BufferHandle> created = device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform, DebugName = "refused buffer" });
        Assert.Equal((ErrorKind.Unavailable, LossCode), (created.Error.Kind, created.Error.NativeCode));
        Assert.Equal(ErrorKind.Unavailable, device.WaitIdle().Error.Kind);
        Assert.Single(rig.Losses);
    }

    // The swapchains keep their handles: the first frame after the recovery recreates each at its acquire, the next
    // frames acquire without recreating, and each reports an image of its window's size.
    private static void AssertSwapchainsComeBack(LossRig rig)
    {
        for (int frame = 0; frame < FramesAfterRecovery; frame++)
        {
            (FrameStatus begun, AcquireStatus a, AcquireStatus b, FrameStatus submitted, SwapchainImage[] images) = rig.Frame();
            AcquireStatus expected = frame == 0 ? AcquireStatus.Recreated : AcquireStatus.Acquired;
            Assert.True(begun == FrameStatus.Ready && submitted == FrameStatus.Ready, $"frame {frame} after the recovery: {begun}, {submitted}");
            Assert.True(frame == 0 ? (a, b) == (expected, expected) : (Settled(a), Settled(b)) == (expected, expected), $"frame {frame} after the recovery: {a}, {b}");
            for (int i = 0; i < 2; i++)
            {
                SwapchainInfo info = rig.Device.GetSwapchainInfo(rig.Swapchains[i]);
                Assert.Equal((info.Width, info.Height), (images[i].Width, images[i].Height));
            }
        }
    }

    // A recreation a compositor asks for (suboptimal or out of date) counts as an acquire outside the recovery frame.
    private static AcquireStatus Settled(AcquireStatus status) => status == AcquireStatus.Recreated ? AcquireStatus.Acquired : status;

    // An owner holding one buffer: it drops the buffer unreleased at a loss and makes a new one at the recreation,
    // journaling each call with whether the device was lost then.
    private sealed class Owner : IGpuResourceOwner
    {
        private readonly string _name;
        private readonly List<(string Owner, string Call, bool Lost)> _journal;
        private readonly GraphicsDevice _device;

        public Owner(string name, List<(string Owner, string Call, bool Lost)> journal, GraphicsDevice device)
        {
            (_name, _journal, _device) = (name, journal, device);
            Buffer = Make(device);
        }

        public BufferHandle Buffer { get; private set; }

        public void OnDeviceLost(GraphicsDevice device)
        {
            Assert.Same(_device, device);
            _journal.Add((_name, "lost", device.IsLost));
            Buffer = default;
        }

        public Result OnDeviceRecreated(GraphicsDevice device)
        {
            Assert.Same(_device, device);
            _journal.Add((_name, "recreated", device.IsLost));
            Buffer = Make(device);
            return Result.Success;
        }

        public void Release() => _device.Destroy(Buffer);

        private BufferHandle Make(GraphicsDevice device)
        {
            Result<BufferHandle> buffer = device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Uniform, DebugName = $"{_name} owner buffer" });
            Assert.True(buffer.IsSuccess, buffer.ToString());
            return buffer.Value;
        }
    }
}
