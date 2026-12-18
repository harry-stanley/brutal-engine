using System.Numerics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class Rect2DTests
{
    [Fact]
    public void MaxXMaxY_AreSums()
    {
        Rect2D rect = new(1.5f, -2.25f, 3f, 4.5f);

        Assert.Equal(4.5f, rect.MaxX);
        Assert.Equal(2.25f, rect.MaxY);
    }

    [Theory]
    [InlineData(0f, 5f, true)]
    [InlineData(5f, 0f, true)]
    [InlineData(-1f, 5f, true)]
    [InlineData(5f, -1f, true)]
    [InlineData(-float.Epsilon, 5f, true)]
    [InlineData(5f, -float.Epsilon, true)]
    [InlineData(float.NegativeInfinity, 5f, true)]
    [InlineData(float.Epsilon, 5f, false)]
    [InlineData(5f, float.Epsilon, false)]
    [InlineData(float.Epsilon, float.Epsilon, false)]
    [InlineData(5f, 5f, false)]
    public void IsEmpty_ZeroOrNegativeSize_True(float width, float height, bool expected)
    {
        Rect2D rect = new(1f, 2f, width, height);

        Assert.Equal(expected, rect.IsEmpty);
    }

    [Fact]
    public void IsEmpty_NegativeZeroSize_True()
    {
        // InlineData can't hold -0 next to 0 (xUnit treats them as duplicates), so these rows are written out.
        Assert.True(new Rect2D(1f, 2f, -0f, 5f).IsEmpty);
        Assert.True(new Rect2D(1f, 2f, 5f, -0f).IsEmpty);
    }

    [Theory]
    [InlineData(float.NaN, 5f)]
    [InlineData(5f, float.NaN)]
    public void IsEmpty_NaNSize_False(float width, float height)
    {
        // The documented rule is Width <= 0 or Height <= 0, and NaN <= 0 is false.
        Assert.False(new Rect2D(1f, 2f, width, height).IsEmpty);
    }

    [Fact]
    public void FromMinMax_BuildsRect()
    {
        var rect = Rect2D.FromMinMax(new Vector2(1f, -2f), new Vector2(4.5f, 6f));

        Assert.Equal(new Rect2D(1f, -2f, 3.5f, 8f), rect);
    }

    [Fact]
    public void FromMinMax_MaxBeforeMin_KeepsCornerOrderAndIsEmpty()
    {
        var rect = Rect2D.FromMinMax(new Vector2(4f, 6f), new Vector2(1f, 2f));

        Assert.Equal(new Rect2D(4f, 6f, -3f, -4f), rect);
        Assert.True(rect.IsEmpty);
    }
}
