using System;
using System.Diagnostics;
using System.Threading;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

public sealed class StreamRingTests : IDisposable
{
    private readonly TrackingAllocator _memory = new(new HeapAllocator(), nameof(StreamRingTests));

    public void Dispose() => _memory.ThrowIfLeaks();

    [Fact]
    public void NewRing_IsWaitingAndEmpty()
    {
        // The allocator hands out memory that isn't 0.
        StreamRing ring = new(new FailingAllocator(_memory));
        float[] destination = [3f, 3f];

        Assert.Equal((StreamState.Waiting, 0), (ring.Look(out int frames), frames));
        Assert.Equal(0, ring.Read(destination));
        Assert.Equal([3f, 3f], destination);
        Assert.Equal(16_384, ring.FreeFrames);
        NativeAllocationInfo block = Assert.Single(_memory.GetLiveAllocations());
        Assert.Equal((128 + (16_384 * 2 * sizeof(float)), 64), ((int)block.ByteCount, (int)block.Alignment));

        // A stream that fails before it has started has no format.
        ring.Publish(0, StreamState.Failed);
        Assert.Equal((StreamState.Failed, 0), (ring.Look(out frames), frames));
        Assert.Equal((0, default(AudioFormat)), (ring.Read(destination), ring.Format));

        ring.Dispose();
        ring.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Frames_ArriveInOrder(int channels)
    {
        // The ring is filled to its last frame and then read down to 100 frames, 20 times, in pieces of changing sizes. So each
        // pass begins at another place of the memory, and pieces of both sides cross its end. Sample i of the stream is i.
        int[] pieces = [4_096, 1, 1_000, 2_777, 900, 3_333, 16_384];
        float[] destination = new float[(16_384 + 1) * channels];
        using StreamRing ring = new(_memory);
        ring.Start(new AudioFormat(44_100, channels));
        Assert.Equal(new AudioFormat(44_100, channels), ring.Format);
        long written = 0;
        long read = 0;
        int cutRooms = 0;
        int cutReads = 0;
        for (int pass = 0, piece = 0; pass < 20; pass++)
        {
            while (written - read < 16_384)
            {
                int asked = pieces[piece++ % pieces.Length];
                int free = 16_384 - (int)(written - read);
                Assert.Equal(free, ring.FreeFrames);
                Span<float> room = ring.Room(asked);
                Assert.Equal(Math.Min(Math.Min(asked, free), 16_384 - (int)(written % 16_384)) * channels, room.Length);
                cutRooms += room.Length < Math.Min(asked, free) * channels ? 1 : 0;
                for (int i = 0; i < room.Length; i++)
                {
                    long sample = (written * channels) + i;
                    room[i] = sample;
                }

                // Nothing is seen before it is published.
                Assert.Equal((StreamState.Running, (int)(written - read)), (ring.Look(out int seen), seen));
                ring.Publish(room.Length / channels, StreamState.Running);
                written += room.Length / channels;
            }

            Assert.True(ring.Room(1).IsEmpty);
            int left = pass == 19 ? 0 : 100;
            while (written - read > left)
            {
                // The last pass asks for more than there is.
                int asked = pieces[piece++ % pieces.Length];
                asked = left == 0 ? asked : (int)Math.Min(asked, written - read - left);
                Array.Fill(destination, -1f);
                int frames = ring.Read(destination.AsSpan(0, asked * channels));
                Assert.Equal((int)Math.Min(asked, written - read), frames);
                int wrong = 0;
                for (int i = 0; i < destination.Length; i++)
                {
                    long sample = (read * channels) + i;
                    float expected = i < frames * channels ? sample : -1f;
                    wrong += destination[i].Equals(expected) ? 0 : 1;
                }

                Assert.Equal(0, wrong);
                cutReads += (read % 16_384) + frames > 16_384 ? 1 : 0;
                read += frames;
            }
        }

        Assert.True(read > 15 * 16_384);
        Assert.True(cutRooms > 5 && cutReads > 5, $"Only {cutRooms} rooms and {cutReads} reads met the end of the memory.");
        Assert.Equal((0, 16_384), (ring.Read(destination), ring.FreeFrames));
    }

    [Fact]
    public void State_FollowsTheFrames()
    {
        // Each cycle takes the state back to Running, says its number and gives one more frame with Ended. Whoever has read the
        // number n can only see the Ended of cycle n or of a later one, and so at least n frames. No frame is written or read,
        // so the writer needs no room.
        using StreamRing ring = new(_memory);
        ring.Start(new AudioFormat(48_000, 1));
        int number = 0;
        Race(
            cycle =>
            {
                ring.Publish(0, StreamState.Running);
                Volatile.Write(ref number, cycle);
                ring.Publish(1, StreamState.Ended);
                return true;
            },
            () =>
            {
                int cycle = Volatile.Read(ref number);
                return ring.Look(out int frames) == StreamState.Ended ? frames >= cycle : null;
            });
    }

    [Fact]
    public void Format_IsThereBeforeTheState()
    {
        // As above, with the number as the format's sample rate. A stream starts only once, but a ring for each start would
        // give far fewer of them.
        using StreamRing ring = new(_memory);
        int number = 0;
        Race(
            cycle =>
            {
                ring.Publish(0, StreamState.Waiting);
                Volatile.Write(ref number, cycle);
                ring.Start(new AudioFormat(cycle, 1));
                return true;
            },
            () =>
            {
                int cycle = Volatile.Read(ref number);
                return ring.Look(out _) == StreamState.Running ? ring.Format.SampleRate >= cycle : null;
            });
    }

    [Fact]
    public void Frames_AreGivenBackAfterTheCopy()
    {
        // The ring is full whenever it is read, and the writer changes its last sample as soon as the frames are free. The copy
        // comes to that sample last, so it would get the next number if the frames were free before.
        using StreamRing ring = new(_memory);
        ring.Start(new AudioFormat(48_000, 2));
        float[] destination = new float[StreamRing.Frames * 2];
        int reads = 0;
        Race(
            cycle =>
            {
                if (ring.FreeFrames < StreamRing.Frames)
                {
                    return false;
                }

                ring.Room(StreamRing.Frames)[^1] = cycle;
                ring.Publish(StreamRing.Frames, StreamState.Running);
                return true;
            },
            () =>
            {
                _ = ring.Look(out int frames);
                if (frames < StreamRing.Frames)
                {
                    return null;
                }

                _ = ring.Read(destination);
                return destination[^1].Equals(++reads);
            });
    }

    [Fact]
    public void Places_AreRightPast32Bits()
    {
        // 2^31 frames are 12 hours at 48,000 Hz, which music without end reaches. Whole rings get there quickly.
        using StreamRing ring = new(_memory);
        ring.Start(new AudioFormat(48_000, 1));
        float[] destination = new float[StreamRing.Frames];
        for (long frames = 0; frames < 1L << 31; frames += StreamRing.Frames)
        {
            ring.Publish(StreamRing.Frames, StreamState.Running);
            _ = ring.Read(destination);
        }

        // One hundred frames behind the start of the memory, so the room ends 100 frames before a whole ring.
        ring.Publish(100, StreamState.Running);
        Assert.Equal(100, ring.Read(destination.AsSpan(0, 100)));
        Span<float> room = ring.Room(StreamRing.Frames);
        Assert.Equal(StreamRing.Frames - 100, room.Length);
        room.Fill(5f);
        ring.Publish(room.Length, StreamState.Ended);
        Assert.Equal(room.Length, ring.Read(destination));
        Assert.False(destination.AsSpan(0, room.Length).ContainsAnyExcept(5f));
    }

    // Another thread writes cycle 1, 2, 3 and so on (false: not yet), while this one looks (null: nothing to judge, false:
    // wrong). Neither waits as long as it gets on, so every run has a great many chances to show a wrong order. On x64 that
    // is a wrong order in the code, and not a missing barrier.
    private static void Race(Func<int, bool> write, Func<bool?> look)
    {
        const int Enough = 200;
        const int MaxCycles = 16_000_000;
        int cycles = 0;
        bool stop = false;
        Thread writer = new(() =>
        {
            uint idle = 0;
            while (!Volatile.Read(ref stop) && cycles < MaxCycles)
            {
                if (write(cycles + 1))
                {
                    Volatile.Write(ref cycles, cycles + 1);
                    idle = 0;
                }
                else if (++idle % 64 == 0)
                {
                    _ = Thread.Yield();
                }
            }
        })
        { IsBackground = true };
        writer.Start();
        long judged = 0;
        long wrong = 0;
        bool joined;
        try
        {
            // Half a second, and longer when one of the threads hasn't had its turn by then.
            uint idle = 0;
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 500
                || ((judged < Enough || Volatile.Read(ref cycles) < Enough) && watch.ElapsedMilliseconds < 30_000))
            {
                for (int i = 0; i < 100; i++)
                {
                    if (look() is { } isRight)
                    {
                        judged++;
                        wrong += isRight ? 0 : 1;
                        idle = 0;
                    }
                    else if (++idle % 64 == 0)
                    {
                        _ = Thread.Yield();
                    }
                }
            }
        }
        finally
        {
            // Whatever failed above, the ring must not be disposed while the other thread still uses it.
            Volatile.Write(ref stop, true);
            joined = writer.Join(TimeSpan.FromSeconds(30));
        }

        Assert.True(joined, "The other thread didn't finish.");
        Assert.Equal(0, wrong);
        Assert.True(judged >= Enough && cycles >= Enough, $"Only {judged} looks in {cycles} cycles.");
    }
}
