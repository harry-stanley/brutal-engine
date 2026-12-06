using System;
using System.Numerics;
using BrutalEngine.World.Transforms;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// <see cref="LocalTransform2D.ToMatrix"/> applies scale, then rotation, then translation in the row-vector convention
/// (docs/design/world.md, section 8, "2D transforms"). Expected points are worked by hand.
/// </summary>
public sealed class LocalTransform2DTests
{
    private const float Tolerance = 1e-6f;
    private const float HalfPi = MathF.PI / 2f;

    [Theory]
    // The note's example: scale by 2 then translate by (10, 0) maps (1, 0) to (12, 0); the reverse order gives (22, 0).
    [InlineData(10f, 0f, 0f, 2f, 2f, 1f, 0f, 12f, 0f)]
    // Scale before rotation: (1, 0) scaled by (2, 1) is (2, 0), turned a quarter is (0, 2); the reverse gives (0, 1).
    [InlineData(0f, 0f, HalfPi, 2f, 1f, 1f, 0f, 0f, 2f)]
    // Rotation before translation: (1, 0) turned a quarter is (0, 1), moved by (10, 0) is (10, 1); the reverse gives (0, 11).
    [InlineData(10f, 0f, HalfPi, 1f, 1f, 1f, 0f, 10f, 1f)]
    // All three: (1, 1) scaled by (2, 3) is (2, 3), turned a quarter is (-3, 2), moved by (5, 7) is (2, 9).
    [InlineData(5f, 7f, HalfPi, 2f, 3f, 1f, 1f, 2f, 9f)]
    // A negative angle turns +X towards -Y.
    [InlineData(0f, 0f, -HalfPi, 1f, 1f, 1f, 0f, 0f, -1f)]
    // A half turn negates the point.
    [InlineData(0f, 0f, MathF.PI, 1f, 1f, 1f, 2f, -1f, -2f)]
    // An eighth turn: (1, 1) scaled by (2, 1) is (2, 1); turned, (2c - s, 2s + c) with c = s = sqrt(2)/2 is
    // (0.70710678, 2.12132034); moved by (1, -1) is (1.70710678, 1.12132034).
    [InlineData(1f, -1f, MathF.PI / 4f, 2f, 1f, 1f, 1f, 1.70710678f, 1.12132034f)]
    // A negative scale mirrors before the translation: (2, 5) mirrored in x is (-2, 5), moved by (3, 0) is (1, 5).
    [InlineData(3f, 0f, 0f, -1f, 1f, 2f, 5f, 1f, 5f)]
    public void ToMatrix_Order(
        float positionX,
        float positionY,
        float rotation,
        float scaleX,
        float scaleY,
        float pointX,
        float pointY,
        float expectedX,
        float expectedY)
    {
        LocalTransform2D transform = new()
        {
            Position = new Vector2(positionX, positionY),
            Rotation = rotation,
            Scale = new Vector2(scaleX, scaleY),
        };

        Matrix3x2 matrix = transform.ToMatrix();
        var mapped = Vector2.Transform(new Vector2(pointX, pointY), matrix);
        var origin = Vector2.Transform(Vector2.Zero, matrix);

        Assert.Equal(expectedX, mapped.X, Tolerance);
        Assert.Equal(expectedY, mapped.Y, Tolerance);

        // Translation comes last, so the origin always lands on the position.
        Assert.Equal(positionX, origin.X, Tolerance);
        Assert.Equal(positionY, origin.Y, Tolerance);
    }

    [Fact]
    public void ToMatrix_DefaultValue_CollapsesOntoPosition()
    {
        LocalTransform2D transform = default;
        transform.Position = new Vector2(4f, -3f);
        transform.Rotation = 0.5f;

        var mapped = Vector2.Transform(new Vector2(7f, 9f), transform.ToMatrix());

        Assert.Equal(4f, mapped.X, Tolerance);
        Assert.Equal(-3f, mapped.Y, Tolerance);
    }

    [Fact]
    public void ToMatrix_LeavesTheValueUnchanged()
    {
        LocalTransform2D transform = new() { Position = new Vector2(1f, 2f), Rotation = 0.25f, Scale = new Vector2(3f, 4f) };

        _ = transform.ToMatrix();

        Assert.Equal(new Vector2(1f, 2f), transform.Position);
        Assert.Equal(0.25f, transform.Rotation);
        Assert.Equal(new Vector2(3f, 4f), transform.Scale);
    }
}
