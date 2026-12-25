using System.Numerics;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class RetainedDrawTests
{
    [Fact]
    public void Defaults_AreZero()
    {
        RetainedDraw2D draw = new() { Texture = default };

        // Nothing is filled in: the zero matrix draws nothing, and the renderer is to read the colour 0 as white.
        Assert.Equal(default, draw);
        Assert.Equal((default(TextureViewHandle), default(Matrix3x2), 0, (short)0), (draw.Texture, draw.Transform, draw.Layer.Value, draw.Order));
        Assert.Equal((0u, true, 0ul), (draw.Color, draw.Material.IsDefault, draw.PickId));
        Assert.NotEqual(draw, draw with { Transform = Matrix3x2.Identity });
    }
}
