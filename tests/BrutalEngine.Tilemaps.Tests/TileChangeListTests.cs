using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>Lists of changes to a tile layer (docs/design/tilemaps.md section 4).</summary>
public sealed class TileChangeListTests : IDisposable
{
    // The bytes of a change.
    private const long Size = 12;

    private readonly StoreAllocator _memory = new();
    private readonly TrackingAllocator _allocator;

    public TileChangeListTests() => _allocator = new TrackingAllocator(_memory, "changes", initialCapacity: 16);

    // Every member that isn't private, by the name that a WrongThreadException gives. A wrong argument shows that the thread
    // and the disposal are checked before it.
    public static TheoryData<string> Members => ["Count", "Changes", "Add", "Clear", "Dispose", "Reserve", "Reserve(-1)"];

    public void Dispose() => _allocator.ThrowIfLeaks();

    [Fact]
    public void TileChange_SizeAndEquality()
    {
        TileChange change = new(new TileCoord(3, -4), new TileCell(5, 6));

        Assert.Equal(Size, Unsafe.SizeOf<TileChange>());
        Assert.Equal((new TileCoord(3, -4), new TileCell(5, 6)), (change.Cell, change.Value));
        Assert.Equal(new TileChange(new TileCoord(3, -4), new TileCell(5, 6)), change);
        Assert.NotEqual(change with { Cell = new TileCoord(3, 4) }, change);
        Assert.NotEqual(change with { Value = TileCell.Empty }, change);
    }

    // The last one has more changes than 16 bits can count.
    [Theory]
    [InlineData(1, 64, 1)]
    [InlineData(64, 64, 1)]
    [InlineData(65, 128, 2)]
    [InlineData(1_000, 1_024, 5)]
    [InlineData(70_000, 131_072, 12)]
    public void Add_KeepsOrderThroughGrowth(int changes, int room, int blocks)
    {
        using TileChangeList list = new(_allocator);
        Assert.Equal((0, 0, 0), (list.Count, list.Changes.Length, _memory.Calls));

        Fill(list, changes);

        AssertFilled(list, changes);
        Assert.Equal((room * Size, 1), (_allocator.LiveBytes, _allocator.LiveAllocationCount));
        Assert.Equal((blocks, 0), (_memory.Calls, _memory.OtherAlignments));
    }

    [Fact]
    public void Clear_KeepsTheMemory()
    {
        using TileChangeList list = new(_allocator);
        list.Clear();
        Assert.Equal((0, 0), (list.Count, _memory.Calls));

        Fill(list, 100);
        int calls = _memory.Calls;
        list.Clear();
        Assert.Equal((0, 0), (list.Count, list.Changes.Length));

        // Other changes than before, as many as there is room for.
        for (int i = 0; i < 128; i++)
        {
            list.Add(Change(i + 500).Cell, Change(i + 500).Value);
        }

        Assert.Equal(Enumerable.Range(500, 128).Select(Change), list.Changes.ToArray());
        Assert.Equal((calls, 128 * Size), (_memory.Calls, _allocator.LiveBytes));

        list.Add(default, default);
        Assert.Equal(calls + 1, _memory.Calls);

        // An empty list that grows frees its old memory too.
        list.Clear();
        list.Reserve(257);
        Assert.Equal((512 * Size, 1), (_allocator.LiveBytes, _allocator.LiveAllocationCount));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(64, false)]
    [InlineData(512, false)]
    [InlineData(0, true)]
    [InlineData(64, true)]
    [InlineData(100, true)]
    public void FailedGrowth_ChangesNothing(int changes, bool reserve)
    {
        using TileChangeList list = new(_allocator);
        Fill(list, changes);
        (int, long) memory = (_allocator.LiveAllocationCount, _allocator.LiveBytes);

        // An allocator's own exception too, not only the one that the contract names.
        foreach (Exception failure in (Exception[])[new InsufficientMemoryException(), new NotSupportedException()])
        {
            _memory.FailAt(1, failure);
            Assert.Same(failure, Record.Exception(Grow));

            Assert.Equal(memory, (_allocator.LiveAllocationCount, _allocator.LiveBytes));
            AssertFilled(list, changes);
        }

        // It works when there is memory again.
        int calls = _memory.Calls;
        Grow();
        Assert.Equal((calls + 1, 1), (_memory.Calls, _allocator.LiveAllocationCount));
        AssertFilled(list, reserve ? changes : changes + 1);

        void Grow()
        {
            if (reserve)
            {
                list.Reserve(65);
            }
            else
            {
                list.Add(Change(changes).Cell, Change(changes).Value);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedFree_ChangesNothing(bool reserve)
    {
        FreeThrows allocator = new(_allocator);
        TileChangeList list = new(allocator);
        Fill(list, 64);

        allocator.Throws = true;
        _ = Assert.Throws<NotSupportedException>(() =>
        {
            if (reserve)
            {
                list.Reserve(1);
            }
            else
            {
                list.Add(default, default);
            }
        });
        AssertFilled(list, 64);
        Assert.Equal(1, _allocator.LiveAllocationCount);

        allocator.Throws = false;
        Fill(list, 1_000, 64);
        AssertFilled(list, 1_000);
        list.Dispose();
    }

    // Below the first room, at it, and between two doublings: the room ends at the limit.
    [Theory]
    [InlineData(10)]
    [InlineData(64)]
    [InlineData(100)]
    public void Limit_IsExact(int limit)
    {
        using TileChangeList list = new(_allocator, limit);
        Fill(list, limit);
        AssertFilled(list, limit);
        Assert.Equal(limit * Size, _allocator.LiveBytes);

        // The allocator, which would fail, isn't asked.
        int calls = _memory.Calls;
        _memory.FailAt(1, new InsufficientMemoryException());
        AssertFull(() => list.Add(default, default), $"the list has {limit} changes and can hold {limit}: there is no room for 1 more");
        AssertFull(() => list.Reserve(1), $"the list has {limit} changes and can hold {limit}: there is no room for 1 more");
        AssertFull(() => list.Reserve(int.MaxValue), $"the list has {limit} changes and can hold {limit}: there is no room for 2147483647 more");
        list.Reserve(0);
        Assert.Equal(calls, _memory.Calls);
        AssertFilled(list, limit);

        // Emptied, it takes as many again.
        list.Clear();
        AssertFull(() => list.Reserve(limit + 1), $"the list has 0 changes and can hold {limit}: there is no room for {limit + 1} more");
        list.Reserve(limit);
        Fill(list, limit);
        AssertFilled(list, limit);
        Assert.Equal(calls, _memory.Calls);
    }

    [Fact]
    public void Limit_OfAListInUse()
    {
        // The most changes get as far as the allocator, which refuses the 1.5 GiB here. One more doesn't.
        using TileChangeList list = new(_allocator);
        InsufficientMemoryException failure = new();
        _memory.FailAt(1, failure);
        Assert.Same(failure, Record.Exception(() => list.Reserve(134_217_728)));
        AssertFull(() => list.Reserve(134_217_729), "the list has 0 changes and can hold 134217728: there is no room for 134217729 more");

        // The changes that are there count.
        Fill(list, 1);
        AssertFull(() => list.Reserve(134_217_728), "the list has 1 changes and can hold 134217728: there is no room for 134217728 more");
        AssertFilled(list, 1);
        Assert.Equal((2, 64 * Size), (_memory.Calls, _allocator.LiveBytes));
    }

    [Theory]
    [InlineData(0, 1, 64)]
    [InlineData(0, 64, 64)]
    [InlineData(0, 65, 128)]
    [InlineData(0, 1_000, 1_024)]
    [InlineData(10, 54, 64)]
    [InlineData(10, 55, 128)]
    [InlineData(100, 1_000, 2_048)]
    public void Reserve_MakesRoom(int before, int more, int room)
    {
        using TileChangeList list = new(_allocator);
        Fill(list, before);

        list.Reserve(more);
        AssertFilled(list, before);
        Assert.Equal((room * Size, 1), (_allocator.LiveBytes, _allocator.LiveAllocationCount));

        // Less than there is room for changes nothing.
        int calls = _memory.Calls;
        list.Reserve(more);
        list.Reserve(1);
        list.Reserve(0);
        Fill(list, before + more, before);
        AssertFilled(list, before + more);
        Assert.Equal((calls, room * Size), (_memory.Calls, _allocator.LiveBytes));
    }

    [Fact]
    public void Reserve_NothingOrLess()
    {
        using TileChangeList list = new(_allocator);

        list.Reserve(0);
        Assert.Equal("more", Assert.Throws<ArgumentOutOfRangeException>(() => list.Reserve(-1)).ParamName);
        Assert.Equal("more", Assert.Throws<ArgumentOutOfRangeException>(() => list.Reserve(int.MinValue)).ParamName);

        Assert.Equal((0, 0), (list.Count, _memory.Calls));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000)]
    public void Dispose_FreesTheMemory(int changes)
    {
        TileChangeList list = new(_allocator);
        using TileChangeList other = new(_allocator);
        Fill(list, changes);
        int calls = _memory.Calls;

        // Twice, and the second time there is nothing to free.
        for (int i = 0; i < 2; i++)
        {
            list.Dispose();
            _allocator.ThrowIfLeaks();
        }

        // A list that was never used took nothing, and another one can still use the allocator.
        Assert.Equal((changes == 0 ? 0 : 5, calls), (calls, _memory.Calls));
        Fill(other, 65);
        AssertFilled(other, 65);
    }

    // The allocator has to work until the list is disposed, not longer.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Dispose_Again_LeavesTheAllocatorAlone(int changes)
    {
        FreeThrows allocator = new(_allocator);
        TileChangeList list = new(allocator);
        Fill(list, changes);
        list.Dispose();

        allocator.Throws = true;
        list.Dispose();
    }

    [Fact]
    public void WithoutAnAllocator_TheListHasItsOwn()
    {
        using TileChangeList list = new();
        Fill(list, 1_000);
        AssertFilled(list, 1_000);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Disposed_Members(string member)
    {
        TileChangeList list = new(_allocator);
        Fill(list, 65);
        list.Dispose();
        int calls = _memory.Calls;

        for (int i = 0; i < 2; i++)
        {
            Exception? thrown = Record.Exception(() => Call(list, member));
            if (member == "Dispose")
            {
                Assert.Null(thrown);
            }
            else
            {
                Assert.Equal(typeof(TileChangeList).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);
            }
        }

        Assert.Equal((calls, 0), (_memory.Calls, _allocator.LiveAllocationCount));
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void WrongThread_Throws(string member)
    {
        TileChangeList list = new(_allocator);
        Fill(list, 64);
        AssertWrongThread();
        AssertFilled(list, 64);

        // The thread is checked before the disposal.
        list.Dispose();
        AssertWrongThread();

        void AssertWrongThread()
        {
            WrongThreadException thrown = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(list, member)));
            Assert.Equal("TileChangeList." + member.Split('(')[0], thrown.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, thrown.ExpectedThreadId);
        }
    }

    [Fact]
    public void Members_AreEveryMember()
    {
        // An overload has its name in this list once more.
        string[] declared = [.. typeof(TileChangeList)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(static member => member is PropertyInfo or MethodInfo { IsSpecialName: false, IsPrivate: false })
            .Select(static member => member.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(declared, Members.Select(static row => row.Data).Where(static name => !name.EndsWith(')')).Order(StringComparer.Ordinal));
    }

    [Fact]
    public unsafe void Rounds_DoNotAllocate()
    {
        // The tracking allocator's first block of a process costs it 24 managed bytes. The list has no warm-up: its first
        // changes, the growth in the first round and its end are measured too.
        _allocator.Free(_allocator.Allocate(64, 64));
        TileChangeList list = new(_allocator);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long sum = Exercise(list, 1_000);
        list.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1_000L * (100 + 100 + 99), sum);
        Assert.Equal(1 + 3, _memory.Calls);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(TileChangeList list, int rounds)
    {
        long sum = 0;
        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < 100; i++)
            {
                list.Add(new TileCoord(i, round), default);
            }

            list.Reserve(150);
            sum += list.Count + list.Changes.Length + list.Changes[99].Cell.X;
            list.Clear();
        }

        return sum;
    }

    // A change for each number, most of them to cells that no layer has.
    private static TileChange Change(int i) =>
        new(new TileCoord(i - 5, int.MaxValue - i), new TileCell(i % 256, i % 65_521, (TileTransform)(i % 8)));

    // Adds changes until the list has so many. The first ones are there already.
    private static void Fill(TileChangeList list, int changes, int first = 0)
    {
        for (int i = first; i < changes; i++)
        {
            list.Add(Change(i).Cell, Change(i).Value);
        }
    }

    private static void AssertFilled(TileChangeList list, int changes)
    {
        Assert.Equal(changes, list.Count);
        Assert.Equal(changes, list.Changes.Length);
        for (int i = 0; i < changes; i++)
        {
            if (list.Changes[i] != Change(i))
            {
                Assert.Equal((i, Change(i)), (i, list.Changes[i]));
            }
        }
    }

    private static void AssertFull(Action call, string message) =>
        Assert.Equal("TileChangeList: " + message, Assert.Throws<InvalidOperationException>(call).Message);

    private static void Call(TileChangeList list, string member)
    {
        Action call = member switch
        {
            "Count" => () => _ = list.Count,
            "Changes" => () => _ = list.Changes.Length,
            "Add" => () => list.Add(default, default),
            "Clear" => list.Clear,
            "Dispose" => list.Dispose,
            "Reserve" => () => list.Reserve(1),
            "Reserve(-1)" => () => list.Reserve(-1),
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
        };
        call();
    }

    // Runs an action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        return failure;
    }

    // Frees what it is given and throws then, when it is told to. It throws for null too.
    private sealed unsafe class FreeThrows(INativeAllocator inner) : INativeAllocator
    {
        public bool Throws { get; set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            inner.Allocate(byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory)
        {
            inner.Free(memory);
            if (Throws)
            {
                throw new NotSupportedException();
            }
        }
    }
}
