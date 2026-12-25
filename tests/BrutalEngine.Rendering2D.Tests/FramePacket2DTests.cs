using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class FramePacket2DTests
{
    // Every public member, by the name the thread and disposal rows call it with. "Append(-1)" and "AddRetained(null)" pass
    // an argument the member rejects, so those rows show the thread and disposal checks run before the argument check.
    public static TheoryData<string> Members =>
        ["Name", "Count", "RetainedCount", "Capacity", "Sprites", "Clear", "Add", "Append", "Append(-1)", "AddRetained", "AddRetained(null)", "Dispose"];

    public static TheoryData<string> MembersButDispose =>
        ["Name", "Count", "RetainedCount", "Capacity", "Sprites", "Clear", "Add", "Append", "Append(-1)", "AddRetained", "AddRetained(null)"];

    [Fact]
    public void Constructor_NullOptions_Throws()
    {
        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => new FramePacket2D(null!));

        Assert.Equal("options", e.ParamName);
    }

    [Theory]
    [InlineData(1, 0, "Packet", "MaxCapacity")]
    [InlineData(1, 16_777_217, "Packet", "MaxCapacity")]
    [InlineData(0, 16, "Packet", "InitialCapacity")]
    [InlineData(17, 16, "Packet", "InitialCapacity")]
    [InlineData(4, 16, "", "Name")]
    public void Constructor_ValidatesOptions(int initialCapacity, int maxCapacity, string name, string option)
    {
        TrackingAllocator allocator = NewTracking();
        FramePacket2DOptions options = new()
        {
            Allocator = allocator,
            InitialCapacity = initialCapacity,
            MaxCapacity = maxCapacity,
            Name = name,
        };

        ArgumentException e = option == "Name"
            ? Assert.Throws<ArgumentException>(() => new FramePacket2D(options))
            : Assert.Throws<ArgumentOutOfRangeException>(() => new FramePacket2D(options));

        Assert.Contains($"FramePacket2DOptions.{option}", e.Message, StringComparison.Ordinal);
        Assert.Equal("options", e.ParamName);
        Assert.Equal(0, allocator.TotalAllocationCount);
    }

    [Fact]
    public void Constructor_NullName_Throws()
    {
        TrackingAllocator allocator = NewTracking();
        FramePacket2DOptions options = new() { Allocator = allocator, Name = null! };

        ArgumentException e = Assert.Throws<ArgumentException>(() => new FramePacket2D(options));

        Assert.Contains("FramePacket2DOptions.Name", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, allocator.TotalAllocationCount);
    }

    [Fact]
    public void Constructor_StartsEmpty()
    {
        TrackingAllocator allocator = NewTracking();
        FramePacket2DOptions options = new() { Allocator = allocator, InitialCapacity = 7, MaxCapacity = 100, Name = "Hud" };

        using (FramePacket2D packet = new(options))
        {
            Assert.Equal("Hud", packet.Name);
            Assert.Equal(0, packet.Count);
            Assert.Equal(7, packet.Capacity);
            Assert.True(packet.Sprites.IsEmpty);
            Assert.Equal(1, allocator.LiveAllocationCount);
            Assert.Equal(7 * Unsafe.SizeOf<Sprite2D>(), allocator.LiveBytes);
        }

        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_DefaultOptions_StartsAtDefaultCapacity()
    {
        using FramePacket2D packet = new(new FramePacket2DOptions());

        Assert.Equal("Packet", packet.Name);
        Assert.Equal(0, packet.Count);
        Assert.Equal(1024, packet.Capacity);
        Assert.IsType<HeapAllocator>(packet.Allocator);
    }

    [Fact]
    public void AddAppend_KeepOrder()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 16, 64);

        packet.Add(Entry(1));
        Span<Sprite2D> appended = packet.Append(2);
        Assert.Equal(2, appended.Length);
        Assert.Equal(default, appended[0]);
        Assert.Equal(default, appended[1]);
        appended[0] = Entry(2);
        appended[1] = Entry(3);
        packet.Add(Entry(4));
        packet.Append(1)[0] = Entry(5);

        Assert.Equal(5, packet.Count);
        AssertEntries(packet, 1, 2, 3, 4, 5);
    }

    [Fact]
    public void Append_AfterClear_EntriesAreDefault()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 8, 64);
        packet.Add(Entry(1));
        packet.Add(Entry(2));
        packet.Add(Entry(3));
        packet.Clear();
        packet.Add(Entry(4));

        // The memory behind these entries still holds the cleared entries 2 and 3.
        Span<Sprite2D> appended = packet.Append(2);

        Assert.Equal(default, appended[0]);
        Assert.Equal(default, appended[1]);
        Assert.Equal(default, packet.Sprites[1]);
        Assert.Equal(default, packet.Sprites[2]);
    }

    [Fact]
    public void Append_Zero_ReturnsEmptyAndChangesNothing()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 4);
        packet.Add(Entry(1));

        Span<Sprite2D> appended = packet.Append(0);

        Assert.True(appended.IsEmpty);
        Assert.Equal(1, packet.Count);
        AssertEntries(packet, 1);
    }

    [Fact]
    public void Append_Negative_ThrowsAndChangesNothing()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 4);
        packet.Add(Entry(1));

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => packet.Append(-1));

        Assert.Equal("count", e.ParamName);
        Assert.Equal(1, packet.Count);
        Assert.Equal(4, packet.Capacity);
        AssertEntries(packet, 1);
    }

    [Fact]
    public void Clear_KeepsCapacity()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 64);
        for (int i = 0; i < 10; i++)
        {
            packet.Add(Entry(i));
        }

        long allocations = allocator.TotalAllocationCount;
        packet.Clear();

        Assert.Equal(0, packet.Count);
        Assert.Equal(16, packet.Capacity);
        Assert.True(packet.Sprites.IsEmpty);

        // Refilling up to the kept capacity takes no new memory.
        for (int i = 0; i < 16; i++)
        {
            packet.Add(Entry(100 + i));
        }

        Assert.Equal(16, packet.Capacity);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
        Assert.Equal(100UL, packet.Sprites[0].PickId);
        Assert.Equal(115UL, packet.Sprites[15].PickId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Growth_PastInitialCapacity_AllEntriesKept(bool byAppend)
    {
        TrackingAllocator allocator = NewTracking();
        using (FramePacket2D packet = NewPacket(allocator, 4, 1024))
        {
            if (byAppend)
            {
                // One call that needs four doublings (4 -> 64).
                Span<Sprite2D> appended = packet.Append(40);
                for (int i = 0; i < appended.Length; i++)
                {
                    appended[i] = Entry(i);
                }
            }
            else
            {
                for (int i = 0; i < 40; i++)
                {
                    packet.Add(Entry(i));
                }
            }

            Assert.Equal(40, packet.Count);
            Assert.Equal(64, packet.Capacity);
            for (int i = 0; i < 40; i++)
            {
                Assert.Equal(Entry(i), packet.Sprites[i]);
            }

            // Each growth freed the block it replaced.
            Assert.Equal(1, allocator.LiveAllocationCount);
            Assert.Equal(64 * Unsafe.SizeOf<Sprite2D>(), allocator.LiveBytes);
        }

        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Growth_DoublesCapacity()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 3, 1024);
        List<int> capacities = [];
        for (int i = 0; i < 13; i++)
        {
            packet.Add(Entry(i));
            capacities.Add(packet.Capacity);
        }

        int[] expected = [3, 3, 3, 6, 6, 6, 12, 12, 12, 12, 12, 12, 24];
        Assert.Equal(expected, capacities);
    }

    [Fact]
    public void Growth_StopsAtMaxCapacity()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 10, "Hud");
        List<int> capacities = [];
        for (int i = 0; i < 10; i++)
        {
            packet.Add(Entry(i));
            capacities.Add(packet.Capacity);
        }

        long allocations = allocator.TotalAllocationCount;
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => packet.Add(Entry(99)));

        int[] expected = [4, 4, 4, 4, 8, 8, 8, 8, 10, 10];
        Assert.Equal(expected, capacities);
        AssertFullMessage(e, "Hud", 11, 10);
        Assert.Equal(10, packet.Count);
        Assert.Equal(10, packet.Capacity);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
        AssertEntries(packet, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9);

        // Still full: a second call fails the same way.
        Assert.Throws<InvalidOperationException>(() => packet.Add(Entry(99)));
        Assert.Equal(10, packet.Count);
    }

    [Fact]
    public void Append_ExactFit_Succeeds_OneMoreThrows()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 10, "Hud");
        packet.Add(Entry(0));
        packet.Add(Entry(1));
        packet.Add(Entry(2));

        Span<Sprite2D> appended = packet.Append(7);
        for (int i = 0; i < appended.Length; i++)
        {
            appended[i] = Entry(3 + i);
        }

        Assert.Equal(10, packet.Count);
        Assert.Equal(10, packet.Capacity);

        long allocations = allocator.TotalAllocationCount;
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => packet.Append(1));

        AssertFullMessage(e, "Hud", 11, 10);
        Assert.Equal(10, packet.Count);
        Assert.Equal(10, packet.Capacity);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
        AssertEntries(packet, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
        Assert.True(packet.Append(0).IsEmpty);
    }

    [Fact]
    public void Append_ExactFitWithinCapacity_DoesNotGrow()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 64);
        packet.Add(Entry(0));
        long allocations = allocator.TotalAllocationCount;

        Span<Sprite2D> appended = packet.Append(3);
        for (int i = 0; i < appended.Length; i++)
        {
            appended[i] = Entry(1 + i);
        }

        Assert.Equal(4, packet.Count);
        Assert.Equal(4, packet.Capacity);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
        AssertEntries(packet, 0, 1, 2, 3);
    }

    [Fact]
    public void Append_ZeroOnFullPacket_DoesNotGrow()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 64);
        for (int i = 0; i < 4; i++)
        {
            packet.Add(Entry(i));
        }

        long allocations = allocator.TotalAllocationCount;

        Assert.True(packet.Append(0).IsEmpty);

        Assert.Equal(4, packet.Count);
        Assert.Equal(4, packet.Capacity);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
        AssertEntries(packet, 0, 1, 2, 3);
    }

    [Fact]
    public void Append_PastMaxCapacity_ThrowsBeforeGrowing()
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, 4, 10, "Hud");
        packet.Add(Entry(0));
        packet.Add(Entry(1));
        packet.Add(Entry(2));

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => packet.Append(8));

        AssertFullMessage(e, "Hud", 11, 10);
        Assert.Equal(3, packet.Count);
        Assert.Equal(4, packet.Capacity);
        Assert.Equal(1, allocator.TotalAllocationCount);
        AssertEntries(packet, 0, 1, 2);
    }

    [Fact]
    public void Append_IntMaxValue_ThrowsFull()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 10, "Hud");
        packet.Add(Entry(0));

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => packet.Append(int.MaxValue));

        AssertFullMessage(e, "Hud", 2_147_483_648, 10);
        Assert.Equal(1, packet.Count);
        Assert.Equal(4, packet.Capacity);
    }

    [Fact]
    public void AddRetained_KeepsDraws()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 1024);
        using RetainedBatch2D first = NewBatch();
        using RetainedBatch2D second = NewBatch();
        packet.Add(Entry(0));
        packet.AddRetained(first, Draw(0));
        Span<Sprite2D> appended = packet.Append(2);
        packet.AddRetained(second, Draw(1));
        packet.AddRetained(first, Draw(2));

        // The sprites haven't moved: the span still writes into the packet.
        (appended[0], appended[1]) = (Entry(1), Entry(2));
        AssertEntries(packet, 0, 1, 2);
        Assert.Equal([new(first, Draw(0), 1), new(second, Draw(1), 3), new(first, Draw(2), 3)], packet.Retained.ToArray());

        // Past the room for 16 and for 32, with a sprite before each.
        List<RetainedEntry> expected = [.. packet.Retained];
        for (int i = 3; i < 40; i++)
        {
            packet.Add(Entry(i));
            packet.AddRetained(i % 2 == 0 ? first : second, Draw(i));
            expected.Add(new RetainedEntry(i % 2 == 0 ? first : second, Draw(i), i + 1));
        }

        Assert.Equal((40, 40), (packet.Count, packet.RetainedCount));
        Assert.Equal(expected, packet.Retained.ToArray());

        // Cleared, it starts again.
        packet.Clear();
        Assert.Equal((0, 0), (packet.Count, packet.RetainedCount));
        packet.AddRetained(second, Draw(9));
        Assert.Equal([new(second, Draw(9), 0)], packet.Retained.ToArray());
    }

    [Fact]
    public void AddRetained_MakesRoomFor16AndDoublesIt()
    {
        using RetainedBatch2D batch = NewBatch();
        using FramePacket2D packet = NewPacket(NewTracking(), 1, 1024);

        Assert.Equal([1, 17, 33, 65], AllocatingCalls());

        // Clear keeps the room.
        packet.Clear();
        Assert.Empty(AllocatingCalls());

        // Which of 100 calls in a row allocate managed memory, counted from 1.
        List<int> AllocatingCalls()
        {
            List<int> calls = [];
            RetainedDraw2D draw = Draw(1);
            for (int call = 1; call <= 100; call++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                packet.AddRetained(batch, draw);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (allocated > 0)
                {
                    calls.Add(call);
                }
            }

            return calls;
        }
    }

    // Five of six entries, three of them sprites: one more of any kind fits, and then none of any kind. With room for six
    // sprites from the start, only the retained draws can fill the packet; with room for two, the sprites grow it.
    [Theory]
    [InlineData("Add", 6)]
    [InlineData("Add", 2)]
    [InlineData("Append", 6)]
    [InlineData("Append", 2)]
    [InlineData("AddRetained", 6)]
    [InlineData("AddRetained", 2)]
    public void Capacity_CountsBoth(string last, int initialCapacity)
    {
        TrackingAllocator allocator = NewTracking();
        using FramePacket2D packet = NewPacket(allocator, initialCapacity, 6, "Hud");
        using RetainedBatch2D batch = NewBatch();
        packet.Add(Entry(0));
        packet.AddRetained(batch, Draw(0));
        packet.Add(Entry(1));
        packet.Add(Entry(2));
        packet.AddRetained(batch, Draw(1));
        AssertFullMessage(Assert.Throws<InvalidOperationException>(() => packet.Append(2)), "Hud", 7, 6);
        int capacity = packet.Capacity;

        switch (last)
        {
            case "Add":
                packet.Add(Entry(3));
                break;
            case "Append":
                packet.Append(1)[0] = Entry(3);
                break;
            default:
                packet.AddRetained(batch, Draw(2));
                break;
        }

        bool isDraw = last == "AddRetained";
        Assert.Equal((isDraw ? 3 : 4, isDraw ? 3 : 2), (packet.Count, packet.RetainedCount));
        ulong version = packet.Version;
        long allocations = allocator.TotalAllocationCount;
        foreach (Action add in (Action[])[() => packet.Add(Entry(9)), () => packet.Append(1), () => packet.AddRetained(batch, Draw(9))])
        {
            AssertFullMessage(Assert.Throws<InvalidOperationException>(add), "Hud", 7, 6);
        }

        Assert.True(packet.Append(0).IsEmpty);
        Assert.Equal((version + 1, allocations, capacity), (packet.Version, allocator.TotalAllocationCount, packet.Capacity));
        AssertEntries(packet, isDraw ? [0, 1, 2] : [0, 1, 2, 3]);
        RetainedEntry[] draws = [new(batch, Draw(0), 1), new(batch, Draw(1), 3), new(batch, Draw(2), 3)];
        Assert.Equal(isDraw ? draws : draws[..2], packet.Retained.ToArray());
    }

    [Fact]
    public void AddRetained_Refused_ChangesNothing()
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 64);
        using RetainedBatch2D batch = NewBatch();
        RetainedBatch2D disposed = NewBatch();
        disposed.Dispose();
        packet.Add(Entry(0));
        packet.AddRetained(batch, Draw(0));
        ulong version = packet.Version;

        Assert.Throws<ArgumentNullException>("batch", () => packet.AddRetained(null!, Draw(1)));
        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => packet.AddRetained(disposed, Draw(1)));
        Assert.Equal(typeof(RetainedBatch2D).FullName, e.ObjectName);

        // Another thread's batch: its thread is checked before its disposal, as in its own members.
        RetainedBatch2D? foreign = null;
        Assert.Null(RunOnOtherThread(() =>
        {
            foreign = NewBatch();
            foreign.Dispose();
        }));
        Assert.Equal("FramePacket2D.AddRetained", Assert.Throws<WrongThreadException>(() => packet.AddRetained(foreign!, Draw(1))).ApiName);

        Assert.Equal((version, 1, 1), (packet.Version, packet.Count, packet.RetainedCount));
        Assert.Equal([new(batch, Draw(0), 1)], packet.Retained.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearAndDispose_LetGoOfTheBatches(bool dispose)
    {
        using FramePacket2D packet = NewPacket(NewTracking(), 4, 64);
        WeakReference[] batches = AddBatches(packet, 20);
        GC.Collect();
        Assert.All(batches, batch => Assert.True(batch.IsAlive));

        if (dispose)
        {
            packet.Dispose();
        }
        else
        {
            packet.Clear();
        }

        for (int i = 0; i < 20 && Array.Exists(batches, batch => batch.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.All(batches, batch => Assert.False(batch.IsAlive));
        GC.KeepAlive(packet);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference[] AddBatches(FramePacket2D packet, int count)
        {
            var added = new WeakReference[count];
            for (int i = 0; i < count; i++)
            {
                RetainedBatch2D batch = NewBatch();
                packet.AddRetained(batch, Draw(i));
                batch.Dispose();
                added[i] = new WeakReference(batch);
            }

            return added;
        }
    }

    [Fact]
    public void Add_OwnEntryWhenFull_AddsACopy()
    {
        // The poisoning allocator overwrites every block it frees, so reading the argument after growth would see it.
        PoisoningAllocator allocator = new();
        using FramePacket2D packet = NewPacket(allocator, 2, 8);
        packet.Add(Entry(1));
        packet.Add(Entry(2));

        packet.Add(in packet.Sprites[0]);

        Assert.Equal(4, packet.Capacity);
        AssertEntries(packet, 1, 2, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Growth_AllocatorFails_PacketUnchanged(bool byAppend)
    {
        // Poisoning: had the old block been freed before the failed allocation, the entries would read as garbage.
        PoisoningAllocator allocator = new();
        using FramePacket2D packet = NewPacket(allocator, 2, 64);
        packet.Add(Entry(1));
        packet.Add(Entry(2));
        allocator.FailNext = true;

        Assert.Throws<InsufficientMemoryException>(() =>
        {
            if (byAppend)
            {
                _ = packet.Append(5).Length;
            }
            else
            {
                packet.Add(Entry(3));
            }
        });

        Assert.Equal(2, packet.Count);
        Assert.Equal(2, packet.Capacity);
        AssertEntries(packet, 1, 2);

        // The next growth succeeds and keeps the entries.
        packet.Add(Entry(3));
        Assert.Equal(4, packet.Capacity);
        AssertEntries(packet, 1, 2, 3);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThread_Throw(string member)
    {
        TrackingAllocator allocator = NewTracking();
        using (FramePacket2D packet = NewPacket(allocator, 4, 16))
        {
            packet.Add(Entry(1));

            Exception? failure = RunOnOtherThread(() => Call(packet, member));

            WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
            Assert.Equal($"FramePacket2D.{member.Split('(')[0]}", e.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, e.ExpectedThreadId);

            // Nothing changed, Dispose included: the packet is still usable on its own thread.
            Assert.Equal(1, packet.Count);
            AssertEntries(packet, 1);
            Assert.Equal(1, allocator.LiveAllocationCount);
        }

        allocator.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_OtherThreadAfterDispose_ThrowWrongThread(string member)
    {
        FramePacket2D packet = NewPacket(NewTracking(), 4, 16);
        packet.Dispose();

        Exception? failure = RunOnOtherThread(() => Call(packet, member));

        WrongThreadException e = Assert.IsType<WrongThreadException>(failure);
        Assert.Equal($"FramePacket2D.{member.Split('(')[0]}", e.ApiName);
    }

    [Theory]
    [MemberData(nameof(MembersButDispose))]
    public void Members_AfterDispose_Throw(string member)
    {
        FramePacket2D packet = NewPacket(NewTracking(), 4, 16);
        packet.Add(Entry(1));
        packet.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Call(packet, member));

        Assert.Equal(typeof(FramePacket2D).FullName, e.ObjectName);
    }

    [Fact]
    public void Dispose_Twice_FreesOnce()
    {
        TrackingAllocator tracking = NewTracking();
        CountingAllocator allocator = new(tracking);
        FramePacket2D packet = NewPacket(allocator, 4, 64);
        for (int i = 0; i < 10; i++)
        {
            packet.Add(Entry(i));
        }

        int freesBefore = allocator.FreeCalls;
        packet.Dispose();
        Assert.Equal(0, tracking.LiveAllocationCount);
        packet.Dispose();

        Assert.Equal(freesBefore + 1, allocator.FreeCalls);
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void NullAllocator_FreesOwnMemory()
    {
        // The internal constructor's default allocator stands in for the packet's own HeapAllocator, so the test can
        // see the memory; the public constructor's choice of HeapAllocator is pinned by
        // Constructor_DefaultOptions_StartsAtDefaultCapacity.
        TrackingAllocator own = NewTracking();
        FramePacket2D packet = new(new FramePacket2DOptions { InitialCapacity = 4, MaxCapacity = 64 }, own);
        for (int i = 0; i < 20; i++)
        {
            packet.Add(Entry(i));
        }

        Assert.Same(own, packet.Allocator);
        Assert.Equal(1, own.LiveAllocationCount);
        Assert.Equal(32 * Unsafe.SizeOf<Sprite2D>(), own.LiveBytes);

        packet.Dispose();

        own.ThrowIfLeaks();
    }

    [Fact]
    public void GivenAllocator_IsUsedInsteadOfTheDefault()
    {
        TrackingAllocator given = NewTracking();
        TrackingAllocator fallback = NewTracking();
        FramePacket2D packet = new(new FramePacket2DOptions { Allocator = given, InitialCapacity = 4, MaxCapacity = 64 }, fallback);
        for (int i = 0; i < 20; i++)
        {
            packet.Add(Entry(i));
        }

        Assert.Same(given, packet.Allocator);
        Assert.Equal(1, given.LiveAllocationCount);
        packet.Dispose();

        given.ThrowIfLeaks();
        Assert.Equal(0, fallback.TotalAllocationCount);
    }

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        // Warm-up on another packet: every measured call, growth included, once.
        using (FramePacket2D warm = new(new FramePacket2DOptions { InitialCapacity = 1, MaxCapacity = 4096 }))
        {
            _ = Exercise(warm, 3);
        }

        // Starts at 1 entry, so the window also grows it ten times (to 1,024) through Add and Append.
        using FramePacket2D packet = new(new FramePacket2DOptions { InitialCapacity = 1, MaxCapacity = 4096 });
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(packet, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1024, packet.Capacity);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Dispose_DoesNotAllocate()
    {
        // Warm-up: a first packet disposed outside the window, then a second, grown one disposed inside it.
        FramePacket2D warm = new(new FramePacket2DOptions { InitialCapacity = 1, MaxCapacity = 64 });
        warm.Add(Entry(1));
        warm.Add(Entry(2));
        warm.Dispose();
        FramePacket2D packet = new(new FramePacket2DOptions { InitialCapacity = 1, MaxCapacity = 64 });
        packet.Add(Entry(1));
        packet.Add(Entry(2));
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        packet.Dispose();
        packet.Dispose();

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Throws<ObjectDisposedException>(() => packet.Count);
    }

    // One frame per round: Clear, then a growing number of entries through Add and Append, then every read.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(FramePacket2D packet, int rounds)
    {
        long checksum = 0;
        for (int frame = 1; frame <= rounds; frame++)
        {
            packet.Clear();
            int added = frame / 2;
            for (int i = 0; i < added; i++)
            {
                Sprite2D sprite = default;
                sprite.PickId = (ulong)(frame + i);
                packet.Add(sprite);
            }

            Span<Sprite2D> appended = packet.Append(frame - added);
            for (int i = 0; i < appended.Length; i++)
            {
                appended[i].PickId = (ulong)i;
            }

            foreach (ref readonly Sprite2D sprite in packet.Sprites)
            {
                checksum += (long)sprite.PickId;
            }

            checksum += packet.Count + packet.Capacity + packet.Name.Length;
        }

        return checksum;
    }

    private static void Call(FramePacket2D packet, string member)
    {
        switch (member)
        {
            case "Name":
                _ = packet.Name;
                break;
            case "Count":
                _ = packet.Count;
                break;
            case "RetainedCount":
                _ = packet.RetainedCount;
                break;
            case "Capacity":
                _ = packet.Capacity;
                break;
            case "Sprites":
                _ = packet.Sprites.Length;
                break;
            case "Clear":
                packet.Clear();
                break;
            case "Add":
                packet.Add(Entry(7));
                break;
            case "Append":
                _ = packet.Append(1).Length;
                break;
            case "Append(-1)":
                _ = packet.Append(-1).Length;
                break;
            case "AddRetained":
                using (RetainedBatch2D batch = NewBatch())
                {
                    packet.AddRetained(batch, Draw(7));
                }

                break;
            case "AddRetained(null)":
                packet.AddRetained(null!, Draw(7));
                break;
            case "Dispose":
                packet.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Not a FramePacket2D member.");
        }
    }

    // Runs action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return failure;
    }

    private static TrackingAllocator NewTracking() => new(new HeapAllocator(), "Packet");

    private static FramePacket2D NewPacket(INativeAllocator allocator, int initialCapacity, int maxCapacity, string name = "Packet")
        => new(new FramePacket2DOptions
        {
            Allocator = allocator,
            InitialCapacity = initialCapacity,
            MaxCapacity = maxCapacity,
            Name = name,
        });

    private static RetainedBatch2D NewBatch() => new(new RetainedBatch2DOptions { Capacity = 1 }, new HeapAllocator());

    // As Entry: every field differs from default.
    private static RetainedDraw2D Draw(int id) => new()
    {
        Texture = Unsafe.BitCast<ulong, TextureViewHandle>((ulong)id + 1),
        Transform = Matrix3x2.CreateTranslation(id, id + 0.5f),
        Layer = new RenderLayer((id % 63) + 1),
        Order = (short)(id + 1),
        Color = 0xFF000000u | (uint)id,
        Material = new MaterialHandle((ushort)(id + 1), 1),
        PickId = (ulong)id + 1,
    };

    // A distinct, non-default entry per id: every field that the packet copies differs from default.
    private static Sprite2D Entry(int id)
    {
        Sprite2D sprite = default;
        sprite.PickId = (ulong)id;
        sprite.Color = 0xFF000000u | (uint)id;
        sprite.Order = (short)(id + 1);
        sprite.Quad = new Rect2D(id, -id, 1f, 2f);
        sprite.Transform = Matrix3x2.CreateTranslation(id, id + 0.5f);
        return sprite;
    }

    private static void AssertEntries(FramePacket2D packet, params int[] ids)
    {
        ReadOnlySpan<Sprite2D> sprites = packet.Sprites;
        Assert.Equal(ids.Length, sprites.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.Equal(Entry(ids[i]), sprites[i]);
        }
    }

    private static void AssertFullMessage(InvalidOperationException e, string name, long needed, int maxCapacity)
    {
        Assert.Contains($"'{name}'", e.Message, StringComparison.Ordinal);
        Assert.Contains("FramePacket2DOptions.MaxCapacity", e.Message, StringComparison.Ordinal);
        Assert.Contains($"{needed}", e.Message, StringComparison.Ordinal);
        Assert.Contains($"{maxCapacity}", e.Message, StringComparison.Ordinal);
    }

    // Counts Free calls, null pointers included, so a second free of a nulled pointer still shows.
    private sealed unsafe class CountingAllocator(INativeAllocator inner) : INativeAllocator
    {
        public int FreeCalls { get; private set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
            => inner.Allocate(byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory)
        {
            FreeCalls++;
            inner.Free(memory);
        }
    }

    // Fills every block with 0xA5 bytes before freeing it, so a read of freed entries sees garbage. FailNext makes the
    // next Allocate throw InsufficientMemoryException, an OutOfMemoryException as INativeAllocator documents for a
    // failed allocation (CA2201 reserves OutOfMemoryException itself for the runtime).
    private sealed unsafe class PoisoningAllocator : INativeAllocator
    {
        private readonly HeapAllocator _inner = new();
        private readonly Dictionary<nint, nuint> _sizes = [];

        public bool FailNext { get; set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InsufficientMemoryException("Injected by the test.");
            }

            void* memory = _inner.Allocate(byteCount, alignment);
            _sizes.Add((nint)memory, byteCount);
            return memory;
        }

        public void Free(void* memory)
        {
            if (memory == null)
            {
                return;
            }

            Assert.True(_sizes.Remove((nint)memory, out nuint byteCount));

            // Sound: memory is a live block of byteCount bytes from this allocator.
            new Span<byte>(memory, checked((int)byteCount)).Fill(0xA5);
            _inner.Free(memory);
        }
    }
}
