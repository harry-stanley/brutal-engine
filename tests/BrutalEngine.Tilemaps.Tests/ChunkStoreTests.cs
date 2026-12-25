using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.Tilemaps.Internal;
using CsCheck;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The cells of a layer in their sparse chunks (docs/design/tilemaps.md section 3).</summary>
public sealed class ChunkStoreTests : IDisposable
{
    private const string Layer = "a\nb";

    private readonly StoreAllocator _memory = new();

    // With room for what the allocation test keeps, so that its own list doesn't grow there.
    private readonly TrackingAllocator _allocator;

    public ChunkStoreTests() => _allocator = new TrackingAllocator(_memory, "chunks", initialCapacity: 4_096);

    public void Dispose() => _allocator.ThrowIfLeaks();

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void Cells_ReadBack(int size)
    {
        // Columns and rows on both sides of chunk borders, around 0 and at both ends of the range of cells. They are in 8 chunks.
        int[] lines =
        [
            -1_048_576, -1_048_577 + size, -1_048_576 + size, -size - 1, -size, -1,
            0, size - 1, size, 1_048_575 - size, 1_048_576 - size, 1_048_575,
        ];
        using ChunkStore store = Make(size);
        for (int i = 0; i < lines.Length * lines.Length; i++)
        {
            store.Set(new TileCoord(lines[i % lines.Length], lines[i / lines.Length]), uint.MaxValue - (uint)i);
        }

        Assert.Equal(8 * 8, store.Count);
        for (int i = 0; i < lines.Length * lines.Length; i++)
        {
            Assert.Equal(uint.MaxValue - (uint)i, store.Get(new TileCoord(lines[i % lines.Length], lines[i / lines.Length])));
        }

        // The other cells of chunk (0, 0) are empty, and so are chunks that aren't stored.
        for (int i = 0; i < size * size; i++)
        {
            TileCoord cell = new(i % size, i / size);
            if (!lines.Contains(cell.X) || !lines.Contains(cell.Y))
            {
                Assert.Equal(0u, store.Get(cell));
            }
        }

        Assert.Equal(0u, store.Get(new TileCoord(2 * size, 0)));
        Assert.Equal(0u, store.Get(new TileCoord(0, (-2 * size) - 1)));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void EveryCellOfAChunk_HasItsOwnValue(int size)
    {
        // The four chunks around the corner at 0.
        using ChunkStore store = Make(size);
        for (int y = -size; y < size; y++)
        {
            for (int x = -size; x < size; x++)
            {
                store.Set(new TileCoord(x, y), Value(x, y));
            }
        }

        Assert.Equal([new(-1, -1), new(0, -1), new(-1, 0), new(0, 0)], Chunks(store));
        for (int y = -size; y < size; y++)
        {
            for (int x = -size; x < size; x++)
            {
                Assert.Equal(Value(x, y), store.Get(new TileCoord(x, y)));
            }
        }

        static uint Value(int x, int y) => (uint)(((y + 100) * 1_000) + x + 100);
    }

    [Fact]
    public void ChunksAlikeInTheirLowBits_AreDifferent()
    {
        // Columns and rows of chunks that are all 1 in their low 8 bits, six of them in their low 16 bits, and three in their low
        // 27 bits: the store takes cells far outside a layer's range too.
        int[] lines = [1, 257, 65_537, -255, -65_535, -131_071, 134_217_729, -134_217_727];
        TileCoord[] chunks = [.. lines.SelectMany(_ => lines, static (y, x) => new TileCoord(x, y))];
        using ChunkStore store = Make(8);
        for (int i = 0; i < chunks.Length; i++)
        {
            store.Set(new TileCoord(chunks[i].X * 8, chunks[i].Y * 8), (uint)i + 1);
        }

        Assert.Equal(chunks, Chunks(store));
        for (int i = 0; i < chunks.Length; i++)
        {
            Assert.Equal((uint)i + 1, store.Get(new TileCoord(chunks[i].X * 8, chunks[i].Y * 8)));
        }
    }

    [Fact]
    public void EmptyWrites_AllocateNothing()
    {
        using ChunkStore store = Make(8);
        store.Set(new TileCoord(3, -4), 0);
        Assert.Equal(0u, store.Get(new TileCoord(3, -4)));
        Assert.Equal((0, 0), (_memory.Calls, store.Count));

        // Next to a stored chunk, and in it.
        store.Set(new TileCoord(0, 0), 7);
        int calls = _memory.Calls;
        store.Set(new TileCoord(8, 0), 0);
        store.Set(new TileCoord(0, -1), 0);
        store.Set(new TileCoord(1, 0), 0);
        Assert.Equal(7u, store.Get(new TileCoord(0, 0)));

        // A chunk stays when its last tile goes, and is used again.
        store.Set(new TileCoord(0, 0), 0);
        Assert.Equal(0u, store.Get(new TileCoord(0, 0)));
        store.Set(new TileCoord(7, 7), 5);
        Assert.Equal(5u, store.Get(new TileCoord(7, 7)));
        Assert.Equal((calls, 1), (_memory.Calls, store.Count));
    }

    [Theory]
    [InlineData(8, 1, 16)]
    [InlineData(64, 16, 16)]
    [InlineData(16, 17, 32)]
    [InlineData(8, 32, 32)]
    [InlineData(32, 33, 64)]
    [InlineData(8, 1_000, 1_024)]
    public void Memory_IsTheChunksAndTheirIndex(int size, int chunks, int room)
    {
        using ChunkStore store = Make(size);
        Fill(store, size, chunks);

        // 4 bytes for each cell. For each chunk there is room for, 16 in the list and two entries of 4 in the table.
        Assert.Equal(((long)chunks * size * size * 4) + (room * (16 + 8)), _allocator.LiveBytes);
        Assert.Equal(chunks + 2, _allocator.LiveAllocationCount);
        Assert.Equal(0, _memory.OtherAlignments);
        AssertFilled(store, size, chunks);
    }

    // The first chunk needs a block, a list and a table, and so does each that finds the list full. Another one needs a block.
    [Theory]
    [InlineData(0, 1, 3)]
    [InlineData(0, 2, 3)]
    [InlineData(0, 3, 3)]
    [InlineData(1, 1, 1)]
    [InlineData(16, 1, 3)]
    [InlineData(16, 2, 3)]
    [InlineData(16, 3, 3)]
    [InlineData(512, 1, 3)]
    [InlineData(512, 2, 3)]
    [InlineData(512, 3, 3)]
    public void FailedAllocation_ChangesNothing(int chunks, int failing, int needed)
    {
        // An allocator's own exception too, not only the one that the contract names.
        foreach (Exception failure in (Exception[])[new InsufficientMemoryException(), new NotSupportedException()])
        {
            using ChunkStore store = Make(16);
            Fill(store, 16, chunks);
            (int, long) memory = (_allocator.LiveAllocationCount, _allocator.LiveBytes);
            TileRect extent = store.Extent;
            TileCoord cell = new(-1, 5);

            _memory.FailAt(failing, failure);
            Assert.Same(failure, Record.Exception(() => store.Set(cell, 99)));

            Assert.Equal(memory, (_allocator.LiveAllocationCount, _allocator.LiveBytes));
            Assert.Equal((chunks, extent), (store.Count, store.Extent));
            Assert.Equal(0u, store.Get(cell));
            AssertFilled(store, 16, chunks);

            int calls = _memory.Calls;
            store.Set(cell, 99);
            Assert.Equal((needed, chunks + 1), (_memory.Calls - calls, store.Count));
            Assert.Equal(99u, store.Get(cell));
            AssertFilled(store, 16, chunks);
        }
    }

    [Fact]
    public void TheMostChunks_OneMoreThrows()
    {
        using ChunkStore store = Make(8);
        Fill(store, 8, 262_144);
        Assert.Equal(262_144, store.Count);
        AssertFilled(store, 8, 262_144);

        // The limit comes before the allocator, which would fail. The message is the same in every culture.
        int calls = _memory.Calls;
        TileCoord more = new(-9, 4_096);
        _memory.FailAt(1, new InsufficientMemoryException());
        InvalidOperationException thrown = ThrowsInAnotherCulture<InvalidOperationException>(() => store.Set(more, 1));
        Assert.Equal("layer 'a\\u000Ab': the cell (-9, 4096) needs another chunk, and the layer has 262144, the most it can have", thrown.Message);
        Assert.Equal((calls, 262_144, 0u), (_memory.Calls, store.Count, store.Get(more)));

        // Everything that needs no chunk still works.
        store.Set(more, 0);
        store.Set(new TileCoord(7, 7), 8);
        Assert.Equal(8u, store.Get(new TileCoord(7, 7)));
        AssertFilled(store, 8, 262_144);
    }

    [Fact]
    public void RandomWrites_MatchModel()
    {
        // Writes to the corner cells of 49 x 49 chunks, a quarter of them empty, so that cells and chunks come up again.
        Gen<(int Column, int Row, int Corner, uint Value)[]> writes =
            Gen.Select(Gen.Int[-24, 24], Gen.Int[-24, 24], Gen.Int[0, 3], Gen.UInt[0, 3]).Array[4_000];
        Gen.Select(Gen.Int[3, 6], writes).Sample(
            (shift, all) =>
            {
                int size = 1 << shift;
                Dictionary<TileCoord, uint> cells = [];
                List<TileCoord> chunks = [];
                HashSet<TileCoord> stored = [];
                using ChunkStore store = Make(size);
                foreach ((int column, int row, int corner, uint value) in all)
                {
                    TileCoord cell = Corner(column, row, corner, size);
                    Assert.Equal(cells.GetValueOrDefault(cell), store.Get(cell));
                    store.Set(cell, value);
                    cells[cell] = value;
                    if (value != 0 && stored.Add(new TileCoord(column, row)))
                    {
                        chunks.Add(new TileCoord(column, row));
                    }
                }

                // The table has grown from room for 16 chunks to room for 1,024 or more, six times.
                Assert.InRange(chunks.Count, 513, 49 * 49);
                Assert.Equal(chunks, Chunks(store));
                for (int i = 0; i < 49 * 49 * 4; i++)
                {
                    TileCoord cell = Corner((i / 4 % 49) - 24, (i / 4 / 49) - 24, i % 4, size);
                    Assert.Equal(cells.GetValueOrDefault(cell), store.Get(cell));
                }
            },
            iter: 20,
            threads: 1);

        static TileCoord Corner(int column, int row, int corner, int size) =>
            new((column * size) + ((corner & 1) * (size - 1)), (row * size) + ((corner >> 1) * (size - 1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1_000)]
    public void Dispose_FreesEverything(int chunks)
    {
        ChunkStore store = Make(8);
        Fill(store, 8, chunks);

        // Twice, and the second time there is nothing to free.
        for (int i = 0; i < 2; i++)
        {
            store.Dispose();
            _allocator.ThrowIfLeaks();
            Assert.Equal((0, 0u, default(TileRect)), (store.Count, store.Get(new TileCoord(0, 0)), store.Extent));
        }

        // As a new store, which doesn't remember where the old chunks were.
        store.Set(new TileCoord(800, 800), 1);
        Assert.Equal(new TileRect(800, 800, 8, 8), store.Extent);
        Fill(store, 8, 17);
        AssertFilled(store, 8, 17);
        store.Dispose();
    }

    [Fact]
    public unsafe void Rounds_DoNotAllocate()
    {
        // The tracking allocator's first block of a process costs it 24 managed bytes. The store has no warm-up: its first call is
        // measured too. Every round stores a chunk.
        _allocator.Free(_allocator.Allocate(64, 64));
        using ChunkStore store = Make(8);
        long before = GC.GetAllocatedBytesForCurrentThread();
        uint sum = Exercise(store, 1_000);
        (int count, TileCoord last) = (store.Count, store.GetChunk(999));
        store.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal((1_000, new TileCoord(999, -125), 1_000u * 5), (count, last, sum));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint Exercise(ChunkStore store, int rounds)
    {
        uint sum = 0;
        for (int i = 0; i < rounds; i++)
        {
            sum += store.Get(new TileCoord(i * 8, -i));
            store.Set(new TileCoord(i * 8, -i), 2);
            store.Set(new TileCoord((i * 8) + 1, -i), 3);
            sum += store.Get(new TileCoord(i * 8, -i)) + store.Get(new TileCoord((i * 8) + 1, -i));
        }

        return sum;
    }

    private ChunkStore Make(int size) => new(_allocator, size, Layer);

    // One cell in each of so many chunks, in rows of 512 from chunk (0, 0) on, each with a value of its own.
    private static void Fill(ChunkStore store, int size, int chunks)
    {
        for (int i = 0; i < chunks; i++)
        {
            store.Set(new TileCoord(i % 512 * size, i / 512 * size), (uint)i + 1);
        }
    }

    private static void AssertFilled(ChunkStore store, int size, int chunks)
    {
        for (int i = 0; i < chunks; i++)
        {
            uint value = store.Get(new TileCoord(i % 512 * size, i / 512 * size));
            if (value != i + 1)
            {
                Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"chunk {i} of {chunks} has {value}"));
            }
        }
    }

    private static TileCoord[] Chunks(ChunkStore store) => [.. Enumerable.Range(0, store.Count).Select(store.GetChunk)];

    // A culture that writes numbers its own way: a message must not depend on it.
    private static T ThrowsInAnotherCulture<T>(Action call)
        where T : Exception
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = changed;
            return Assert.Throws<T>(call);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }
}
