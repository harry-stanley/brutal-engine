using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class TexelRectTests
{
    [Theory]
    [InlineData(0, 5, true)]
    [InlineData(5, 0, true)]
    [InlineData(-1, 5, true)]
    [InlineData(5, -1, true)]
    [InlineData(int.MinValue, 5, true)]
    [InlineData(5, int.MinValue, true)]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, false)]
    [InlineData(1, 5, false)]
    [InlineData(5, 1, false)]
    [InlineData(int.MaxValue, int.MaxValue, false)]
    public void IsEmpty_ZeroOrNegativeSize_True(int width, int height, bool expected)
    {
        TexelRect rect = new(3, -4, width, height);

        Assert.Equal(expected, rect.IsEmpty);
    }

    [Fact]
    public void Default_IsEmpty()
    {
        Assert.True(default(TexelRect).IsEmpty);
    }
}
