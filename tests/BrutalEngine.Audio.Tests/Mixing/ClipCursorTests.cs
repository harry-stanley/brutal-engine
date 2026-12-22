using System;
using System.Collections.Generic;
using System.Numerics;
using BrutalEngine.Audio.Mixing;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Where a voice is in its clip: its moves over the loop's joints, and the frames heard around it.</summary>
public sealed class ClipCursorTests
{
    private const ulong One = 1UL << 32;

    // A clip of 5 frames. -1 is silence.
    [Theory]
    [InlineData(0, 0, 0, 0, -1, 0, 1, 2)]
    [InlineData(2, 0, 0, 0, 1, 2, 3, 4)]        // a start inside the clip has the real frame before it
    [InlineData(3, 0, 0, 0, 2, 3, 4, -1)]
    [InlineData(4, 0, 0, 0, 3, 4, -1, -1)]
    [InlineData(2, 2, 1, 0, 1, 2, 3, 4)]        // the loop start in the first pass
    [InlineData(2, 2, 1, 3, 4, 2, 3, 4)]        // and in the repeat
    [InlineData(0, 0, 1, 5, 4, 0, 1, 2)]
    [InlineData(4, 2, 1, 0, 3, 4, 2, 3)]        // over the joint
    [InlineData(4, 2, 1, 3, 3, 4, -1, -1)]      // the last pass
    [InlineData(4, 4, 1, 0, 3, 4, 4, -1)]       // a loop of one frame, once and without end
    [InlineData(4, 4, 1, 1, 4, 4, -1, -1)]
    [InlineData(4, 4, -1, 0, 3, 4, 4, 4)]
    [InlineData(4, 4, -1, 7, 4, 4, 4, 4)]
    public void Neighbours_AreTheFramesHeard(int start, int loopStart, int loops, int moved, int before, int frame, int next, int afterNext)
    {
        ClipCursor cursor = new(5, start, loopStart, loops);
        cursor.Advance(((ulong)moved * One) + 1);

        Assert.Equal((frame, 1u), (cursor.Frame, cursor.Fraction));
        Assert.Equal((before, next, afterNext), cursor.Neighbours);
    }

    // The clip ends when the place reaches its length: exactly there, and not one unit before it. From frame 6 of 10 it is 4
    // frames to that place, and a repeat starts at frame 7.
    [Theory]
    [InlineData((4 * One) - 1, 0, (10 * One) - 1)]
    [InlineData(4 * One, 0, 10 * One)]
    [InlineData((4 * One) + 1, 0, 10 * One)]
    [InlineData((4 * One) - 1, 1, (10 * One) - 1)]
    [InlineData(4 * One, 1, 7 * One)]
    [InlineData((4 * One) + 1, 1, (7 * One) + 1)]
    [InlineData((7 * One) - 1, 1, (10 * One) - 1)]
    [InlineData(7 * One, 1, 10 * One)]
    [InlineData(7 * One, 2, 7 * One)]
    [InlineData(7 * One, -1, 7 * One)]
    public void End_IsExactToOneUnit(ulong distance, int loops, ulong position)
    {
        ClipCursor cursor = new(10, 6, 7, loops);
        Assert.False(cursor.HasEnded);

        cursor.Advance(distance);

        Assert.Equal(position, cursor.Position);
        Assert.Equal(position == 10 * One, cursor.HasEnded);
    }

    [Fact]
    public void Advance_PastTheEnd_StaysThere()
    {
        // The move is longer than all three passes, and leaves no repeat for the next one to use up.
        ClipCursor cursor = new(10, 0, 5, 2);
        cursor.Advance(100 * One);
        cursor.Advance(1);
        cursor.Advance(6 * One);

        Assert.True(cursor.HasEnded);
        Assert.Equal(10 * One, cursor.Position);
    }

    // A voice can be late by any number of frames, at a step of up to 35.
    [Theory]
    [InlineData(1L << 62, (35 * One) + 12_345)]
    [InlineData(1L << 62, 44_739_243)]
    [InlineData(long.MaxValue, One)]
    [InlineData(1_000_003, One + 1)]
    public void Advance_ByALongWay_IsExact(long frames, ulong step)
    {
        ClipCursor cursor = new(300, 20, 100, -1);
        cursor.Advance((UInt128)frames * step);

        // Behind the 280 frames left of the first pass come repeats of 200.
        BigInteger into = ((BigInteger)frames * step) - (280 * (BigInteger)One);
        Assert.Equal((100 * One) + (ulong)(into % (200 * (BigInteger)One)), cursor.Position);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void Advance_ThroughEveryRepeat_Ends(int past, bool ends)
    {
        // The first pass and int.MaxValue repeats, all of one frame.
        ClipCursor cursor = new(1, 0, 0, int.MaxValue);
        cursor.Advance(((UInt128)int.MaxValue + (UInt128)past) * One);

        Assert.Equal(ends, cursor.HasEnded);
    }

    [Fact]
    public void Advance_FollowsTheWrittenOutOrder()
    {
        int joints = 0;
        int ends = 0;

        // A clip of a few frames, its start and loop, and the steps taken: whole frames, or with any fraction.
        Gen.Select(Gen.Int[1, 8], Gen.Int[0, 7], Gen.Int[0, 7], Gen.Int[-1, 4], Gen.ULong[1, 36 * One].Array[30], Gen.Int[0, 8]).Sample(
            (frames, startNumber, loopNumber, loops, steps, shift) =>
            {
                int start = startNumber % frames;
                int loopStart = loopNumber % frames;
                List<int> order = MixerTests.PlayOrder(frames, start, loopStart, loops, 1_200);
                ClipCursor cursor = new(frames, start, loopStart, loops);
                ulong way = 0;
                foreach (ulong number in steps)
                {
                    // Short steps are as likely as long ones, and every fourth one is whole.
                    ulong step = number >> shift;
                    step = number % 4 == 0 ? Math.Max(step / One, 1) * One : step;
                    cursor.Advance(step);
                    way += step;
                    ClipCursor inOneMove = new(frames, start, loopStart, loops);
                    inOneMove.Advance(way);
                    Assert.Equal((cursor.Position, cursor.HasEnded), (inOneMove.Position, inOneMove.HasEnded));

                    int at = (int)(way / One);
                    Assert.Equal(at >= order.Count, cursor.HasEnded);
                    if (cursor.HasEnded)
                    {
                        ends++;
                        return;
                    }

                    (long, long, long) heard = (at == 0 ? start - 1 : order[at - 1], FrameAt(at + 1), FrameAt(at + 2));
                    Assert.Equal((order[at], (uint)way), (cursor.Frame, cursor.Fraction));
                    Assert.Equal(heard, cursor.Neighbours);
                    Assert.Equal(heard, inOneMove.Neighbours);
                    joints += at > 0 && order[at] <= order[at - 1] ? 1 : 0;
                }

                long FrameAt(int at) => at < order.Count ? order[at] : -1;
            },
            iter: 5_000,
            threads: 1);

        Assert.True(joints > 1_000, $"Only {joints} places right behind a joint.");
        Assert.True(ends > 1_000, $"Only {ends} clips ended.");
    }
}
