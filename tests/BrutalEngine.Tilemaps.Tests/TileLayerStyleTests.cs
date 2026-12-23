using System;
using System.Collections.Generic;
using System.Numerics;
using BrutalEngine.Rendering2D;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The kinds and the style of a tile layer (docs/design/tilemaps.md sections 1 and 3).</summary>
public sealed class TileLayerStyleTests
{
    [Fact]
    public void Values_MatchTheTable()
    {
        Assert.Equal(
            [("Tiles", 0), ("IntGrid", 1), ("Objects", 2)],
            Array.ConvertAll(Enum.GetValues<TileLayerKind>(), static kind => (kind.ToString(), (int)kind)));

        TileLayerStyle style = TileLayerStyle.Default;
        Assert.True(style.Visible);
        Assert.Equal((Vector2.Zero, Vector2.One), (style.Offset, style.Parallax));
        Assert.Equal((1f, 0xFFFF_FFFFu), (style.Opacity, style.Tint));
        Assert.Equal((null, null, false), (style.Layer, style.Order, style.YSort));

        // A struct's own default draws nothing.
        style = default;
        Assert.False(style.Visible);
        Assert.Equal((0f, 0u, Vector2.Zero), (style.Opacity, style.Tint, style.Parallax));
        Assert.Equal((null, null), (style.Layer, style.Order));
    }

    [Fact]
    public void Equality_ComparesEveryMember()
    {
        TileLayerStyle style = TileLayerStyle.Default;

        // Each differs from the default in one member. A set layer 0 and a set order 0 aren't the unset ones.
        List<TileLayerStyle> others =
        [
            style with { Visible = false },
            style with { Offset = new Vector2(0, 1) },
            style with { Parallax = new Vector2(1, 0) },
            style with { Opacity = 0.5f },
            style with { Tint = 0xFFFF_FF00 },
            style with { Layer = new RenderLayer(0) },
            style with { Order = 0 },
            style with { YSort = true },
        ];

        foreach (TileLayerStyle other in others)
        {
            Assert.NotEqual(style, other);
            Assert.Equal(other, other with { });
        }

        Assert.Equal(TileLayerStyle.Default, style);
        Assert.Equal(style with { Layer = new RenderLayer(7), Order = -3 }, style with { Order = -3, Layer = new RenderLayer(7) });
        Assert.NotEqual(style with { Layer = new RenderLayer(7) }, style with { Layer = new RenderLayer(8) });
    }
}
