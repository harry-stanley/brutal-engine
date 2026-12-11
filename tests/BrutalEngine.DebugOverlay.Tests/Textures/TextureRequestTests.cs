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
        Assert.Equal([(texture, new TextureRegion(0, 0, 512, 128))], rig.Backend.Copies);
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
            Result again = rig.Frame();

            // Unsupported, with the same constant message on each retry; the Alpha8 request keeps its status and gets no id
            // and no device object, while the atlas before it is still created. The one warning names the format.
            Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
            Assert.Same(result.Error.Message, again.Error.Message);
            Assert.Equal([(ImTextureStatus.OK, 1), (ImTextureStatus.WantCreate, 0)], rig.Textures().Select(t => (t.Status, (int)t.TexId)));
            Assert.Single(rig.Backend.Textures);
            Assert.Single(rig.Backend.BindGroups);
            string warning = Assert.Single(rig.Host.Warnings());
            Assert.Contains("Unsupported", warning, StringComparison.Ordinal);
            Assert.Contains("Alpha8", warning, StringComparison.Ordinal);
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
    public void NewFontSize_WritesOnlyUpdateRect()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        rig.SubmitFrame();
        rig.Layout(TextureRig.Text(40f));
        Texture baked = Assert.Single(rig.Textures());
        Assert.Equal(ImTextureStatus.WantUpdates, baked.Status);
        Assert.True(baked.UpdateRect.w > 0 && baked.UpdateRect.h > 0);

        // The rectangle is moved off both edges, with rows that aren't a multiple of 256 bytes, so the region, the corner
        // the pixels are read from and their pitch all show in what is staged; the pixels get a fresh pattern.
        var rect = new ImTextureRect { x = 37, y = 21, w = 61, h = 28 };
        rig.Change(0, t => t.UpdateRect = rect);
        rig.Fill(0, 2);
        Texture request = rig.Textures()[0];

        Result result = rig.Overlay.UpdateTextures();

        // One write of the rectangle: nothing created, the rows staged, and the frame that lands it copies only its texels.
        Assert.True(result.IsSuccess, result.ToString());
        Assert.Single(rig.Backend.Textures);
        Assert.True(rig.Backend.Holds(request.Pixels, request.Pitch, 37, 21, 61, 28));
        rig.SubmitFrame();
        Assert.Equal(61L * 28 * 4, rig.Device.Statistics.UploadBytesLastFrame);
        Assert.Equal((2, (rig.Backend.Textures[0].Id, new TextureRegion(37, 21, 61, 28))), (rig.Backend.Copies.Count, rig.Backend.Copies[^1]));
        Texture updated = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.OK, 1), (updated.Status, (int)updated.TexId));
    }

    [Fact]
    public void WantDestroy_DestroysAtOnce()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        (ulong texture, _, ulong view) = Assert.Single(rig.Backend.Textures);
        ulong group = Assert.Single(rig.Backend.BindGroups).Id;

        // A request in the frame ImGui stops using the texture: UnusedFrames is still 0.
        rig.Change(0, t => t.Status = ImTextureStatus.WantDestroy);
        Result result = rig.Overlay.UpdateTextures();

        // The bind group, the texture and its default view are destroyed in this call, and ImGui reads the invalid id and
        // Destroyed. The device releases the backend objects once the frames that land the atlas's write are done.
        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(5, rig.LiveObjects);
        Texture destroyed = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.Destroyed, 0), (destroyed.Status, (int)destroyed.TexId));
        Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup(1));
        int calls = rig.Backend.LastFake.Calls.Count;
        Assert.True(rig.Overlay.UpdateTextures().IsSuccess);
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);
        rig.SubmitFrames(3);
        Assert.Equal(
            new[] { (group, BackendObjectKind.BindGroup), (view, BackendObjectKind.TextureView), (texture, BackendObjectKind.Texture) }.Order(),
            rig.Destroyed().Order());

        // ImGui didn't ask for the destruction itself, so it asks for the texture again, which gets the freed index back.
        Assert.True(rig.Frame().IsSuccess);
        Texture again = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.OK, 1, 2), (again.Status, (int)again.TexId, rig.Backend.Textures.Count));
    }

    [Fact]
    public void AtlasGrowth_DestroysOldTexture()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);

        // Glyphs at 60 points don't fit the first atlas: ImGui adds a larger one and updates the old one a last time.
        Result grown = rig.Frame(TextureRig.Text(60f));
        Texture[] both = rig.Textures();
        Assert.True(grown.IsSuccess, grown.ToString());
        Assert.Equal([(ImTextureStatus.OK, 1), (ImTextureStatus.OK, 2)], both.Select(t => (t.Status, (int)t.TexId)));
        Assert.True(both[1].Height > both[0].Height);
        Assert.Equal((both[1].Width, both[1].Height), (rig.Backend.Textures[1].Description.Width, rig.Backend.Textures[1].Description.Height));

        // The next frame ImGui asks for the old atlas's destruction: its texture, view and bind group go, the new one stays.
        Result result = rig.Frame();

        Assert.True(result.IsSuccess, result.ToString());
        Texture[] after = rig.Textures();
        Assert.Equal((both[0].Data, ImTextureStatus.Destroyed, 0), (after[0].Data, after[0].Status, (int)after[0].TexId));
        Assert.Equal((both[1].Data, ImTextureStatus.OK, 2), (after[1].Data, after[1].Status, (int)after[1].TexId));
        Assert.Equal(8, rig.LiveObjects);
        (ulong oldTexture, _, ulong oldView) = rig.Backend.Textures[0];
        rig.SubmitFrames(3);
        Assert.Equal(
            new[] { (rig.Backend.BindGroups[0].Id, BackendObjectKind.BindGroup), (oldView, BackendObjectKind.TextureView), (oldTexture, BackendObjectKind.Texture) }.Order(),
            rig.Destroyed().Order());
        Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup(1));
        Assert.Equal(rig.Backend.BindGroups[1].Id, rig.BindGroupId(2));
    }

    [Fact]
    public void WantDestroy_TwoFreed_ReissuesNewestFreedFirst()
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        Assert.True(rig.Frame(TextureRig.Text(60f)).IsSuccess);

        // Both textures are destroyed in one step, so ids 1 then 2 go onto the free list; then ImGui asks for both again.
        rig.Change(0, t => t.Status = ImTextureStatus.WantDestroy);
        rig.Change(1, t => t.Status = ImTextureStatus.WantDestroy);
        Assert.True(rig.Overlay.UpdateTextures().IsSuccess);
        rig.Change(0, t => t.Status = ImTextureStatus.WantCreate);
        rig.Change(1, t => t.Status = ImTextureStatus.WantCreate);
        Result result = rig.Overlay.UpdateTextures();

        // The list is followed: the last freed id comes back first, then the one it links to, and the table doesn't grow.
        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal([(ImTextureStatus.OK, 2), (ImTextureStatus.OK, 1)], rig.Textures().Select(t => (t.Status, (int)t.TexId)));
        Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup(3));
    }

    [Fact]
    public void WantDestroy_NeverCreated_LeavesIt()
    {
        using var rig = new TextureRig();
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, new EngineError(ErrorKind.OutOfMemory, "scripted failure", 1));
        Assert.True(rig.Frame().IsFailure);
        rig.Change(0, t => t.Status = ImTextureStatus.WantDestroy);
        int calls = rig.Backend.LastFake.Calls.Count;

        Result result = rig.Overlay.UpdateTextures();

        // No id was issued, so there is nothing to destroy: no device call, and ImGui drops the request itself.
        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);
        Texture left = Assert.Single(rig.Textures());
        Assert.Equal((ImTextureStatus.WantDestroy, 0), (left.Status, (int)left.TexId));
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
