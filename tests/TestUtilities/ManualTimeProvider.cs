using System;
using System.Threading;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// A clock that moves only when a test advances it, so timing code runs deterministically and costs no real time.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TimestampFrequency"/> is 10,000,000 (100 ns ticks, the unit of <see cref="TimeSpan.Ticks"/>).
/// <see cref="GetTimestamp"/> starts at 0 and returns exactly the ticks advanced so far; <see cref="GetUtcNow"/>
/// returns <see cref="Start"/> plus the same elapsed time, and <see cref="LocalTimeZone"/> is UTC, so nothing reads
/// the machine's clock or time zone.
/// </para>
/// <para>
/// It has no timers: <see cref="CreateTimer"/> throws, because a timer would need either real time or a scheduler
/// this clock doesn't have. Not thread-safe: advance and read it on the test's thread. Allocates nothing.
/// </para>
/// </remarks>
public sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks;

    /// <summary>The wall-clock time a new provider reports: 2026-01-01 00:00:00 UTC.</summary>
    public static DateTimeOffset Start { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Gets the ticks per second of <see cref="GetTimestamp"/>: 10,000,000, the ticks of a <see cref="TimeSpan"/>.</summary>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>Gets the time zone of local times: always <see cref="TimeZoneInfo.Utc"/>, whatever the machine's is.</summary>
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <summary>Gets the scripted timestamp: the ticks advanced since the provider was created.</summary>
    /// <returns>0 at first, then the sum of every <see cref="Advance"/> in 100 ns ticks.</returns>
    public override long GetTimestamp() => _ticks;

    /// <summary>Gets the scripted wall-clock time.</summary>
    /// <returns><see cref="Start"/> plus the time advanced so far.</returns>
    public override DateTimeOffset GetUtcNow() => Start.AddTicks(_ticks);

    /// <summary>Moves the clock forward.</summary>
    /// <param name="delta">How far: zero or more.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="delta"/> is negative, or would move <see cref="GetUtcNow"/> past
    /// <see cref="DateTimeOffset.MaxValue"/>. The clock doesn't move.
    /// </exception>
    public void Advance(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);
        if (delta.Ticks > DateTimeOffset.MaxValue.UtcTicks - Start.UtcTicks - _ticks)
        {
            throw new ArgumentOutOfRangeException(nameof(delta), delta, "The clock would pass DateTimeOffset.MaxValue.");
        }

        _ticks += delta.Ticks;
    }

    /// <summary>Not supported: this clock has no timers.</summary>
    /// <param name="callback">Unused.</param>
    /// <param name="state">Unused.</param>
    /// <param name="dueTime">Unused.</param>
    /// <param name="period">Unused.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="NotSupportedException">Always: a timer would run on real time, which this clock never reads.</exception>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        throw new NotSupportedException("ManualTimeProvider has no timers: advance the clock and call the code under test.");
}
