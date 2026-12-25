using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Rendering2D.Materials.Internal;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class MaterialTableTests
{
    [Fact]
    public void Handles_FindTheirEntries()
    {
        MaterialTable<string> table = new(4096);
        Assert.Equal((0, 64), (table.Count, table.SlotCount));

        MaterialHandle[] handles = [table.Add("a"), table.Add("b"), table.Add("c")];

        Assert.Equal([new MaterialHandle(1, 1), new MaterialHandle(2, 1), new MaterialHandle(3, 1)], handles);
        AssertHolds(table, (handles[0], "a"), (handles[1], "b"), (handles[2], "c"));

        // Removed, the handle is stale, and it can't be removed again.
        Assert.True(table.Remove(handles[1]));
        AssertStale(table, handles[1]);
        AssertHolds(table, (handles[0], "a"), (handles[2], "c"));

        // Also once its slot is used again.
        MaterialHandle again = table.Add("d");
        Assert.Equal(new MaterialHandle(2, 2), again);
        AssertStale(table, handles[1]);
        AssertHolds(table, (handles[0], "a"), (again, "d"), (handles[2], "c"));
    }

    [Fact]
    public void Add_TakesTheSlotFreedLast()
    {
        MaterialTable<string> table = new(4096);
        MaterialHandle[] handles = [.. "abcde".Select(c => table.Add(c.ToString()))];
        foreach (int freed in (int[])[1, 3, 0])
        {
            Assert.True(table.Remove(handles[freed]));
        }

        // Then the ones freed before it, then one never used.
        Assert.Equal(
            [new MaterialHandle(1, 2), new MaterialHandle(4, 2), new MaterialHandle(2, 2), new MaterialHandle(6, 1)],
            Enumerable.Range(0, 4).Select(_ => table.Add("x")));
    }

    [Fact]
    public void Add_ManyFreed_TakesEachSlotOnce()
    {
        // More than 255 free slots, so both bytes of an index count.
        MaterialTable<string> table = new(4096);
        MaterialHandle[] handles = [.. Enumerable.Range(0, 300).Select(_ => table.Add("first"))];
        Assert.All(handles, handle => Assert.True(table.Remove(handle)));

        Assert.Equal(
            Enumerable.Range(1, 300).Select(i => new MaterialHandle((ushort)(301 - i), 2)),
            Enumerable.Range(0, 300).Select(_ => table.Add("second")));
    }

    // In a table of 64 slots with the entry (1:2), whose slot had one before it, and the free slot 2, next used as (2:2).
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    [InlineData(1, 258)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 0)]
    [InlineData(3, 1)]
    [InlineData(63, 0)]
    [InlineData(64, 0)]
    [InlineData(64, 1)]
    [InlineData(65_535, 65_535)]
    public void OtherHandles_FindNothing(int index, int generation)
    {
        MaterialTable<string> table = new(4096);
        _ = table.Remove(table.Add("before"));
        MaterialHandle live = table.Add("live");
        _ = table.Remove(table.Add("freed"));

        AssertStale(table, new MaterialHandle((ushort)index, (ushort)generation));

        AssertHolds(table, (live, "live"));
        Assert.Equal([new MaterialHandle(2, 2), new MaterialHandle(3, 1)], [table.Add("x"), table.Add("y")]);
    }

    [Fact]
    public void Slots_DoubleWhenAllAreUsed()
    {
        MaterialTable<string> table = new(4096);
        List<(MaterialHandle Handle, string Entry)> added = [];
        for (int i = 1; i <= 300; i++)
        {
            string entry = $"{i}";
            added.Add((table.Add(entry), entry));

            // Index 0 isn't used, so the 64th entry needs the second 64 slots.
            Assert.Equal(i < 64 ? 64 : i < 128 ? 128 : i < 256 ? 256 : 512, table.SlotCount);
        }

        AssertHolds(table, [.. added]);
    }

    [Fact]
    public void LastGeneration_RetiresTheSlot()
    {
        MaterialTable<string> table = new(4096, firstGeneration: ushort.MaxValue - 1);
        MaterialHandle other = table.Add("other");
        MaterialHandle first = table.Add("first");
        Assert.True(table.Remove(first));
        MaterialHandle last = table.Add("last");
        Assert.Equal([new MaterialHandle(2, 65_534), new MaterialHandle(2, 65_535)], [first, last]);
        AssertHolds(table, (other, "other"), (last, "last"));

        Assert.True(table.Remove(last));

        // The slot never comes back, also when others are freed and used again.
        AssertStale(table, last);
        MaterialHandle next = table.Add("next");
        Assert.True(table.Remove(other));
        MaterialHandle reused = table.Add("reused");
        MaterialHandle after = table.Add("after");
        Assert.Equal([new MaterialHandle(3, 65_534), new MaterialHandle(1, 65_535), new MaterialHandle(4, 65_534)], [next, reused, after]);
        AssertStale(table, last);
        AssertStale(table, new MaterialHandle(2, 0));
        AssertHolds(table, (next, "next"), (reused, "reused"), (after, "after"));
    }

    [Fact]
    public void Remove_LetsGoOfTheEntry()
    {
        MaterialTable<object> table = new(4096);
        WeakReference entry = AddAndRemove(table);

        for (int i = 0; i < 20 && entry.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(entry.IsAlive);
        GC.KeepAlive(table);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference AddAndRemove(MaterialTable<object> table)
        {
            object entry = new();
            Assert.True(table.Remove(table.Add(entry)));
            return new WeakReference(entry);
        }
    }

    // The entries that fit under the option, or the slots left when each is retired after one use.
    [Theory]
    [InlineData(1, false)]
    [InlineData(63, false)]
    [InlineData(64, false)]
    [InlineData(65_534, false)]
    [InlineData(65_535, false)]
    [InlineData(1, true)]
    [InlineData(65_535, true)]
    public void Limits_ThrowAndChangeNothing(int maxMaterials, bool retired)
    {
        MaterialTable<string> table = new(maxMaterials, retired ? ushort.MaxValue : (ushort)1);
        List<(MaterialHandle Handle, string Entry)> added = [];
        for (int i = 0; i < (retired ? 65_534 : maxMaterials - 1); i++)
        {
            MaterialHandle handle = table.Add("kept");
            if (retired)
            {
                Assert.True(table.Remove(handle));
            }
            else
            {
                added.Add((handle, "kept"));
            }
        }

        // One more fits, whose slot is retired as well.
        MaterialHandle last = table.Add("last");
        Assert.Equal(new MaterialHandle((ushort)(retired ? 65_535 : maxMaterials), retired ? ushort.MaxValue : (ushort)1), last);
        if (retired)
        {
            Assert.True(table.Remove(last));
        }
        else
        {
            added.Add((last, "last"));
        }

        int slots = table.SlotCount;
        for (int i = 0; i < 2; i++)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => table.Add("refused"));
            Assert.Contains(
                retired ? "The material table has no slot left" : $"MaterialSet2DOptions.MaxMaterials allows {maxMaterials} ", e.Message, StringComparison.Ordinal);
        }

        Assert.Equal(slots, table.SlotCount);
        AssertHolds(table, [.. added]);

        // Without the last one there is room for another, in its slot.
        if (!retired)
        {
            Assert.True(table.Remove(last));
            Assert.Equal(new MaterialHandle(last.Index, 2), table.Add("again"));
            Assert.Throws<InvalidOperationException>(() => table.Add("refused"));
        }
    }

    [Fact]
    public void RandomOperations_MatchModel()
    {
        const ulong Seed = 0x2D_0997_7AB1;
        int reused = 0;
        int retired = 0;
        int refused = 0;
        for (uint stream = 0; stream < 200; stream++)
        {
            // Up to 100 entries, so some tables grow, with one to four generations a slot.
            PCG pcg = new(stream, Seed);
            int maxMaterials = 1 + Next(pcg, 100);
            ushort first = (ushort)(ushort.MaxValue - Next(pcg, 4));
            MaterialTable<string> table = new(maxMaterials, first);
            Dictionary<MaterialHandle, string> model = [];

            // The free slots as their next handles, the one freed last on top, and the lowest index never used.
            Stack<MaterialHandle> free = [];
            ushort unused = 1;
            List<MaterialHandle> given = [];
            HashSet<MaterialHandle> distinct = [default];
            for (int step = 0; step < 400; step++)
            {
                string at = $"PCG stream {stream} (seed 0x{Seed:X}), step {step}";
                if (Next(pcg, 5) < 3)
                {
                    if (model.Count == maxMaterials)
                    {
                        Assert.Throws<InvalidOperationException>(() => table.Add("refused"));
                        refused++;
                        continue;
                    }

                    MaterialHandle expected = free.Count > 0 ? free.Pop() : new MaterialHandle(unused++, first);
                    MaterialHandle handle = table.Add(at);
                    Assert.True(expected == handle, $"{at}: {handle}, expected {expected}");
                    Assert.True(distinct.Add(handle), $"{at}: {handle} was given before.");
                    reused += given.Exists(other => other.Index == handle.Index) ? 1 : 0;
                    given.Add(handle);
                    model.Add(handle, at);
                }
                else if (given.Count > 0)
                {
                    // One of all handles so far, so half of them are stale.
                    MaterialHandle handle = given[Next(pcg, given.Count)];
                    bool isLive = model.Remove(handle);
                    Assert.True(isLive == table.Remove(handle), $"{at}: {handle}");
                    retired += isLive && handle.Generation == ushort.MaxValue ? 1 : 0;
                    if (isLive && handle.Generation != ushort.MaxValue)
                    {
                        free.Push(new MaterialHandle(handle.Index, (ushort)(handle.Generation + 1)));
                    }
                }

                Assert.True(model.Count == table.Count, at);
            }

            foreach (MaterialHandle handle in given)
            {
                Assert.Equal(model.TryGetValue(handle, out string? expected), table.TryGet(handle, out string? entry));
                Assert.Same(expected, entry);
            }
        }

        string reach = $"reused {reused}, retired {retired}, refused {refused}";
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(Math.Min(Math.Min(reused, retired), refused) > 1_000, reach);

        static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        // No warm-up: this row's type is no other table's, so its first lookup is measured too.
        MaterialTable<Entry> table = new(4096);
        MaterialHandle removed = table.Add(new Entry());
        Assert.True(table.Remove(removed));
        MaterialHandle live = table.Add(new Entry());
        MaterialHandle[] handles = [live, removed, default, new MaterialHandle(9, 1), new MaterialHandle(900, 1)];

        // And removing an entry and adding it again, as long as there is a slot for it.
        Entry other = new();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        (int found, MaterialHandle last) = Exercise(table, handles, other);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0L, 1_000), (allocated, found));
        Assert.Equal(new MaterialHandle(2, 1_000), last);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Found, MaterialHandle Last) Exercise(MaterialTable<Entry> table, MaterialHandle[] handles, Entry other)
    {
        int found = 0;
        MaterialHandle last = default;
        for (int i = 0; i < 1_000; i++)
        {
            foreach (MaterialHandle handle in handles)
            {
                found += table.TryGet(handle, out _) ? 1 : 0;
            }

            last = table.Add(other);
            found += table.Count - 2;
            _ = table.Remove(last);
        }

        return (found, last);
    }

    // Exactly these entries, by their handles, none of which is the built-in material's.
    private static void AssertHolds(MaterialTable<string> table, params ReadOnlySpan<(MaterialHandle Handle, string Entry)> expected)
    {
        Assert.Equal(expected.Length, table.Count);
        foreach ((MaterialHandle handle, string entry) in expected)
        {
            Assert.False(handle.IsDefault);
            Assert.True(table.TryGet(handle, out string? found), handle.ToString());
            Assert.Same(entry, found);
        }
    }

    private static void AssertStale(MaterialTable<string> table, MaterialHandle handle)
    {
        int count = table.Count;
        Assert.False(table.TryGet(handle, out string? found));
        Assert.Null(found);
        Assert.False(table.Remove(handle));
        Assert.Equal(count, table.Count);
    }

    private sealed class Entry;
}
