using System;
using System.Numerics;
using System.Threading;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class Rect2DTests
{
    private const float Tolerance = 1e-5f;

    // Finite values on a whole-number grid, so random rectangles often share an edge exactly, plus random fractions
    // and the special values the comparisons must survive.
    private static readonly float[] _specialValues =
        [0f, -0f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, float.Epsilon];

    private static readonly Gen<float> _anyCoordinate = Gen.OneOf(
        Gen.Int[-4, 4].Select(i => (float)i),
        Gen.Float[-8f, 8f],
        Gen.Int[0, _specialValues.Length - 1].Select(i => _specialValues[i]));

    // Mostly positive, so a good share of the pairs overlap, with negative and special sizes mixed in.
    private static readonly Gen<float> _anySize = Gen.OneOf(
        Gen.Int[-1, 6].Select(i => (float)i),
        Gen.Float[-1f, 8f],
        Gen.Int[0, _specialValues.Length - 1].Select(i => _specialValues[i]));

    private static readonly Gen<Rect2D> _anyRect = Gen.Select(
        _anyCoordinate, _anyCoordinate, _anySize, _anySize, (x, y, w, h) => new Rect2D(x, y, w, h));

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

    [Theory]
    [InlineData(1f, 2f, true)] // top-left corner
    [InlineData(1f, 5.5f, true)] // left edge
    [InlineData(3f, 2f, true)] // top edge
    [InlineData(3.999f, 5.999f, true)] // just inside the bottom-right corner
    [InlineData(4f, 3f, false)] // right edge
    [InlineData(2f, 6f, false)] // bottom edge
    [InlineData(4f, 6f, false)] // bottom-right corner
    [InlineData(0.999f, 3f, false)] // just left
    [InlineData(2f, 1.999f, false)] // just above
    public void Contains_MinEdgeIncluded_MaxEdgeExcluded(float x, float y, bool expected)
    {
        Rect2D rect = new(1f, 2f, 3f, 4f);

        Assert.Equal(expected, rect.Contains(new Vector2(x, y)));
    }

    [Theory]
    [InlineData(0f, 4f)]
    [InlineData(3f, 0f)]
    [InlineData(-2f, 4f)]
    [InlineData(3f, -2f)]
    public void Contains_EmptyRect_False(float width, float height)
    {
        Rect2D rect = new(1f, 2f, width, height);

        // The rectangle's own top-left corner, which a max-inclusive test would accept for a zero size.
        Assert.False(rect.Contains(new Vector2(1f, 2f)));
        Assert.False(rect.Contains(new Vector2(1f + (width / 2), 2f + (height / 2))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Contains_NaN_False(int field)
    {
        Rect2D rect = new(1f, 2f, 3f, 4f);
        Vector2 point = new(2f, 3f);
        Assert.True(rect.Contains(point));
        switch (field)
        {
            case 0:
                rect = rect with { X = float.NaN };
                break;
            case 1:
                rect = rect with { Y = float.NaN };
                break;
            case 2:
                rect = rect with { Width = float.NaN };
                break;
            case 3:
                rect = rect with { Height = float.NaN };
                break;
            case 4:
                point.X = float.NaN;
                break;
            default:
                point.Y = float.NaN;
                break;
        }

        Assert.False(rect.Contains(point));
    }

    [Theory]
    [InlineData(5f, 5f, 10f, 10f)] // overlaps the bottom-right
    [InlineData(-5f, -5f, 10f, 10f)] // overlaps the top-left
    [InlineData(2f, 2f, 1f, 1f)] // inside
    [InlineData(-5f, -5f, 20f, 20f)] // encloses
    [InlineData(0f, 0f, 10f, 10f)] // the same rectangle
    [InlineData(9.5f, -5f, 1f, 20f)] // a strip across the right edge
    [InlineData(-5f, 9.5f, 20f, 1f)] // a strip across the bottom edge
    public void Intersects_Overlap_True_BothOrders(float x, float y, float width, float height)
    {
        Rect2D a = new(0f, 0f, 10f, 10f);
        Rect2D b = new(x, y, width, height);

        Assert.True(a.Intersects(b));
        Assert.True(b.Intersects(a));
    }

    [Theory]
    [InlineData(10f, 0f)] // right edge
    [InlineData(-5f, 0f)] // left edge
    [InlineData(0f, 10f)] // bottom edge
    [InlineData(0f, -5f)] // top edge
    [InlineData(10f, 10f)] // bottom-right corner
    [InlineData(-5f, -5f)] // top-left corner
    public void Intersects_TouchingEdges_False(float x, float y)
    {
        Rect2D a = new(0f, 0f, 10f, 10f);
        Rect2D b = new(x, y, 5f, 5f);

        Assert.False(a.Intersects(b));
        Assert.False(b.Intersects(a));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Intersects_NaN_False(int field)
    {
        Rect2D a = new(0f, 0f, 10f, 10f);
        Rect2D b = new(5f, 5f, 10f, 10f);
        Assert.True(a.Intersects(b));
        switch (field)
        {
            case 0:
                a = a with { X = float.NaN };
                break;
            case 1:
                a = a with { Y = float.NaN };
                break;
            case 2:
                a = a with { Width = float.NaN };
                break;
            case 3:
                a = a with { Height = float.NaN };
                break;
            case 4:
                b = b with { X = float.NaN };
                break;
            case 5:
                b = b with { Y = float.NaN };
                break;
            case 6:
                b = b with { Width = float.NaN };
                break;
            default:
                b = b with { Height = float.NaN };
                break;
        }

        Assert.False(a.Intersects(b));
    }

    [Theory]
    [InlineData(0f, 3f)]
    [InlineData(3f, 0f)]
    [InlineData(0f, 0f)]
    [InlineData(-2f, 3f)]
    [InlineData(3f, -2f)]
    public void Intersects_EmptyOperand_False(float width, float height)
    {
        // The empty rectangle sits well inside the other one, so only the emptiness check can make the result false.
        Rect2D large = new(0f, 0f, 10f, 10f);
        Rect2D empty = new(5f, 5f, width, height);

        Assert.False(large.Intersects(empty));
        Assert.False(empty.Intersects(large));
        Assert.False(empty.Intersects(empty));
    }

    [Fact]
    public void Intersects_IsSymmetric()
    {
        int samples = 0;
        int intersecting = 0;
        Gen.Select(_anyRect, _anyRect).Sample((a, b) =>
        {
            Interlocked.Increment(ref samples);
            bool forward = a.Intersects(b);
            Assert.Equal(forward, b.Intersects(a));
            if (forward)
            {
                Interlocked.Increment(ref intersecting);
            }
        }, iter: 20_000);

        // Guards against a generator that rarely produces an overlap, which would make the property vacuous. About
        // 1.3 % of the pairs intersect (264 of 20,000 in one run); the bound is well below that.
        TestContext.Current.TestOutputHelper?.WriteLine($"{intersecting} of {samples} pairs intersect.");
        Assert.True(intersecting > samples / 200, $"Only {intersecting} of {samples} pairs intersect.");
    }

    [Fact]
    public void Transform_Identity_ReturnsAabb()
    {
        Rect2D rect = new(1.25f, -2.5f, 3.75f, 4f);

        Assert.Equal(rect, Rect2D.Transform(rect, Matrix3x2.Identity));
    }

    [Fact]
    public void Transform_Translation_ReturnsAabb()
    {
        Rect2D rect = new(1f, 2f, 3f, 4f);

        Assert.Equal(new Rect2D(11f, -3f, 3f, 4f), Rect2D.Transform(rect, Matrix3x2.CreateTranslation(10f, -5f)));
    }

    [Fact]
    public void Transform_NegativeScale_ReturnsAabb()
    {
        // x' = -2x: the corners at x = 1 and x = 5 land at -2 and -10. y' = 3y: y = 2 and y = 7 land at 6 and 21.
        Rect2D rect = new(1f, 2f, 4f, 5f);

        Assert.Equal(new Rect2D(-10f, 6f, 8f, 15f), Rect2D.Transform(rect, Matrix3x2.CreateScale(-2f, 3f)));
    }

    [Fact]
    public void Transform_Rotation45_ReturnsAabb()
    {
        // Row vectors: (x, y) -> (x c - y s, x s + y c) with c = s = sqrt(2)/2 ~ 0.70711, then + (10, 20).
        // Corners of (0, 0, 2, 1): (0, 0) -> (0, 0); (2, 0) -> (2c, 2s) = (1.41421, 1.41421);
        // (0, 1) -> (-s, c) = (-0.70711, 0.70711); (2, 1) -> (2c - s, 2s + c) = (0.70711, 2.12132).
        // Bounds before the translation: x -0.70711..1.41421, y 0..2.12132, so the size is 2.12132 x 2.12132.
        Matrix3x2 matrix = Matrix3x2.CreateRotation(MathF.PI / 4f) * Matrix3x2.CreateTranslation(10f, 20f);

        var result = Rect2D.Transform(new Rect2D(0f, 0f, 2f, 1f), matrix);

        Assert.Equal(10f - 0.70711f, result.X, Tolerance);
        Assert.Equal(20f, result.Y, Tolerance);
        Assert.Equal(2.12132f, result.Width, Tolerance);
        Assert.Equal(2.12132f, result.Height, Tolerance);
    }

    [Fact]
    public void Transform_RotatedZeroWidthRect_HasNonEmptyBounds()
    {
        // The corners of (0, 0, 0, 2) are (0, 0) and (0, 2); rotated 45 degrees, (0, 2) -> (-2s, 2c) = (-1.41421, 1.41421).
        var result = Rect2D.Transform(new Rect2D(0f, 0f, 0f, 2f), Matrix3x2.CreateRotation(MathF.PI / 4f));

        Assert.Equal(-1.41421f, result.X, Tolerance);
        Assert.Equal(0f, result.Y, Tolerance);
        Assert.Equal(1.41421f, result.Width, Tolerance);
        Assert.Equal(1.41421f, result.Height, Tolerance);
        Assert.False(result.IsEmpty);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void Transform_NaN_ReturnsBoundsThatIntersectNothing(int field)
    {
        Rect2D rect = new(1f, 2f, 3f, 4f);
        Matrix3x2 matrix = Matrix3x2.CreateRotation(0.5f) * Matrix3x2.CreateTranslation(1f, 1f);
        switch (field)
        {
            case 0:
                rect = rect with { X = float.NaN };
                break;
            case 1:
                rect = rect with { Y = float.NaN };
                break;
            case 2:
                rect = rect with { Width = float.NaN };
                break;
            case 3:
                rect = rect with { Height = float.NaN };
                break;
            case 4:
                matrix.M11 = float.NaN;
                break;
            case 5:
                matrix.M12 = float.NaN;
                break;
            case 6:
                matrix.M21 = float.NaN;
                break;
            case 7:
                matrix.M22 = float.NaN;
                break;
            case 8:
                matrix.M31 = float.NaN;
                break;
            default:
                matrix.M32 = float.NaN;
                break;
        }

        var result = Rect2D.Transform(rect, matrix);

        Assert.False(result.Intersects(new Rect2D(-1e30f, -1e30f, 2e30f, 2e30f)));

        // Every matrix element is non-zero (a rotation plus a translation), so a NaN rectangle field reaches every
        // corner's x and y, or the two right or bottom corners' x and y, and so all four result fields. A NaN in M11,
        // M21 or M31 reaches only each corner's x (X and Width); one in M12, M22 or M32 only its y (Y and Height).
        // The Width and Height rows NaN only two corners, so they fail if a reduction skips NaN.
        bool xReached = field is <= 3 or 4 or 6 or 8;
        bool yReached = field is <= 3 or 5 or 7 or 9;
        AssertNaNExactlyWhen(xReached, result.X, nameof(Rect2D.X));
        AssertNaNExactlyWhen(xReached, result.Width, nameof(Rect2D.Width));
        AssertNaNExactlyWhen(yReached, result.Y, nameof(Rect2D.Y));
        AssertNaNExactlyWhen(yReached, result.Height, nameof(Rect2D.Height));
    }

    private static void AssertNaNExactlyWhen(bool reached, float value, string name)
    {
        if (reached)
        {
            Assert.True(float.IsNaN(value), $"{name} is {value}, expected NaN.");
        }
        else
        {
            Assert.True(float.IsFinite(value), $"{name} is {value}, expected a finite value.");
        }
    }

    [Fact]
    public void Transform_ContainsEveryTransformedCorner()
    {
        Gen<float> coordinate = Gen.Float[-1000f, 1000f];
        Gen<float> element = Gen.Float[-10f, 10f];
        var rects = Gen.Select(coordinate, coordinate, coordinate, coordinate, (x, y, w, h) => new Rect2D(x, y, w, h));
        var matrices = Gen.Select(
            element, element, element, element, coordinate, coordinate, (a, b, c, d, e, f) => new Matrix3x2(a, b, c, d, e, f));

        Gen.Select(rects, matrices).Sample((rect, matrix) =>
        {
            var bounds = Rect2D.Transform(rect, matrix);
            ReadOnlySpan<Vector2> corners =
            [
                Vector2.Transform(new Vector2(rect.X, rect.Y), matrix),
                Vector2.Transform(new Vector2(rect.MaxX, rect.Y), matrix),
                Vector2.Transform(new Vector2(rect.X, rect.MaxY), matrix),
                Vector2.Transform(new Vector2(rect.MaxX, rect.MaxY), matrix),
            ];

            bool minXReached = false, minYReached = false, maxXReached = false, maxYReached = false;
            foreach (Vector2 corner in corners)
            {
                // Compared as offsets from the origin corner, as the size is computed, so rounding can't push a
                // corner that defines the maximum outside the bounds.
                Assert.InRange(corner.X - bounds.X, 0f, bounds.Width);
                Assert.InRange(corner.Y - bounds.Y, 0f, bounds.Height);
                minXReached |= corner.X == bounds.X;
                minYReached |= corner.Y == bounds.Y;
                maxXReached |= corner.X - bounds.X == bounds.Width;
                maxYReached |= corner.Y - bounds.Y == bounds.Height;
            }

            // The bounds are the smallest that hold every corner: each edge is reached by one.
            Assert.True(minXReached && minYReached && maxXReached && maxYReached, $"{rect} by {matrix} gave {bounds}.");
        }, iter: 20_000);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        Rect2D a = new(0f, 0f, 10f, 10f);
        Rect2D b = new(5f, 5f, 10f, 10f);
        TexelRect texels = new(1, 2, 3, 4);
        Matrix3x2 matrix = Matrix3x2.CreateRotation(0.5f) * Matrix3x2.CreateTranslation(1f, 2f);

        // Warm-up: every measured call once, so first-use runtime work (the equality comparers) stays outside the window.
        float checksum = Exercise(a, b, texels, matrix);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            checksum += Exercise(a, b, texels, matrix);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(checksum > 0f);
    }

    private static float Exercise(Rect2D a, Rect2D b, TexelRect texels, in Matrix3x2 matrix)
    {
        float sum = a.MaxX + a.MaxY;
        sum += a.IsEmpty ? 1f : 2f;
        sum += texels.IsEmpty ? 1f : 2f;
        sum += a.Contains(new Vector2(1f, 1f)) ? 1f : 2f;
        sum += a.Intersects(b) ? 1f : 2f;
        sum += Rect2D.FromMinMax(new Vector2(1f, 2f), new Vector2(3f, 4f)).Width;
        sum += Rect2D.Transform(a, matrix).Height;
        sum += a.Equals(b) || a == b ? 1f : 2f;
        sum += texels.Equals(new TexelRect(1, 2, 3, 4)) ? 1f : 2f;
        sum += a.GetHashCode() & 1;
        sum += texels.GetHashCode() & 1;
        return sum;
    }
}
