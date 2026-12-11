using System;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;
using Texture = BrutalEngine.DebugOverlay.Tests.Textures.TextureRig.Texture;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>ImGui's texture requests and how the overlay honours each (docs/design/debug-overlay.md section 4, "Textures").</summary>
public sealed unsafe class TextureRequestTests
{
    [Fact]
    public void FirstFrame_CreatesAtlas()
    {
        using var rig = new TextureRig();
        rig.Layout();
        rig.Fill(0, 1);
        Texture atlas = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.WantCreate, ImTextureFormat.RGBA32, 0), (atlas.Status, atlas.Format, (int)atlas.TexId));

        Result result = rig.Overlay.UpdateTextures();

        // One Rgba8Unorm texture of the atlas's size, sampled and copied into, with every texel staged at the atlas's pitch.
        Assert.True(result.IsSuccess, result.ToString());
        (ulong texture, TextureDescription description, ulong view) = Assert.Single(rig.Backend.Textures);
        Assert.Equal(
            new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = atlas.Width, Height = atlas.Height, Usage = TextureUsage.Sampled | TextureUsage.CopyDestination, DebugName = "DebugOverlay texture" },
            description);
        Assert.True(rig.Backend.Holds(atlas.Pixels, atlas.Pitch, 0, 0, atlas.Width, atlas.Height));

        // A persistent bind group on the overlay's layout: the texture's default view at binding 0, the sampler at 1.
        OverlayGpuObjects gpu = rig.Overlay.Gpu!;
        (ulong group, BindGroupLayoutHandle layout, BindGroupEntry[] entries, BindGroupLifetime lifetime, string? name) = Assert.Single(rig.Backend.BindGroups);
        Assert.Equal((gpu.BindGroupLayout, BindGroupLifetime.Persistent, "DebugOverlay texture bind group"), (layout, lifetime, name));
        Assert.Equal(2, entries.Length);
        Assert.Equal((BindGroupEntryKind.Texture, 0, view), (entries[0].Kind, entries[0].Binding, rig.Backend.LastFake.Objects.GetId(entries[0].View)));
        Assert.Equal((BindGroupEntryKind.Sampler, 1, gpu.Sampler), (entries[1].Kind, entries[1].Binding, entries[1].Sampler));

        // ImGui gets id 1 (index 0 plus one), which looks the bind group up, and OK.
        Texture created = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.OK, 1), (created.Status, (int)created.TexId));
        Assert.Equal(group, rig.BindGroupId(1));
        Assert.Equal(8, rig.LiveObjects);
        Assert.NotEqual(0ul, texture);

        // The frame that lands the writes copies exactly the atlas's texels; an OK texture asks for nothing more.
        rig.SubmitFrame();
        Assert.Equal((long)atlas.Width * atlas.Height * 4, rig.Device.Statistics.UploadBytesLastFrame);
        int calls = rig.Backend.LastFake.Calls.Count;
        Assert.True(rig.Overlay.UpdateTextures().IsSuccess);
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);
    }

    [Fact]
    public void NonRgba32Request_ReturnsUnsupported()
    {
        using var rig = new TextureRig();
        var user = (ImTextureData*)NativeMemory.AllocZeroed((nuint)sizeof(ImTextureData));
        try
        {
            // An Alpha8 texture of the game's own, registered with ImGui: listed after the atlas, in the same request list.
            OverlayFixture.Draw(rig.Overlay, () =>
            {
                new ImTextureDataPtr(user).Create(ImTextureFormat.Alpha8, 8, 4);
                ImGui.Internal.RegisterUserTexture(user);
            });

            Result result = rig.Frame();

            // Unsupported, naming the format; the Alpha8 request keeps its status and gets no id and no device object, while
            // the atlas before it is still created.
            Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
            Assert.Contains("Alpha8", result.Error.Message, StringComparison.Ordinal);
            Assert.Equal([(ImTextureStatus.OK, 1), (ImTextureStatus.WantCreate, 0)], rig.Textures().Select(t => (t.Status, (int)t.TexId)));
            Assert.Single(rig.Backend.Textures);
            Assert.Single(rig.Backend.BindGroups);
            Assert.Contains("Unsupported", Assert.Single(rig.Host.Warnings()), StringComparison.Ordinal);
        }
        finally
        {
            OverlayFixture.Draw(rig.Overlay, () =>
            {
                ImGui.Internal.UnregisterUserTexture(user);
                new ImTextureDataPtr(user).DestroyPixels();
            });
            NativeMemory.Free(user);
        }
    }

    [Fact]
    public void Dispose_DestroysTexturesLeakFree()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        Assert.True(rig.Frame(TextureRig.Text(60f)).IsSuccess);
        Assert.Equal(11, rig.LiveObjects);

        rig.Overlay.Dispose();

        // Both textures, their views and their bind groups are destroyed with the overlay's other objects; once the frames
        // that land the writes are done, the backend holds nothing but the device's own staging blocks.
        Assert.Equal(0, rig.LiveObjects);
        rig.Device.ThrowIfLeaks();
        rig.SubmitFrames(3);
        Assert.Equal(rig.Backend.HostBuffers.Count, rig.Backend.LastFake.LiveObjectCount);
        (ulong Id, BackendObjectKind Kind)[] destroyed = rig.Destroyed();
        Assert.Equal(
            rig.Backend.Textures.Select(t => t.Id).Concat(rig.Backend.Textures.Select(t => t.View)).Concat(rig.Backend.BindGroups.Select(g => g.Id)).Order(),
            destroyed.Where(d => d.Kind is BackendObjectKind.Texture or BackendObjectKind.TextureView or BackendObjectKind.BindGroup).Select(d => d.Id).Order());
        Assert.Equal(4, rig.Backend.Textures.Count + rig.Backend.BindGroups.Count);
    }
}
