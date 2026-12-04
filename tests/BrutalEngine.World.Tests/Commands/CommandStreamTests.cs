using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Tests.Entities;
using Xunit;

namespace BrutalEngine.World.Tests.Commands;

/// <summary>
/// The command stream's growth, limits and reset, and the record layout it holds (docs/design/world.md, section 6,
/// "Record format").
/// </summary>
public sealed unsafe class CommandStreamTests
{
    [Theory]
    [InlineData(1, 8)]
    [InlineData(7, 8)]
    [InlineData(8, 8)]
    [InlineData(9, 16)]
    public void Constructor_RoundsCapacityUpToEight(int initialCapacity, int expected)
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (CommandStream stream = new(tracking, initialCapacity))
        {
            Assert.Equal(expected, stream.Capacity);
            Assert.Equal(0, stream.Length);
            Assert.Equal(expected, tracking.LiveBytes);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Reserve_PastCapacity_DoublesAtLeastToTheRecordAndKeepsCommittedBytes()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using (CommandStream stream = new(tracking, 8))
        {
            Fill(stream, 8, 0x11);

            // 8 + 16 = 24 bytes: doubling gives 16, too small, so the stream grows to exactly what the record needs.
            Fill(stream, 16, 0x22);
            Assert.Equal(24, stream.Capacity);

            // 24 + 8 = 32 bytes: doubling gives 48.
            Fill(stream, 8, 0x33);
            Assert.Equal(48, stream.Capacity);
            Assert.Equal(32, stream.Length);
            AssertBytes(stream, 0, 8, 0x11);
            AssertBytes(stream, 8, 16, 0x22);
            AssertBytes(stream, 24, 8, 0x33);
            Assert.Equal(1, tracking.LiveAllocationCount);
            Assert.Equal(3, tracking.TotalAllocationCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Reserve_ExactlyToCapacity_DoesNotGrow()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using CommandStream stream = new(tracking, 16);
        Fill(stream, 8, 0x11);
        byte* end = stream.Reserve(8);

        Assert.Equal(16, stream.Capacity);
        Assert.Equal(1, tracking.TotalAllocationCount);
        Assert.True(stream.At(0) + 8 == end, "Reserve didn't return the address after the committed bytes.");
        Assert.Equal(8, stream.Length);
    }

    [Fact]
    public void Reserve_PastTheMaximum_ThrowsAndLeavesTheStreamUnchanged()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using CommandStream stream = new(tracking, 8, maxBytes: 32);
        Fill(stream, 24, 0x44);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => stream.Reserve(16));

        Assert.Contains("The command buffer is full", error.Message, StringComparison.Ordinal);
        Assert.Contains("32 bytes", error.Message, StringComparison.Ordinal);
        Assert.Equal(24, stream.Length);
        Assert.Equal(24, stream.Capacity);
        AssertBytes(stream, 0, 24, 0x44);

        // Up to the maximum itself is allowed, and growth stops there instead of doubling past it.
        Fill(stream, 8, 0x55);
        Assert.Equal(32, stream.Capacity);
        AssertBytes(stream, 0, 24, 0x44);
        AssertBytes(stream, 24, 8, 0x55);
    }

    [Fact]
    public void Reserve_AllocationFails_LeavesTheStreamUnchanged()
    {
        // Tracked underneath, so a failure path that frees the old block early or leaks it fails the leak check.
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        FailingAllocator failing = new(tracking);
        using (CommandStream stream = new(failing, 8))
        {
            Fill(stream, 8, 0x66);
            failing.FailNext = true;

            _ = Assert.ThrowsAny<OutOfMemoryException>(() => stream.Reserve(8));

            Assert.Equal(8, stream.Length);
            Assert.Equal(8, stream.Capacity);
            Assert.Equal(1, tracking.LiveAllocationCount);
            AssertBytes(stream, 0, 8, 0x66);
            Fill(stream, 8, 0x77);
            AssertBytes(stream, 0, 8, 0x66);
            AssertBytes(stream, 8, 8, 0x77);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Reset_EmptiesAndKeepsTheBlock()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        using CommandStream stream = new(tracking, 8);
        Fill(stream, 32, 0x11);
        int capacity = stream.Capacity;

        stream.Reset();

        Assert.Equal(0, stream.Length);
        Assert.Equal(capacity, stream.Capacity);
        Fill(stream, 32, 0x22);
        Assert.Equal(2, tracking.TotalAllocationCount);
        AssertBytes(stream, 0, 32, 0x22);
    }

    [Fact]
    public void Dispose_FreesTheBlockOnce()
    {
        TrackingAllocator tracking = EntityTestSupport.NewTracking();
        CommandStream stream = new(tracking, 64);
        Fill(stream, 16, 0x11);

        stream.Dispose();
        stream.Dispose();

        Assert.Equal(0, stream.Capacity);
        Assert.Equal(0, stream.Length);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Records_HaveTheDocumentedLayout()
    {
        Assert.Equal(16, Unsafe.SizeOf<CommandRecord>());
        Assert.Equal(16, CommandRecord.Size);
        Assert.Equal(8, CommandRecord.Alignment);
        CommandRecord record = default;
        Assert.Equal(
            ["Op", "Flags", "ComponentCount", "PayloadBytes", "Target"],
            Array.ConvertAll(typeof(CommandRecord).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), f => f.Name));
        Assert.Equal(0, Offset(ref record, ref Unsafe.As<CommandOp, byte>(ref record.Op)));
        Assert.Equal(1, Offset(ref record, ref record.Flags));
        Assert.Equal(2, Offset(ref record, ref Unsafe.As<ushort, byte>(ref record.ComponentCount)));
        Assert.Equal(4, Offset(ref record, ref Unsafe.As<int, byte>(ref record.PayloadBytes)));
        Assert.Equal(8, Offset(ref record, ref Unsafe.As<Entity, byte>(ref record.Target)));

        Assert.Equal(8, Unsafe.SizeOf<CommandComponent>());
        Assert.Equal(8, CommandComponent.Size);
        CommandComponent entry = default;
        Assert.Equal(
            ["Id", "ValueBytes"],
            Array.ConvertAll(typeof(CommandComponent).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), f => f.Name));
        Assert.Equal(0, Offset(ref entry, ref Unsafe.As<int, byte>(ref entry.Id)));
        Assert.Equal(4, Offset(ref entry, ref Unsafe.As<int, byte>(ref entry.ValueBytes)));
    }

    [Fact]
    public void CommandOp_HasTheRecordValues()
    {
        Assert.Equal(sizeof(byte), Unsafe.SizeOf<CommandOp>());
        Assert.Equal(
            [(CommandOp.Spawn, 1), (CommandOp.Despawn, 2), (CommandOp.Set, 3), (CommandOp.Remove, 4), (CommandOp.SpawnBatch, 5)],
            Array.ConvertAll(Enum.GetValues<CommandOp>(), op => (op, (int)op)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 8)]
    [InlineData(7, 8)]
    [InlineData(8, 8)]
    [InlineData(9, 16)]
    [InlineData(1024, 1024)]
    [InlineData(int.MaxValue - 7, int.MaxValue - 7)]
    public void Align_RoundsUpToEight(int bytes, int expected) => Assert.Equal(expected, CommandRecord.Align(bytes));

    private static long Offset<TStruct>(ref TStruct value, ref byte field)
        where TStruct : unmanaged => Unsafe.ByteOffset(ref Unsafe.As<TStruct, byte>(ref value), ref field);

    private static void Fill(CommandStream stream, int bytes, byte value)
    {
        new Span<byte>(stream.Reserve(bytes), bytes).Fill(value);
        stream.Commit(bytes);
    }

    private static void AssertBytes(CommandStream stream, int offset, int bytes, byte value)
    {
        ReadOnlySpan<byte> span = new(stream.At(offset), bytes);
        Assert.True(span.IndexOfAnyExcept(value) < 0, $"Bytes {offset} to {offset + bytes - 1} aren't all 0x{value:X2}.");
    }
}
