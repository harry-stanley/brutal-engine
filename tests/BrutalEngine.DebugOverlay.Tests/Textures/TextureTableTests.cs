using System;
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
}
