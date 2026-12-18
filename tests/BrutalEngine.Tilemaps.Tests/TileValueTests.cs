using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileValueTests
{
    private const int Iterations = 1_000;

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Every member but the generated ToString (documented as allocating): constructors, properties, Deconstruct,
        // with, equality, hashing, IsEmpty, Contains, and the transform flags combined and tested. Warmed up first, so
        // first-use runtime work (the equality comparers) stays out of the window.
        _ = Exercise(4);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            TileCoord cell = new(i, -i);
            TileCoord moved = cell with { X = i + 1 };
            (int cx, int cy) = moved;
            TileRect rect = new(-i, -i, i + 2, i + 3);
            TileRect wider = rect with { Width = i + 4 };
            (int rx, int ry, int rw, int rh) = wider;
            var transform = (TileTransform)(i & 7);
            TileTransform flipped = transform | TileTransform.FlipX;

            checksum += cell.X + cell.Y + cx + cy + rx + ry + rw + rh + rect.X + rect.Y + rect.Width + rect.Height;
            checksum += cell.GetHashCode() + rect.GetHashCode();
            checksum += (cell == moved ? 1 : 0) + (cell != moved ? 2 : 0) + (cell.Equals(moved) ? 4 : 0);
            checksum += (rect == wider ? 8 : 0) + (rect != wider ? 16 : 0) + (rect.Equals(wider) ? 32 : 0);
            checksum += (rect.IsEmpty ? 64 : 0) + (rect.Contains(cell) ? 128 : 0) + (wider.Contains(moved) ? 256 : 0);
            checksum += (byte)flipped + ((transform & TileTransform.Diagonal) != 0 ? 512 : 0);
        }

        return checksum;
    }
}
