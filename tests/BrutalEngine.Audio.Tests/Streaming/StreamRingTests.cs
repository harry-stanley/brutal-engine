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
                    room[i] = (written * channels) + i;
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
                    wrong += destination[i] == (i < frames * channels ? (read * channels) + i : -1f) ? 0 : 1;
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
        // In each round the other thread publishes one frame together with the state that wasn't there before. This one looks
        // until it sees that state, and the frame has to be there too. A busy machine can be slow at this, so two seconds are
        // enough. On x64 it shows a wrong order in the code, and not a missing barrier.
        const int Rounds = 1_000_000;
        const int Stop = -1;
        using StreamRing ring = new(_memory);
        ring.Start(new AudioFormat(48_000, 1));
        int next = 0;
        Thread writer = new(() =>
        {
            int done = 0;
            for (uint i = 1; done != Stop; i++)
            {
                int round = Volatile.Read(ref next);
                if (round != done && round != Stop)
                {
                    ring.Room(1)[0] = round;
                    ring.Publish(1, StateOf(round));
                }
                else if (i % 64 == 0)
                {
                    _ = Thread.Yield();
                }

                done = round;
            }
        });
        writer.Start();
        int seen = 0;
        int wrong = 0;
        float[] sample = new float[1];
        var watch = Stopwatch.StartNew();
        while (seen < Rounds && watch.Elapsed < TimeSpan.FromSeconds(2))
        {
            Volatile.Write(ref next, ++seen);
            int frames;
            for (uint i = 1; ring.Look(out frames) != StateOf(seen) && (i % 64 != 0 || watch.Elapsed < TimeSpan.FromSeconds(30)); i++)
            {
                if (i % 64 == 0)
                {
                    _ = Thread.Yield();
                }
            }

            wrong += frames == 1 ? 0 : 1;
            for (uint i = 1; ring.Read(sample) == 0 && (i % 64 != 0 || watch.Elapsed < TimeSpan.FromSeconds(30)); i++)
            {
                if (i % 64 == 0)
                {
                    _ = Thread.Yield();
                }
            }

            wrong += sample[0] == seen ? 0 : 1;
        }

        Volatile.Write(ref next, Stop);
        Assert.True(writer.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        Assert.Equal(0, wrong);
        Assert.True(seen > 0, "No round was over.");

        static StreamState StateOf(int round) => round % 2 == 0 ? StreamState.Ended : StreamState.Failed;
    }
}
