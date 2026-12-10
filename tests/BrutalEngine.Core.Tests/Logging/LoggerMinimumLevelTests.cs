using System;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Core.Tests.Logging;

public sealed class LoggerMinimumLevelTests
{
    private const int WarmUpIterations = 64;

    [Fact]
    public void SetMinimumLevel_ExistingCategories_TakeTheNewLevel()
    {
        using Logger logger = CreateLogger();
        LogCategory first = logger.CreateCategory("First");
        LogCategory second = logger.CreateCategory("Second");

        logger.SetMinimumLevel(LogLevel.Error);

        Assert.False(first.IsEnabled(LogLevel.Warning));
        Assert.True(first.IsEnabled(LogLevel.Error));
        Assert.False(second.IsEnabled(LogLevel.Warning));
        Assert.True(second.IsEnabled(LogLevel.Error));
    }

    [Fact]
    public void SetMinimumLevel_LaterCategory_IsCreatedAtTheNewLevel()
    {
        using Logger logger = CreateLogger();

        logger.SetMinimumLevel(LogLevel.Trace);
        LogCategory later = logger.CreateCategory("Later");

        Assert.True(later.IsEnabled(LogLevel.Trace));
        Assert.True(logger.IsEnabled(later, LogLevel.Trace));
    }

    [Fact]
    public void SetMinimumLevel_OverriddenCategories_KeepTheirLevels()
    {
        using Logger logger = CreateLogger();
        LogCategory verbose = logger.CreateCategory("Verbose");
        LogCategory plain = logger.CreateCategory("Plain");

        // Overridden to the logger's current minimum: still an override, so a later minimum must leave it alone.
        LogCategory pinned = logger.CreateCategory("Pinned");
        LogCategory other = logger.CreateCategory("Other");
        logger.SetLevel(verbose, LogLevel.Trace);
        logger.SetLevel(pinned, LogLevel.Information);

        logger.SetMinimumLevel(LogLevel.Critical);

        Assert.True(verbose.IsEnabled(LogLevel.Trace));
        Assert.True(pinned.IsEnabled(LogLevel.Information));
        Assert.False(pinned.IsEnabled(LogLevel.Debug));
        Assert.False(plain.IsEnabled(LogLevel.Error));
        Assert.True(plain.IsEnabled(LogLevel.Critical));
        Assert.False(other.IsEnabled(LogLevel.Error));
    }

    [Fact]
    public void SetLevel_AfterSetMinimumLevel_OverridesLaterMinimums()
    {
        using Logger logger = CreateLogger();
        LogCategory category = logger.CreateCategory("Category");
        logger.SetMinimumLevel(LogLevel.Error);

        logger.SetLevel(category, LogLevel.Debug);
        logger.SetMinimumLevel(LogLevel.Warning);

        Assert.True(category.IsEnabled(LogLevel.Debug));
        Assert.False(category.IsEnabled(LogLevel.Trace));
    }

    [Fact]
    public void SetMinimumLevel_CalledTwice_LastWinsInBothDirections()
    {
        using Logger logger = CreateLogger();
        LogCategory category = logger.CreateCategory("Category");

        logger.SetMinimumLevel(LogLevel.Critical);
        logger.SetMinimumLevel(LogLevel.Debug);

        Assert.True(category.IsEnabled(LogLevel.Debug));
        Assert.False(category.IsEnabled(LogLevel.Trace));
        Assert.True(logger.CreateCategory("Later").IsEnabled(LogLevel.Debug));

        logger.SetMinimumLevel(LogLevel.Error);

        Assert.False(category.IsEnabled(LogLevel.Warning));
        Assert.False(logger.CreateCategory("Last").IsEnabled(LogLevel.Warning));
    }

    [Theory]
    [InlineData(LogLevel.Trace)]
    [InlineData(LogLevel.Debug)]
    [InlineData(LogLevel.Information)]
    [InlineData(LogLevel.Warning)]
    [InlineData(LogLevel.Error)]
    [InlineData(LogLevel.Critical)]
    [InlineData(LogLevel.None)]
    public void SetMinimumLevel_EachDefinedLevel_IsTheFilter(LogLevel level)
    {
        using Logger logger = CreateLogger();
        LogCategory before = logger.CreateCategory("Before");

        logger.SetMinimumLevel(level);
        LogCategory after = logger.CreateCategory("After");

        for (int value = (int)LogLevel.Trace; value <= (int)LogLevel.None; value++)
        {
            var asked = (LogLevel)value;
            bool expected = asked >= level && asked < LogLevel.None;
            Assert.Equal(expected, before.IsEnabled(asked));
            Assert.Equal(expected, after.IsEnabled(asked));
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(255)]
    public void SetMinimumLevel_UndefinedLevel_ThrowsAndChangesNothing(int value)
    {
        using Logger logger = CreateLogger();
        LogCategory existing = logger.CreateCategory("Existing");
        logger.SetMinimumLevel(LogLevel.Warning);

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => logger.SetMinimumLevel((LogLevel)value));

        Assert.Equal("level", exception.ParamName);
        Assert.False(existing.IsEnabled(LogLevel.Information));
        Assert.True(existing.IsEnabled(LogLevel.Warning));
        LogCategory later = logger.CreateCategory("Later");
        Assert.False(later.IsEnabled(LogLevel.Information));
        Assert.True(later.IsEnabled(LogLevel.Warning));
    }

    [Fact]
    public void SetMinimumLevel_Disposed_Throws()
    {
        Logger logger = CreateLogger();
        logger.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => logger.SetMinimumLevel(LogLevel.Warning));
    }

    [Fact]
    public void SetMinimumLevel_AfterGarbageCollection_DoesNotAllocate()
    {
        using Logger logger = CreateLogger();
        LogCategory plain = logger.CreateCategory("Plain");
        LogCategory overridden = logger.CreateCategory("Overridden");
        logger.SetLevel(overridden, LogLevel.Trace);
        for (int i = 0; i < WarmUpIterations; i++)
        {
            logger.SetMinimumLevel((LogLevel)(i % 7));
            logger.SetLevel(overridden, LogLevel.Trace);
        }

        // A collection drops weakly held runtime caches (Enum.IsDefined's); a range check must not need them.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        logger.SetMinimumLevel(LogLevel.Error);
        logger.SetLevel(overridden, LogLevel.Debug);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.False(plain.IsEnabled(LogLevel.Warning));
        Assert.True(overridden.IsEnabled(LogLevel.Debug));
    }

    private static Logger CreateLogger() => new(new LoggerOptions { Sinks = [new RecordingSink()] });
}
