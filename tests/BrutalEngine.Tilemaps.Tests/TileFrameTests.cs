using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileFrameTests
{
    private const int Iterations = 1_000;

    [Fact]
    public void Fields_RoundTrip()
    {
        // Distinct values per field, so a swapped pair of positional parameters fails.
        TileFrame frame = new(17, 250);
        (int tile, int durationMs) = frame;

        Assert.Equal(17, frame.Tile);
        Assert.Equal(250, frame.DurationMs);
        Assert.Equal(17, tile);
        Assert.Equal(250, durationMs);
        Assert.Equal(new TileFrame(17, 250), frame);
        Assert.NotEqual(new TileFrame(250, 17), frame);
        Assert.Equal(new TileFrame(17, 99), frame with { DurationMs = 99 });
    }

    [Fact]
    public void Fields_AnyValues_HeldUnchecked()
    {
        // The ranges belong to the tileset that holds the frames, so the value keeps whatever it's given.
        TileFrame frame = new(-1, int.MinValue);

        Assert.Equal(-1, frame.Tile);
        Assert.Equal(int.MinValue, frame.DurationMs);
    }

    [Fact]
    public void Default_IsTileZeroForZeroMs()
    {
        TileFrame frame = default;

        Assert.Equal(0, frame.Tile);
        Assert.Equal(0, frame.DurationMs);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Every member but the generated ToString: the constructor, the getters, Deconstruct, with, equality and
        // hashing. Warmed up first, so first-use runtime work (the equality comparers) stays out of the window.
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
            TileFrame frame = new(i, i + 100);
            TileFrame longer = frame with { DurationMs = i + 200 };
            (int tile, int durationMs) = longer;

            checksum += frame.Tile + frame.DurationMs + tile + durationMs + frame.GetHashCode();
            checksum += (frame == longer ? 1 : 0) + (frame != longer ? 2 : 0) + (frame.Equals(longer) ? 4 : 0);
        }

        return checksum;
    }
}
