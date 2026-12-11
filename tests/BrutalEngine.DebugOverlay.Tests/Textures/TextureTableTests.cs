using System;
using Brutal.ImGuiApi;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>Texture ids as indices into the overlay's table (docs/design/debug-overlay.md section 4, "Texture ids").</summary>
public sealed class TextureTableTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(2L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void UnknownTexId_Throws(long id)
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);

        // Only id 1 is live: every other id is an overlay bug, and names itself.
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Table.Lookup((nint)id));

        Assert.Contains($"texture id {id} ", e.Message, StringComparison.Ordinal);
        Assert.Equal(rig.Backend.BindGroups[0].Id, rig.BindGroupId(1));
    }

    [Theory]
    [InlineData(ImTextureStatus.WantUpdates)]
    [InlineData(ImTextureStatus.WantDestroy)]
    public void RequestForUnknownTexId_Throws(ImTextureStatus status)
    {
        using var rig = new TextureRig();
        Assert.True(rig.Frame().IsSuccess);
        rig.Change(0, t =>
        {
            t.TexID = new ImTextureID(5);
            t.Status = status;
        });
        int calls = rig.Backend.LastFake.Calls.Count;

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Overlay.UpdateTextures());

        // Refused before any device call.
        Assert.Contains("texture id 5 ", e.Message, StringComparison.Ordinal);
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);
    }
}
