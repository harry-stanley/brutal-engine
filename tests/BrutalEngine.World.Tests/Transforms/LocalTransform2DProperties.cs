using System;
using System.Numerics;
using BrutalEngine.World.Transforms;
using CsCheck;
using Xunit;

namespace BrutalEngine.World.Tests.Transforms;

/// <summary>
/// <see cref="LocalTransform2D.ToMatrix"/> over random transforms: it equals the documented composition and maps a
/// point as scaling, then rotating, then translating it one step at a time does.
/// </summary>
public sealed class LocalTransform2DProperties
{
    // Rotations past a full turn both ways, and scales and positions that include zero, one and negative values.
    private static readonly Gen<float> _genRotation = Gen.OneOf(
        Gen.Float[-2f * MathF.PI, 2f * MathF.PI], Gen.Const(0f), Gen.Const(MathF.PI / 2f), Gen.Const(-MathF.PI));

    private static readonly Gen<float> _genScaleAxis = Gen.OneOf(
        Gen.Float[-10f, 10f], Gen.Const(0f), Gen.Const(1f), Gen.Const(-1f));

    private static readonly Gen<Vector2> _genPosition = Gen.Select(Gen.Float[-1000f, 1000f], Gen.Float[-1000f, 1000f], (x, y) => new Vector2(x, y));

    private static readonly Gen<Vector2> _genScale = Gen.Select(_genScaleAxis, _genScaleAxis, (x, y) => new Vector2(x, y));

    private static readonly Gen<Vector2> _genPoint = Gen.Select(Gen.Float[-100f, 100f], Gen.Float[-100f, 100f], (x, y) => new Vector2(x, y));

    [Fact]
    public void ToMatrix_MatchesComposition()
    {
        Gen.Select(_genPosition, _genRotation, _genScale, _genPoint).Sample((position, rotation, scale, point) =>
        {
            LocalTransform2D transform = new() { Position = position, Rotation = rotation, Scale = scale };
            Matrix3x2 actual = transform.ToMatrix();

            Matrix3x2 expected =
                Matrix3x2.CreateScale(scale) * Matrix3x2.CreateRotation(rotation) * Matrix3x2.CreateTranslation(position);
            AssertClose(expected.M11, actual.M11);
            AssertClose(expected.M12, actual.M12);
            AssertClose(expected.M21, actual.M21);
            AssertClose(expected.M22, actual.M22);
            AssertClose(expected.M31, actual.M31);
            AssertClose(expected.M32, actual.M32);

            // One step at a time, in double precision: scale, then rotate from +X towards +Y, then translate. The cosine
            // and sine come from CreateRotation, which snaps angles very close to 0, a quarter or a half turn to exact
            // values: Math.Cos of such an angle can differ from them by more than the tolerance.
            var rotationOnly = Matrix3x2.CreateRotation(rotation);
            double sx = (double)point.X * scale.X;
            double sy = (double)point.Y * scale.Y;
            double cos = rotationOnly.M11;
            double sin = rotationOnly.M12;
            double stepX = (sx * cos) - (sy * sin) + position.X;
            double stepY = (sx * sin) + (sy * cos) + position.Y;
            var mapped = Vector2.Transform(point, actual);

            // Float rounding grows with the magnitudes involved (up to about 2,000 here).
            double tolerance = 1e-6 * (1 + Math.Abs(position.X) + Math.Abs(position.Y) + Math.Abs(sx) + Math.Abs(sy));
            Assert.InRange(Math.Abs(mapped.X - stepX), 0, tolerance);
            Assert.InRange(Math.Abs(mapped.Y - stepY), 0, tolerance);
        });
    }

    private static void AssertClose(float expected, float actual) =>
        Assert.InRange(Math.Abs(expected - actual), 0f, 1e-6f * (1f + Math.Abs(expected)));
}
