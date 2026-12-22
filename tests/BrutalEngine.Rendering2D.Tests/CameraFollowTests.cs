using System;
using System.Numerics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

/// <summary>
/// Hand-worked cases for <see cref="CameraFollowSettings.Follow"/> (docs/design/rendering2d.md, section 2, "Follow").
/// Frame-rate independence is a property in <see cref="CameraViewPropertyTests"/>.
/// </summary>
public sealed class CameraFollowTests
{
    private const float Tolerance = 1e-5f;

    // Half the distance goes every quarter of a second, outside a box of 2 x 4 half-extents.
    private static readonly CameraFollowSettings _settings = new(0.25f, new Vector2(2f, 4f));

    public static TheoryData<string, float> InvalidValues
    {
        get
        {
            TheoryData<string, float> rows = new() { { "HalfLife", 0f }, { "HalfLife", -0f } };
            foreach (string name in (string[])["HalfLife", "DeadZone.X", "DeadZone.Y", "deltaSeconds"])
            {
                foreach (float value in (float[])[-float.Epsilon, -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity])
                {
                    rows.Add(name, value);
                }
            }

            return rows;
        }
    }

    [Theory]
    [InlineData(10f, 20f)]
    [InlineData(11f, 17f)]
    // On the edge of the box: (10 +- 2, 20 +- 4).
    [InlineData(12f, 24f)]
    [InlineData(8f, 16f)]
    public void InsideDeadZone_NoMove(float targetX, float targetY)
    {
        Vector2 position = new(10f, 20f);

        Assert.Equal(position, _settings.Follow(position, new Vector2(targetX, targetY), 10f));
    }

    [Theory]
    // t' = (10 - 2, -20 + 4) = (8, -16) and 2^(-0.5 / 0.25) = 1/4: 8 + (0 - 8) / 4 = 6 and -16 + (0 + 16) / 4 = -12.
    [InlineData(0f, 0f, 10f, -20f, 0.5f, 6f, -12f)]
    // Outside on y only: t'.y = 30 - 4 = 26 and 2^-1 = 1/2, so 26 + (20 - 26) / 2 = 23; x keeps its 10.
    [InlineData(10f, 20f, 11f, 30f, 0.25f, 10f, 23f)]
    // Outside on x only, to the left: t'.x = 2 + 2 = 4, so 4 + (10 - 4) / 2 = 7; y keeps its 20.
    [InlineData(10f, 20f, 2f, 23f, 0.25f, 7f, 20f)]
    // 2^-4000 is 0: the position lands on t', with the target on the box's edge.
    [InlineData(0f, 0f, 10f, -20f, 1000f, 8f, -16f)]
    public void Outside_MatchesFormula(
        float positionX, float positionY, float targetX, float targetY, float deltaSeconds, float expectedX, float expectedY)
    {
        Vector2 actual = _settings.Follow(new Vector2(positionX, positionY), new Vector2(targetX, targetY), deltaSeconds);

        Assert.Equal(expectedX, actual.X, Tolerance);
        Assert.Equal(expectedY, actual.Y, Tolerance);
    }

    [Fact]
    public void ZeroDeadZone_MovesTowardsTheTargetItself()
    {
        // t' is the target: 8 + (0 - 8) / 2 = 4 and -6 + (0 + 6) / 2 = -3.
        Vector2 actual = new CameraFollowSettings(1f, Vector2.Zero).Follow(Vector2.Zero, new Vector2(8f, -6f), 1f);

        Assert.Equal(4f, actual.X, Tolerance);
        Assert.Equal(-3f, actual.Y, Tolerance);
    }

    [Fact]
    public void ZeroDelta_ReturnsThePositionExactly()
    {
        // The target is so far away that t' + (position - t') would lose the position altogether.
        Vector2 position = new(1e-30f, 3f);

        Assert.Equal(position, _settings.Follow(position, new Vector2(1e30f, -1e30f), 0f));
    }

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void Invalid_Throws(string field, float value)
    {
        CameraFollowSettings settings = field switch
        {
            "HalfLife" => _settings with { HalfLife = value },
            "DeadZone.X" => _settings with { DeadZone = new Vector2(value, 4f) },
            "DeadZone.Y" => _settings with { DeadZone = new Vector2(2f, value) },
            _ => _settings,
        };
        float deltaSeconds = field == "deltaSeconds" ? value : 0.1f;
        string parameter = field.Split('.')[0];

        // The target is where the camera is: the values are checked even when nothing would move.
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => settings.Follow(Vector2.Zero, Vector2.Zero, deltaSeconds));

        Assert.Equal(parameter, exception.ParamName);
        Assert.Equal(parameter == "DeadZone" ? settings.DeadZone : (object)value, exception.ActualValue);
        Assert.Contains(field == "HalfLife" ? "greater than 0" : "at least 0", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_SeveralValues_NamesTheFirst()
    {
        // default has a half-life of 0; the order is HalfLife, DeadZone, deltaSeconds.
        CameraFollowSettings badZone = new(1f, new Vector2(-1f, 0f));

        Assert.Equal("HalfLife", Assert.Throws<ArgumentOutOfRangeException>(
            () => default(CameraFollowSettings).Follow(Vector2.Zero, Vector2.One, -1f)).ParamName);
        Assert.Equal("HalfLife", Assert.Throws<ArgumentOutOfRangeException>(
            () => (badZone with { HalfLife = 0f }).Follow(Vector2.Zero, Vector2.One, 1f)).ParamName);
        Assert.Equal("DeadZone", Assert.Throws<ArgumentOutOfRangeException>(
            () => badZone.Follow(Vector2.Zero, Vector2.One, -1f)).ParamName);
    }

    [Theory]
    // The first and last valid values. The smallest half-life lands on the target at once and the largest doesn't
    // move; a box larger than any distance never moves; the longest step lands on the target.
    [InlineData(float.Epsilon, 0f, 1f, 8f)]
    [InlineData(float.MaxValue, 0f, 1f, 0f)]
    [InlineData(1f, float.MaxValue, 1f, 0f)]
    [InlineData(1f, 0f, float.MaxValue, 8f)]
    public void ValidEdges_Accepted(float halfLife, float deadZone, float deltaSeconds, float expected)
    {
        CameraFollowSettings settings = new(halfLife, new Vector2(deadZone));

        Vector2 actual = settings.Follow(Vector2.Zero, new Vector2(8f, 8f), deltaSeconds);

        Assert.Equal(new Vector2(expected), actual);
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(0f, float.NaN)]
    [InlineData(float.PositiveInfinity, 0f)]
    [InlineData(0f, float.NegativeInfinity)]
    [InlineData(float.PositiveInfinity, float.PositiveInfinity)]
    public void NonFinitePoint_GivesNonFiniteResultOnThatAxis(float position, float target)
    {
        // The other axis is Outside_MatchesFormula's first row.
        Vector2 onX = _settings.Follow(new Vector2(position, 0f), new Vector2(target, -20f), 0.5f);
        Vector2 onY = _settings.Follow(new Vector2(0f, position), new Vector2(10f, target), 0.5f);

        Assert.False(float.IsFinite(onX.X), $"x is {onX.X}");
        Assert.Equal(-12f, onX.Y, Tolerance);
        Assert.Equal(6f, onY.X, Tolerance);
        Assert.False(float.IsFinite(onY.Y), $"y is {onY.Y}");
    }
}
