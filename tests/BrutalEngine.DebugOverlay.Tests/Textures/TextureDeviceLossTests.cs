using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;
using Texture = BrutalEngine.DebugOverlay.Tests.Textures.TextureRig.Texture;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>The overlay's textures across a device loss (docs/design/debug-overlay.md section 4, "Device loss").</summary>
public sealed unsafe class TextureDeviceLossTests
{
    [Fact]
    public void DeviceLost_InvalidatesIssuedTextures()
    {
        TextureRig? rig = null;
        nint[] issued = [];
        (ImTextureStatus, nint)[]? seen = null;
        (int Live, int Calls)? counts = null;

        // Registered before the overlay, the probe runs right after its OnDeviceLost and reads what that left.
        using var created = new TextureRig(new ProbeOwner(device =>
        {
            seen = OverlayFixture.ReadContext(rig!.Overlay, _ => issued.Select(p =>
            {
                var t = new ImTextureDataPtr((ImTextureData*)p);
                return (t.Status, t.TexID.Value);
            }).ToArray());
            counts = (device.Statistics.LiveObjects, rig.Backend.LastFake.Calls.Count);
        }));
        rig = created;
        Assert.True(rig.Frame().IsSuccess);
        Assert.True(rig.Frame(TextureRig.Text(60f)).IsSuccess);
        issued = [.. rig.Textures().Select(t => t.Data)];
        Assert.Equal(2, issued.Length);
        rig.LoseDevice();
        (int, int) before = (rig.LiveObjects, rig.Backend.LastFake.Calls.Count);

        rig.Recover();

        // Both issued textures read the invalid id and Destroyed, with no device call and nothing destroyed, and the table
        // forgot both ids.
        Assert.NotNull(seen);
        Assert.Equal([(ImTextureStatus.Destroyed, 0), (ImTextureStatus.Destroyed, 0)], seen);
        Assert.Equal(before, counts);
        Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup(1));
        Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup(2));

        // ImGui drops the old atlas, which it was destroying anyway, and asks for the current one again.
        Assert.True(rig.Frame().IsSuccess);
        Texture again = Assert.Single(rig.Textures());
        Assert.Equal((issued[1], ImTextureStatus.OK, 1), (again.Data, again.Status, (int)again.TexId));
    }

    [Fact]
    public void AfterRecover_ReuploadsAtlas()
    {
        using var rig = new TextureRig();
        rig.Layout();
        rig.Fill(0, 3);
        Texture first = Assert.Single(rig.Textures());
        Assert.True(rig.Overlay.UpdateTextures().IsSuccess);
        rig.LoseDevice();
        rig.Recover();

        Result result = rig.Frame();

        // ImGui asked for the destroyed atlas again with the pixels it kept, and the overlay created it on the new device
        // from the same description and staged every texel.
        Assert.True(result.IsSuccess, result.ToString());
        Texture again = Assert.Single(rig.Textures());
        Assert.Equal((first.Data, ImTextureStatus.OK, 1), (again.Data, again.Status, (int)again.TexId));
        Assert.Equal(first.Pixels, again.Pixels);
        Assert.Equal(2, rig.Backend.Textures.Count);
        Assert.Equal(rig.Backend.Textures[0].Description, rig.Backend.Textures[1].Description);
        Assert.True(rig.Backend.Holds(first.Pixels, first.Pitch, 0, 0, first.Width, first.Height));
        Assert.Equal(rig.Backend.BindGroups[1].Id, rig.BindGroupId(1));
        Assert.Equal(8, rig.LiveObjects);
    }

    [Fact]
    public void BeforeObjectsRecreated_ReturnsUnavailable()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        rig.LoseDevice();

        // The overlay's sampler can't be recreated: Recover fails after the device itself is back.
        rig.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.OutOfMemory, "scripted sampler failure", 5));
        Assert.True(rig.Device.Recover().IsFailure);
        Assert.False(rig.Device.IsLost);
        int calls = rig.Backend.LastFake.Calls.Count;

        Result result = rig.Frame();

        // The atlas's new request is refused before the device is asked for anything, and keeps its status.
        Assert.Equal(ErrorKind.Unavailable, result.Error.Kind);
        Assert.Equal("Overlay: its GPU objects were lost with the device and aren't recreated yet.", result.Error.Message);
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);
        Texture kept = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.WantCreate, 0), (kept.Status, (int)kept.TexId));
    }

    [Fact]
    public void DeviceLost_FailureKindStaysLoggedOnce()
    {
        using var rig = new TextureRig();
        var memory = new EngineError(ErrorKind.OutOfMemory, "scripted out of memory", 1);
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, memory);
        Assert.Equal(memory, rig.Frame().Error);
        rig.LoseDevice();
        rig.Recover();

        // The same kind fails again on the recovered device: the warning logged before the loss stays the only one.
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, memory);
        Assert.Equal(memory, rig.Frame().Error);
        Assert.Single(rig.Host.Warnings());
    }

    private sealed class ProbeOwner(Action<GraphicsDevice> onLost) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => onLost(device);

        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }
}
