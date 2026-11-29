using System;
using System.Threading;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>The manual clock: scripted timestamps and wall-clock time, and its refusals.</summary>
public sealed class ManualTimeProviderTests
{
    [Fact]
    public void Advance_MovesTimestamp()
    {
        ManualTimeProvider clock = new();
        long before = clock.GetTimestamp();

        clock.Advance(TimeSpan.FromTicks(15_000));
        clock.Advance(TimeSpan.Zero);
        clock.Advance(TimeSpan.FromMilliseconds(1.5));

        Assert.Equal(10_000_000, clock.TimestampFrequency);
        Assert.Equal(0, before);
        Assert.Equal(30_000, clock.GetTimestamp());
        Assert.Equal(TimeSpan.FromMilliseconds(3), clock.GetElapsedTime(before));
        Assert.Equal(ManualTimeProvider.Start + TimeSpan.FromMilliseconds(3), clock.GetUtcNow());
    }

    [Fact]
    public void Advance_Negative_Throws()
    {
        ManualTimeProvider clock = new();
        clock.Advance(TimeSpan.FromTicks(5));

        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(-1)));

        Assert.Equal("delta", exception.ParamName);
        Assert.Equal(5, clock.GetTimestamp());
        Assert.Equal(ManualTimeProvider.Start.AddTicks(5), clock.GetUtcNow());
    }

    [Fact]
    public void Advance_ToMaximumWallClock_IsAccepted()
    {
        ManualTimeProvider clock = new();
        clock.Advance(TimeSpan.FromTicks(7));

        clock.Advance(TimeSpan.FromTicks(DateTimeOffset.MaxValue.UtcTicks - ManualTimeProvider.Start.UtcTicks - 7));

        Assert.Equal(DateTimeOffset.MaxValue, clock.GetUtcNow());
    }

    [Fact]
    public void Advance_PastMaximumWallClock_ThrowsAndKeepsTime()
    {
        ManualTimeProvider clock = new();
        clock.Advance(TimeSpan.FromTicks(7));
        long overflow = DateTimeOffset.MaxValue.UtcTicks - ManualTimeProvider.Start.UtcTicks - 6;

        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(overflow)));

        Assert.Equal("delta", exception.ParamName);
        Assert.Equal(7, clock.GetTimestamp());
    }

    [Fact]
    public void NewClock_ReportsStartInUtc()
    {
        ManualTimeProvider clock = new();

        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), ManualTimeProvider.Start);
        Assert.Equal(ManualTimeProvider.Start, clock.GetUtcNow());
        Assert.Same(TimeZoneInfo.Utc, clock.LocalTimeZone);
        Assert.Equal(TimeSpan.Zero, clock.GetLocalNow().Offset);
    }

    [Fact]
    public void CreateTimer_Throws()
    {
        ManualTimeProvider clock = new();

        Assert.Throws<NotSupportedException>(
            () => clock.CreateTimer(static _ => { }, null, TimeSpan.Zero, Timeout.InfiniteTimeSpan));
    }
}
