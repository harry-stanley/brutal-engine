using System;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>
/// An overlay on a device whose backend is a <see cref="TextureBackend"/>, driven one frame at a time: <c>BeginFrame</c>,
/// raw ImGui content, the frame-finish step, then the texture step. One per test; disposing it disposes the overlay, the
/// device and the fixture, which checks its allocator for leaks.
/// </summary>
internal sealed class TextureRig : IDisposable
{
    /// <summary>Creates the device, registers the probe when given, then creates the overlay.</summary>
    /// <param name="probe">A device-loss owner registered before the overlay, so it runs right after the overlay's callback.</param>
    public TextureRig(IGpuResourceOwner? probe = null)
    {
        Backend = new TextureBackend(new FakeGraphicsBackend(Script));
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = Host.Logger }).Value;
        Probe = probe is null ? null : Device.RegisterOwner(probe);
        Overlay = Overlay.Create(Host.Options() with { Device = Device }, Host.Native, Host.Allocator).Value;
    }

    public OverlayFixture Host { get; } = new();

    public FakeBackendScript Script { get; } = new();

    public TextureBackend Backend { get; }

    public GraphicsDevice Device { get; }

    public GpuOwnerRegistration? Probe { get; }

    public Overlay Overlay { get; }

    public TextureTable Table => Overlay.Gpu!.Textures;

    /// <summary>The device's front-end count of live objects.</summary>
    public int LiveObjects => Device.Statistics.LiveObjects;

    /// <summary>Text at <paramref name="size"/>, so ImGui bakes its glyphs at that size.</summary>
    public static Action Text(float size) => () =>
    {
        ImGui.PushFont(default, size);
        ImGui.Text("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789"u8);
        ImGui.PopFont();
    };

    /// <summary>Starts a frame, draws <paramref name="content"/> and finishes the frame, without the texture step.</summary>
    public void Layout(Action? content = null)
    {
        Host.Frame(Overlay);
        if (content is not null)
        {
            OverlayFixture.Draw(Overlay, content);
        }

        Overlay.FinishFrame();
    }

    /// <summary>A whole frame: <see cref="Layout"/>, then the texture step's result.</summary>
    public Result Frame(Action? content = null)
    {
        Layout(content);
        return Overlay.UpdateTextures();
    }

    /// <summary>Begins and submits an empty device frame, which lands the writes made so far.</summary>
    public void SubmitFrame() => SubmitFrames(1);

    /// <summary>Submits <paramref name="count"/> empty device frames: enough frames release what the first one used.</summary>
    public void SubmitFrames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = Device.BeginFrame(out CommandList commands);
            Assert.Equal(FrameStatus.Ready, Device.SubmitFrame(commands));
        }
    }

    /// <summary>Loses the device as a driver would: its next frame's open fails with <see cref="ErrorKind.Unavailable"/>.</summary>
    public void LoseDevice()
    {
        Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
        _ = Device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, Device.SubmitFrame(commands));
    }

    public void Recover()
    {
        Result recovered = Device.Recover();
        Assert.True(recovered.IsSuccess, recovered.ToString());
    }

    /// <summary>The textures of the draw data ImGui last rendered, in list order.</summary>
    public Texture[] Textures() => OverlayFixture.ReadContext(Overlay, _ =>
    {
        ImDrawDataPtr data = ImGui.GetDrawData();
        return data.IsNull() ? [] : data.Textures.Value.Span.ToArray().Select(t => new Texture(t)).ToArray();
    });

    /// <summary>Runs <paramref name="change"/> on the <paramref name="index"/>th texture inside the overlay's scope.</summary>
    public void Change(int index, Action<ImTextureDataPtr> change) =>
        OverlayFixture.Draw(Overlay, () => change(ImGui.GetDrawData().Textures.Value[index]));

    /// <summary>Fills a texture's pixels with a pattern unique to <paramref name="seed"/> and each byte's place.</summary>
    public void Fill(int index, uint seed) => Change(index, t =>
    {
        byte[] pattern = new byte[t.GetSizeInBytes()];
        for (int i = 0; i < pattern.Length; i++)
        {
            pattern[i] = (byte)((((uint)i + 1) * 2654435761u ^ (seed * 40503u)) >> 24);
        }

        Marshal.Copy(pattern, 0, (nint)t.GetPixels(), pattern.Length);
    });

    /// <summary>The backend id of the bind group <see cref="TextureTable.Lookup"/> returns for <paramref name="id"/>.</summary>
    public ulong BindGroupId(nint id) => Backend.LastFake.Objects.GetId(Table.Lookup(id));

    /// <summary>The ids and kinds the newest fake device destroyed, in order.</summary>
    public (ulong Id, BackendObjectKind Kind)[] Destroyed() =>
        [.. Backend.LastFake.Calls.Where(c => c.Operation == FakeBackendOperation.Destroy).Select(c => (c.Id, c.Kind!.Value))];

    public void Dispose()
    {
        try
        {
            Overlay.Dispose();
            Probe?.Dispose();
            Device.Dispose();
        }
        finally
        {
            Host.Dispose();
        }
    }

    /// <summary>A copy of one <c>ImTextureData</c>'s fields and pixels.</summary>
    internal readonly record struct Texture(nint Data, ImTextureStatus Status, ImTextureFormat Format, int Width, int Height, nint TexId, ImTextureRect UpdateRect, int Pitch, byte[] Pixels)
    {
        public unsafe Texture(ImTextureDataPtr t)
            : this((nint)t.Ptr, t.Status, t.Format, t.Width, t.Height, t.TexID.Value, t.UpdateRect, t.GetPitch(), Copy(t))
        {
        }

        private static byte[] Copy(ImTextureDataPtr t)
        {
            byte[] pixels = new byte[t.Pixels.IsNull() ? 0 : t.GetSizeInBytes()];
            Marshal.Copy((nint)t.GetPixels(), pixels, 0, pixels.Length);
            return pixels;
        }
    }
}
