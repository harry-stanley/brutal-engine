using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>Owner-thread and disposal checks of every command buffer member, and their order.</summary>
public sealed partial class CommandBufferTests
{
    [Theory]
    [InlineData(CommandMember.Constructor)]
    [InlineData(CommandMember.World)]
    [InlineData(CommandMember.CommandCount)]
    [InlineData(CommandMember.ByteCount)]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    [InlineData(CommandMember.SpawnBatch1)]
    [InlineData(CommandMember.SpawnBatch2)]
    [InlineData(CommandMember.SpawnBatch3)]
    [InlineData(CommandMember.SpawnBatch4)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    [InlineData(CommandMember.LastPlaybackSkippedCount)]
    [InlineData(CommandMember.Playback)]
    [InlineData(CommandMember.Clear)]
    [InlineData(CommandMember.Dispose)]
    public void OtherThread_Throws(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            using CommandBuffer buffer = new(world);
            Entity reserved = buffer.Spawn();
            buffer.Despawn(target);
            int live = tracking.LiveAllocationCount;
            uint changeTick = world.ChangeTick;

            Exception? failure = EntityTestSupport.RunOnOtherThread(() => CommandTestSupport.Invoke(buffer, world, member, target));

            WrongThreadException error = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal(CommandTestSupport.ApiName(member), error.ApiName);
            Assert.Equal(2, buffer.CommandCount);
            Assert.Equal(16 + 16, buffer.ByteCount);
            Assert.True(world.IsPending(reserved));
            Assert.Equal(1, CommandTestSupport.PendingCount(world));
            Assert.Equal(live, tracking.LiveAllocationCount);
            Assert.Equal(1, world.Get<Health>(target).Value);
            Assert.Equal(changeTick, world.ChangeTick);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Constructor)]
    [InlineData(CommandMember.World)]
    [InlineData(CommandMember.CommandCount)]
    [InlineData(CommandMember.ByteCount)]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.SpawnBatch1)]
    [InlineData(CommandMember.SpawnBatch4)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    [InlineData(CommandMember.LastPlaybackSkippedCount)]
    [InlineData(CommandMember.Playback)]
    [InlineData(CommandMember.Clear)]
    [InlineData(CommandMember.Dispose)]
    public void OtherThread_DisposedBufferAndWorld_ThrowsWrongThreadFirst(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        CommandBuffer buffer = new(world);
        buffer.Dispose();
        world.Dispose();

        Exception? failure = EntityTestSupport.RunOnOtherThread(() => CommandTestSupport.Invoke(buffer, world, member, Entity.Null));

        WrongThreadException error = Assert.IsType<WrongThreadException>(failure);
        Assert.Equal(CommandTestSupport.ApiName(member), error.ApiName);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void OtherThread_InvalidCapacity_ThrowsWrongThreadFirst()
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Exception? failure = EntityTestSupport.RunOnOtherThread(() => new CommandBuffer(world, 0).Dispose());

            Assert.IsType<WrongThreadException>(failure);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.World)]
    [InlineData(CommandMember.CommandCount)]
    [InlineData(CommandMember.ByteCount)]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    [InlineData(CommandMember.SpawnBatch1)]
    [InlineData(CommandMember.SpawnBatch2)]
    [InlineData(CommandMember.SpawnBatch3)]
    [InlineData(CommandMember.SpawnBatch4)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    [InlineData(CommandMember.LastPlaybackSkippedCount)]
    [InlineData(CommandMember.Playback)]
    [InlineData(CommandMember.Clear)]
    public void DisposedBuffer_Throws(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            Entity target = world.Spawn(new Health(1));
            CommandBuffer buffer = new(world);
            buffer.Dispose();

            ObjectDisposedException error = Assert.Throws<ObjectDisposedException>(() => CommandTestSupport.Invoke(buffer, world, member, target));

            Assert.Equal(typeof(CommandBuffer).FullName, error.ObjectName);
            Assert.Equal(0, CommandTestSupport.PendingCount(world));
            Assert.Equal(1, world.Get<Health>(target).Value);
            buffer.Dispose();
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    public void DisposedBuffer_NullTarget_ThrowsDisposedFirst(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            CommandBuffer buffer = new(world);
            buffer.Dispose();

            _ = Assert.Throws<ObjectDisposedException>(() => CommandTestSupport.Invoke(buffer, world, member, Entity.Null));
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void DisposedBuffer_SameTypeTwice_ThrowsDisposedFirst(int arity)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        using (world)
        {
            CommandBuffer buffer = new(world);
            buffer.Dispose();
            Position p = new(1, 2);
            Action spawn = arity switch
            {
                2 => () => buffer.Spawn(p, p),
                3 => () => buffer.Spawn(p, p, p),
                _ => () => buffer.Spawn(p, p, p, p),
            };

            _ = Assert.Throws<ObjectDisposedException>(spawn);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.World)]
    [InlineData(CommandMember.CommandCount)]
    [InlineData(CommandMember.ByteCount)]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    [InlineData(CommandMember.SpawnBatch1)]
    [InlineData(CommandMember.SpawnBatch2)]
    [InlineData(CommandMember.SpawnBatch3)]
    [InlineData(CommandMember.SpawnBatch4)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    [InlineData(CommandMember.LastPlaybackSkippedCount)]
    [InlineData(CommandMember.Playback)]
    [InlineData(CommandMember.Clear)]
    [InlineData(CommandMember.Dispose)]
    public void DisposedBufferAndWorld_NamesTheBufferFirst(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        CommandBuffer buffer = new(world);
        buffer.Dispose();
        world.Dispose();

        Exception? error = Record.Exception(() => CommandTestSupport.Invoke(buffer, world, member, Entity.Null));

        if (member == CommandMember.Dispose)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Equal(typeof(CommandBuffer).FullName, Assert.IsType<ObjectDisposedException>(error).ObjectName);
        }

        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(CommandMember.Constructor)]
    [InlineData(CommandMember.World)]
    [InlineData(CommandMember.CommandCount)]
    [InlineData(CommandMember.ByteCount)]
    [InlineData(CommandMember.Spawn0)]
    [InlineData(CommandMember.Spawn1)]
    [InlineData(CommandMember.Spawn2)]
    [InlineData(CommandMember.Spawn3)]
    [InlineData(CommandMember.Spawn4)]
    [InlineData(CommandMember.SpawnBatch1)]
    [InlineData(CommandMember.SpawnBatch2)]
    [InlineData(CommandMember.SpawnBatch3)]
    [InlineData(CommandMember.SpawnBatch4)]
    [InlineData(CommandMember.Despawn)]
    [InlineData(CommandMember.Set)]
    [InlineData(CommandMember.Remove)]
    [InlineData(CommandMember.LastPlaybackSkippedCount)]
    [InlineData(CommandMember.Playback)]
    [InlineData(CommandMember.Clear)]
    public void DisposedWorld_Throws(CommandMember member)
    {
        (TrackingAllocator tracking, EcsWorld world) = CommandTestSupport.NewTrackedWorld();
        Entity target = world.Spawn(new Health(1));
        CommandBuffer buffer = new(world);
        _ = buffer.Spawn();
        world.Dispose();

        ObjectDisposedException error = Assert.Throws<ObjectDisposedException>(() => CommandTestSupport.Invoke(buffer, world, member, target));

        Assert.Equal(typeof(EcsWorld).FullName, error.ObjectName);
        buffer.Dispose();
        tracking.ThrowIfLeaks();
    }
}
