using System;
using System.Globalization;

namespace BrutalEngine.Audio;

/// <summary>A point on the mixer's timeline, counted in frames from the mixer's first frame.</summary>
/// <param name="Frame">
/// The number of mixer frames before this point. A frame is one sample per channel, so a second has as many frames as
/// the mixer's sample rate. Frame 0 is <see cref="Immediate"/>.
/// </param>
/// <remarks>
/// <para>
/// Times order and compare by <see cref="Frame"/>. The constructor checks nothing; <see cref="AddSeconds"/> never
/// returns a negative frame. The seconds conversions take the sample rate, from 8,000 to 192,000 Hz (the range of an
/// <see cref="AudioFormat"/>), and check it before any other argument.
/// </para>
/// <para>
/// Immutable and safe to use from any thread. No member allocates, except <c>ToString</c> and a member that throws.
/// </para>
/// </remarks>
public readonly record struct AudioTime(long Frame) : IComparable<AudioTime>
{
    private const int MinSampleRate = 8_000;
    private const int MaxSampleRate = 192_000;

    // 2^64 frames: an offset this large or larger leaves the long range whatever the start, and any smaller integral
    // double converts to Int128 exactly.
    private const double OffsetBound = 18_446_744_073_709_551_616.0;

    /// <summary>Frame 0, the same value as <c>default(AudioTime)</c>: as soon as a command reaches the mixer.</summary>
    /// <value>An <see cref="AudioTime"/> whose <see cref="Frame"/> is 0.</value>
    public static AudioTime Immediate => default;

    /// <summary>Returns this time moved by <paramref name="seconds"/>, rounded to the nearest frame.</summary>
    /// <param name="seconds">
    /// The offset in seconds; negative moves earlier. <c>seconds * sampleRate</c> is rounded to the nearest whole
    /// frame, and a value exactly halfway between two frames rounds away from zero.
    /// </param>
    /// <param name="sampleRate">The mixer's sample rate in Hz, from 8,000 to 192,000.</param>
    /// <returns>The moved time, whose frame is from 0 to <see cref="long.MaxValue"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="sampleRate"/> is outside 8,000 to 192,000 (checked first); or <paramref name="seconds"/> is NaN
    /// or infinite, or moves the frame below 0 or past <see cref="long.MaxValue"/>.
    /// </exception>
    public AudioTime AddSeconds(double seconds, int sampleRate)
    {
        ThrowIfSampleRateOutOfRange(sampleRate);
        if (!double.IsFinite(seconds))
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The offset in seconds must be finite.");
        }

        double offset = Math.Round(seconds * sampleRate, MidpointRounding.AwayFromZero);
        Int128 frame = offset >= OffsetBound ? Int128.MaxValue
            : offset <= -OffsetBound ? Int128.MinValue
            : (Int128)Frame + (Int128)offset;
        if (frame < 0)
        {
            throw OutOfRange(seconds, sampleRate, "below frame 0");
        }

        if (frame > long.MaxValue)
        {
            throw OutOfRange(seconds, sampleRate, "past frame 9223372036854775807 (long.MaxValue)");
        }

        return new AudioTime((long)frame);
    }

    /// <summary>Returns how many seconds this time is after frame 0: <see cref="Frame"/> divided by the sample rate.</summary>
    /// <param name="sampleRate">The mixer's sample rate in Hz, from 8,000 to 192,000.</param>
    /// <returns>The time in seconds, computed in <see langword="double"/> arithmetic.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sampleRate"/> is outside 8,000 to 192,000.</exception>
    public double ToSeconds(int sampleRate)
    {
        ThrowIfSampleRateOutOfRange(sampleRate);
        return Frame / (double)sampleRate;
    }

    /// <summary>Compares two times by their <see cref="Frame"/>.</summary>
    /// <param name="other">The time to compare with.</param>
    /// <returns>Less than 0 if this time is earlier, 0 if both are the same frame, greater than 0 if it's later.</returns>
    public int CompareTo(AudioTime other) => Frame.CompareTo(other.Frame);

    /// <summary>Returns whether <paramref name="left"/> is an earlier frame than <paramref name="right"/>.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/>'s <see cref="Frame"/> is the smaller.</returns>
    public static bool operator <(AudioTime left, AudioTime right) => left.Frame < right.Frame;

    /// <summary>Returns whether <paramref name="left"/> is the same frame as <paramref name="right"/> or earlier.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns><see langword="true"/> unless <paramref name="left"/>'s <see cref="Frame"/> is the larger.</returns>
    public static bool operator <=(AudioTime left, AudioTime right) => left.Frame <= right.Frame;

    /// <summary>Returns whether <paramref name="left"/> is a later frame than <paramref name="right"/>.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/>'s <see cref="Frame"/> is the larger.</returns>
    public static bool operator >(AudioTime left, AudioTime right) => left.Frame > right.Frame;

    /// <summary>Returns whether <paramref name="left"/> is the same frame as <paramref name="right"/> or later.</summary>
    /// <param name="left">The first time.</param>
    /// <param name="right">The second time.</param>
    /// <returns><see langword="true"/> unless <paramref name="left"/>'s <see cref="Frame"/> is the smaller.</returns>
    public static bool operator >=(AudioTime left, AudioTime right) => left.Frame >= right.Frame;

    private static void ThrowIfSampleRateOutOfRange(int sampleRate)
    {
        if (sampleRate is < MinSampleRate or > MaxSampleRate)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleRate),
                sampleRate,
                "The sample rate must be from 8,000 to 192,000 Hz.");
        }
    }

    private ArgumentOutOfRangeException OutOfRange(double seconds, int sampleRate, string where) =>
        new(
            nameof(seconds),
            seconds,
            string.Create(
                CultureInfo.InvariantCulture,
                $"Moving frame {Frame} by {seconds} s at {sampleRate} Hz ends {where}."));
}
