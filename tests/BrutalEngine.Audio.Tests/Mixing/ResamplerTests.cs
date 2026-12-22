using System.Linq;
using BrutalEngine.Audio.Mixing;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The resampler without a mixer, compared with an implementation in <see cref="double"/>.</summary>
public sealed class ResamplerTests
{
    private const ulong One = 1UL << 32;

    [Fact]
    public void Interpolate_MatchesDouble() =>
        Gen.Select(Gen.Float[-1f, 1f].Array[4], Gen.Float[0f, 1f]).Sample(
            (y, x) =>
            {
                Assert.Equal(Hermite(y[0], y[1], y[2], y[3], x), Resampler.Interpolate(y[0], y[1], y[2], y[3], x), 1e-6);
                Assert.Equal(y[1], Resampler.Interpolate(y[0], y[1], y[2], y[3], 0f));
            },
            iter: 100_000);

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(3f, -2f)]
    [InlineData(-1f, 0.25f)]
    [InlineData(0.5f, 0f)]
    public void Interpolate_FollowsALine(float start, float slope)
    {
        // These numbers and all that is made of them fit a float, so the line is met exactly.
        foreach (float x in (float[])[0f, 0.25f, 0.5f, 0.875f, 1f])
        {
            float[] y = [.. Enumerable.Range(0, 4).Select(i => start + (slope * i))];

            Assert.Equal(start + (slope * (1f + x)), Resampler.Interpolate(y[0], y[1], y[2], y[3], x));
        }
    }

    // Each step is the quotient, written out with whole numbers and rounded.
    [Theory]
    [InlineData(192_000, 22_050, 4f, 149_593_418_745UL)]
    [InlineData(8_000, 192_000, 0.25f, 44_739_243UL)]
    [InlineData(8_000, 22_050, 4f, 6_233_059_114UL)]
    [InlineData(192_000, 192_000, 0.25f, 1_073_741_824UL)]
    [InlineData(44_100, 48_000, 1f, 3_946_001_203UL)]
    [InlineData(44_100, 192_000, 0.25f, 246_625_075UL)]
    [InlineData(48_000, 48_000, 1f, One)]
    public void Steps_AtTheExtremes(int sourceRate, int mixRate, float pitch, ulong step) =>
        Assert.Equal(step, Resampler.Step(sourceRate, mixRate, pitch));

    /// <summary>
    /// The polynomial as its definition has it, between <paramref name="b"/> and <paramref name="c"/>: the cubic that meets
    /// both, with the slope that the neighbours of each one have between them.
    /// </summary>
    private static double Hermite(double a, double b, double c, double d, double x)
    {
        double slopeB = (c - a) / 2.0;
        double slopeC = (d - b) / 2.0;
        double square = x * x;
        double cube = square * x;
        return (((2.0 * cube) - (3.0 * square) + 1.0) * b) + ((cube - (2.0 * square) + x) * slopeB)
            + (((3.0 * square) - (2.0 * cube)) * c) + ((cube - square) * slopeC);
    }
}
