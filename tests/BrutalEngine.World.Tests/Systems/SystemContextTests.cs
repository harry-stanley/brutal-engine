using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using Xunit;

namespace BrutalEngine.World.Tests.Systems;

/// <summary>The system context (docs/design/world.md, section 7): what it hands a system, and its default value.</summary>
public sealed class SystemContextTests
{
    [Theory]
    [InlineData(16_667L, 0u, true)]
    [InlineData(0L, 1u, false)]
    [InlineData(-5_000L, uint.MaxValue, false)]
    public void Constructor_PropertiesReturnTheValues(long microseconds, uint lastRunTick, bool isFirstRun)
    {
        TrackingAllocator tracking = SystemTestSupport.NewTracking();
        using (EcsWorld world = SystemTestSupport.NewWorld(tracking))
        {
            using CommandBuffer commands = new(world);
            var delta = TimeSpan.FromMicroseconds(microseconds);

            SystemContext context = new(world, commands, delta, lastRunTick, isFirstRun);

            Assert.Same(world, context.World);
            Assert.Same(commands, context.Commands);
            Assert.Equal(delta, context.Delta);
            Assert.Equal((float)delta.TotalSeconds, context.DeltaSeconds);
            Assert.Equal(lastRunTick, context.LastRunTick);
            Assert.Equal(isFirstRun, context.IsFirstRun);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void DeltaSeconds_IsDeltaInSeconds()
    {
        SystemContext context = new(null!, null!, TimeSpan.FromMilliseconds(250), 1, false);

        Assert.Equal(0.25f, context.DeltaSeconds);
    }

    [Fact]
    public void Default_HasNoWorldOrCommands()
    {
        SystemContext context = default;

        Assert.Null(context.World);
        Assert.Null(context.Commands);
        Assert.Equal(TimeSpan.Zero, context.Delta);
        Assert.Equal(0f, context.DeltaSeconds);
        Assert.Equal(0u, context.LastRunTick);
        Assert.False(context.IsFirstRun);
    }
}
