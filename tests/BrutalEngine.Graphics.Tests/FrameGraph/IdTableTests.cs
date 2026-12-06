using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics.Internal;
using CsCheck;
using Xunit;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>The planner's open-addressing id table: lookups, growth and backward-shift removal.</summary>
public sealed class IdTableTests
{
    [Fact]
    public void GetOrAdd_NewThenExisting_AddsOnce()
    {
        var table = new IdTable<int>();

        table.GetOrAdd(7, out bool first) = 70;
        ref int again = ref table.GetOrAdd(7, out bool second);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(70, again);
        Assert.Equal(1, table.Count);
    }

    [Fact]
    public void Find_Missing_ReturnsNullRef()
    {
        var table = new IdTable<int>();
        table.GetOrAdd(3, out _) = 1;

        Assert.True(Unsafe.IsNullRef(ref table.Find(4)));
        Assert.Equal(1, table.Find(3));
    }

    [Fact]
    public void GrowPastInitialCapacity_KeepsEveryEntry()
    {
        var table = new IdTable<ulong>();
        for (ulong id = 1; id <= 40; id++)
        {
            table.GetOrAdd(id * 16, out _) = id;
        }

        Assert.Equal(40, table.Count);
        for (ulong id = 1; id <= 40; id++)
        {
            Assert.Equal(id, table.Find(id * 16));
        }
    }

    [Fact]
    public void Remove_MissingOrPresent_ReportsAndShrinks()
    {
        var table = new IdTable<int>();
        table.GetOrAdd(5, out _) = 50;

        Assert.False(table.Remove(6));
        Assert.True(table.Remove(5));
        Assert.False(table.Remove(5));
        Assert.Equal(0, table.Count);
        Assert.True(Unsafe.IsNullRef(ref table.Find(5)));
    }

    [Fact]
    public void Clear_EmptiesTable()
    {
        var table = new IdTable<int>();
        table.GetOrAdd(1, out _) = 1;
        table.GetOrAdd(2, out _) = 2;

        table.Clear();

        Assert.Equal(0, table.Count);
        Assert.True(Unsafe.IsNullRef(ref table.Find(1)));
        Assert.True(Unsafe.IsNullRef(ref table.Find(2)));
    }

    [Fact]
    public void RandomAddsAndRemoves_MatchDictionary()
    {
        // Ids from a small range collide in a 16-slot table, so removals shift runs that wrap and cross homes.
        Gen.Int[0, 1].Select(Gen.Int[1, 48]).Array[1, 300].Sample(
            steps =>
            {
                var table = new IdTable<int>();
                var model = new Dictionary<ulong, int>();
                for (int i = 0; i < steps.Length; i++)
                {
                    (int op, int key) = steps[i];
                    ulong id = (ulong)key;
                    if (op == 0)
                    {
                        table.GetOrAdd(id, out bool added) = i;
                        Assert.Equal(!model.ContainsKey(id), added);
                        model[id] = i;
                    }
                    else
                    {
                        Assert.Equal(model.Remove(id), table.Remove(id));
                    }

                    Assert.Equal(model.Count, table.Count);
                }

                for (ulong id = 1; id <= 48; id++)
                {
                    ref int value = ref table.Find(id);
                    Assert.Equal(model.TryGetValue(id, out int expected), !Unsafe.IsNullRef(ref value));
                    if (model.ContainsKey(id))
                    {
                        Assert.Equal(expected, value);
                    }
                }
            },
            iter: 300);
    }
}
