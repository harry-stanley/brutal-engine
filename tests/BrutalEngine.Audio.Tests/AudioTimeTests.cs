using System;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioTimeTests
{
    // Over-samples the range edges and the common rates, besides the whole range.
    private static readonly Gen<int> _sampleRates = Gen.OneOf(
        Gen.Int[8_000, 192_000],
        Gen.Const(8_000),
        Gen.Const(192_000),
        Gen.Const(44_100),
        Gen.Const(48_000));

    // Up to 2^40 frames (about 66 days at 192,000 Hz), where a double holds frame / rate * rate to far less than half
    // a frame, plus a dense run of small frames.
    private static readonly Gen<long> _frames = Gen.OneOf(Gen.Long[0, 1L << 40], Gen.Long[0, 1_000], Gen.Const(0L));

    [Fact]
    public void Immediate_IsFrameZero_EqualsDefault()
    {
        Assert.Equal(0, AudioTime.Immediate.Frame);
        Assert.Equal(default, AudioTime.Immediate);
        Assert.Equal(new AudioTime(0), AudioTime.Immediate);
        Assert.Equal(0, AudioTime.Immediate.CompareTo(default));
    }

    [Theory]
    [InlineData(0L, 1L)]
    [InlineData(5L, 6L)]
    [InlineData(0L, long.MaxValue)]
    [InlineData(1L, long.MaxValue)]
    [InlineData(long.MaxValue - 1, long.MaxValue)]
    [InlineData(int.MaxValue, 1L + int.MaxValue)]
    [InlineData(0L, 1L << 32)]
    public void CompareTo_OrdersByFrame(long earlier, long later)
    {
        AudioTime a = new(earlier);
        AudioTime b = new(later);

        Assert.True(a.CompareTo(b) < 0, $"{earlier} vs {later}");
        Assert.True(b.CompareTo(a) > 0, $"{later} vs {earlier}");
        Assert.Equal(0, a.CompareTo(new AudioTime(earlier)));
        Assert.Equal(0, b.CompareTo(new AudioTime(later)));
    }

    [Theory]
    [InlineData(0L, 1L)]
    [InlineData(0L, long.MaxValue)]
    [InlineData(long.MaxValue - 1, long.MaxValue)]
    [InlineData(0L, 1L << 32)]
    public void ComparisonOperators_OrderByFrame(long earlier, long later)
    {
        AudioTime a = new(earlier);
        AudioTime b = new(later);
        AudioTime same = new(earlier);

        Assert.True(a < b);
        Assert.False(b < a);
        Assert.False(a < same);
        Assert.True(a <= b);
        Assert.False(b <= a);
        Assert.True(a <= same);
        Assert.True(b > a);
        Assert.False(a > b);
        Assert.False(a > same);
        Assert.True(b >= a);
        Assert.False(a >= b);
        Assert.True(a >= same);
    }

    [Theory]
    // Each seconds value is a power-of-two fraction, so seconds * rate is exactly the half-frame in the comment.
    [InlineData(48_000, 0L, 3.0 / 256, 563L)] // 562.5: to even would give 562
    [InlineData(48_000, 0L, 1.0 / 256, 188L)] // 187.5
    [InlineData(48_000, 1_000L, -3.0 / 256, 437L)] // -562.5 rounds to -563: to even would give 438
    [InlineData(44_100, 0L, 1.0 / 8, 5_513L)] // 5,512.5: to even would give 5,512
    [InlineData(44_100, 10_000L, -1.0 / 8, 4_487L)] // -5,512.5 rounds to -5,513
    public void AddSeconds_RoundsHalfAwayFromZero(int sampleRate, long start, double seconds, long expected)
    {
        Assert.Equal(new AudioTime(expected), new AudioTime(start).AddSeconds(seconds, sampleRate));
    }

    [Theory]
    // Not halfway: the nearest frame, above and below, whichever way that is (truncation would give 0 or 1 less).
    [InlineData(48_000, 0L, 0.75 / 48_000, 1L)]
    [InlineData(48_000, 0L, 0.25 / 48_000, 0L)]
    [InlineData(48_000, 0L, 1.0, 48_000L)]
    [InlineData(44_100, 100L, 2.5, 110_350L)]
    [InlineData(44_100, 100L, 0.6 / 44_100, 101L)]
    [InlineData(44_100, 100L, -0.6 / 44_100, 99L)]
    [InlineData(44_100, 100L, -0.4 / 44_100, 100L)]
    public void AddSeconds_RoundsToTheNearestFrame(int sampleRate, long start, double seconds, long expected)
    {
        Assert.Equal(new AudioTime(expected), new AudioTime(start).AddSeconds(seconds, sampleRate));
    }

    [Theory]
    [InlineData(48_000, 0L, 0.0)]
    [InlineData(48_000, 48_000L, 1.0)]
    [InlineData(44_100, 22_050L, 0.5)]
    [InlineData(8_000, 1L, 1.0 / 8_000)]
    [InlineData(192_000, 3L, 3.0 / 192_000)]
    public void ToSeconds_IsFrameDividedBySampleRate(int sampleRate, long frame, double expected)
    {
        Assert.Equal(expected, new AudioTime(frame).ToSeconds(sampleRate));
    }

    [Fact]
    public void ToSeconds_AddSeconds_RoundTrip()
    {
        Gen.Select(_sampleRates, _frames, _frames).Sample((rate, start, frames) =>
        {
            double seconds = new AudioTime(frames).ToSeconds(rate);
            return seconds == frames / (double)rate
                && AudioTime.Immediate.AddSeconds(seconds, rate) == new AudioTime(frames)
                && new AudioTime(start).AddSeconds(seconds, rate) == new AudioTime(start + frames)
                && new AudioTime(start + frames).AddSeconds(-seconds, rate) == new AudioTime(start);
        });
    }

    [Theory]
    [InlineData(7_999, true)]
    [InlineData(192_001, true)]
    [InlineData(0, true)]
    [InlineData(-48_000, true)]
    [InlineData(int.MinValue, true)]
    [InlineData(int.MaxValue, true)]
    [InlineData(7_999, false)]
    [InlineData(192_001, false)]
    [InlineData(0, false)]
    [InlineData(-48_000, false)]
    [InlineData(int.MinValue, false)]
    [InlineData(int.MaxValue, false)]
    public void SampleRate_OutOfRange_Throws(int sampleRate, bool addSeconds)
    {
        AudioTime time = new(48_000);

        ArgumentOutOfRangeException exception = addSeconds
            ? Assert.Throws<ArgumentOutOfRangeException>(() => time.AddSeconds(1.0, sampleRate))
            : Assert.Throws<ArgumentOutOfRangeException>(() => time.ToSeconds(sampleRate));

        Assert.Equal("sampleRate", exception.ParamName);
        Assert.Contains("8,000 to 192,000", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8_000)]
    [InlineData(192_000)]
    public void SampleRate_RangeEdges_Accepted(int sampleRate)
    {
        AudioTime time = new(sampleRate);

        Assert.Equal(new AudioTime(2L * sampleRate), time.AddSeconds(1.0, sampleRate));
        Assert.Equal(1.0, time.ToSeconds(sampleRate));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AddSeconds_NonFinite_Throws(double seconds)
    {
        AudioTime time = new(48_000);

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => time.AddSeconds(seconds, 48_000));

        Assert.Equal("seconds", exception.ParamName);
        Assert.Contains("finite", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-1e300)]
    public void AddSeconds_BadSecondsAndBadSampleRate_SampleRateWins(double seconds)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => AudioTime.Immediate.AddSeconds(seconds, 7_999));

        Assert.Equal("sampleRate", exception.ParamName);
    }

    [Theory]
    [InlineData(0L, -1.0 / 48_000)] // -1 frame
    [InlineData(47_999L, -1.0)]
    [InlineData(0L, -0.5 / 48_000 - 1e-12)] // just past half a frame: rounds to -1
    [InlineData(1_000L, -1e300)]
    [InlineData(long.MaxValue, -1e300)]
    [InlineData(-1L, 0.0)]
    [InlineData(long.MinValue, 0.0)]
    [InlineData(long.MinValue, -1.0)]
    public void AddSeconds_BelowZero_Throws(long start, double seconds)
    {
        AudioTime time = new(start);

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => time.AddSeconds(seconds, 48_000));

        Assert.Equal("seconds", exception.ParamName);
        Assert.Contains("below frame 0", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(48_000L, -1.0, 0L)] // exactly frame 0
    [InlineData(0L, -0.5 / 48_000 + 1e-12, 0L)] // just short of half a frame: rounds to 0
    [InlineData(-48_000L, 1.0, 0L)] // a negative start is moved back into range
    public void AddSeconds_ToFrameZero_Accepted(long start, double seconds, long expected)
    {
        Assert.Equal(new AudioTime(expected), new AudioTime(start).AddSeconds(seconds, 48_000));
    }

    [Theory]
    [InlineData(long.MaxValue, 1.0 / 8_192)] // +1 frame
    [InlineData(long.MaxValue - 8_191, 1.0)] // +8,192 frames, one past
    [InlineData(1L, 1_125_899_906_842_624.0)] // 2^50 s: exactly 2^63 frames
    [InlineData(0L, 1e300)]
    [InlineData(long.MinValue, 1e300)]
    public void AddSeconds_Overflow_Throws(long start, double seconds)
    {
        AudioTime time = new(start);

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => time.AddSeconds(seconds, 8_192));

        Assert.Equal("seconds", exception.ParamName);
        Assert.Contains("past frame 9223372036854775807", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    // 8,192 Hz makes every offset an exact double, so these rows need exact 64-bit sums near the top of the range.
    [InlineData(long.MaxValue, 0.0, long.MaxValue)]
    [InlineData(long.MaxValue - 1, 1.0 / 8_192, long.MaxValue)]
    [InlineData(long.MaxValue - 8_192, 1.0, long.MaxValue)]
    [InlineData(-1L, 1_125_899_906_842_624.0, long.MaxValue)] // 2^50 s: 2^63 frames from frame -1
    [InlineData(long.MaxValue, -1.0 / 8_192, long.MaxValue - 1)]
    public void AddSeconds_UpToLongMaxValue_IsExact(long start, double seconds, long expected)
    {
        Assert.Equal(new AudioTime(expected), new AudioTime(start).AddSeconds(seconds, 8_192));
    }
}
