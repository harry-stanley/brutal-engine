using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>The passes of the worker. The test makes them itself, so no other thread runs and no row needs a clock.</summary>
public sealed class StreamWorkerTests
{
    [Fact]
    public void Pass_ReadsInTurnAndInChunks()
    {
        List<string> calls = [];
        using StreamRig rig = new();
        StreamRing a = rig.Add(0, new ScriptedSource("a", calls, 1_000_000), new AudioStreamStart(7, 3, 5));
        StreamRing b = rig.Add(2, new ScriptedSource("b", calls, 1_000_000, channels: 1));
        Assert.Empty(calls);

        AssertPass(
            "a Start 7 3 5", "a Format", "a Read 4096", "a Read 4096", "a Read 4096", "a Read 4096",
            "b Start 0 0 0", "b Format", "b Read 4096", "b Read 4096", "b Read 4096", "b Read 4096");
        AssertPass();

        // Not for fewer than 1,024 free frames, and as long as there are as many.
        _ = StreamRig.Take(a, 1_023);
        AssertPass();
        _ = StreamRig.Take(a, 1);
        _ = StreamRig.Take(b, 5_000);
        AssertPass("a Read 1024", "b Read 4096");

        // 16,000 frames are free, and the ring's memory ends behind 15,360 of them.
        _ = StreamRig.Take(a, 16_000);
        AssertPass("a Read 4096", "a Read 4096", "a Read 4096", "a Read 3072");

        void AssertPass(params string[] expected)
        {
            calls.Clear();
            rig.Worker.RunOnce();
            Assert.Equal(expected, calls);
        }
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(2, 16_384)]    // fills the ring, so only a read that gives nothing tells of the end
    [InlineData(1, 100_000)]
    [InlineData(2, 100_000)]
    public void Stream_ArrivesComplete(int channels, int frames)
    {
        List<string> calls = [];
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", calls, frames, channels));
        rig.Worker.RunOnce();
        Assert.Equal((frames < 16_384 ? StreamState.Ended : StreamState.Running, Math.Min(frames, 16_384)), (ring.Look(out int there), there));

        List<float> samples = [];
        for (int i = 0; ring.Look(out there) != StreamState.Ended || there > 0; i++)
        {
            Assert.True(i < 1_000, "The stream doesn't end.");
            samples.AddRange(StreamRig.Take(ring, i % 3 == 0 ? 700 : 7_000));
            rig.Worker.RunOnce();
        }

        Assert.Equal(Enumerable.Range(1, frames * channels).Select(i => (float)i), samples);
        Assert.Equal(new AudioFormat(48_000, channels), ring.Format);

        // Nothing is called behind the end.
        int count = calls.Count;
        rig.Worker.RunOnce();
        Assert.Equal(count, calls.Count);
        Assert.False(rig.Failures.TryRead(out _));
    }

    [Theory]
    [InlineData(1, 8_000)]
    [InlineData(2, 192_000)]
    public void EdgeFormats_AreRead(int channels, int sampleRate)
    {
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", null, 100_000, channels, sampleRate));

        rig.Worker.RunOnce();

        Assert.Equal((StreamState.Running, 16_384), (ring.Look(out int frames), frames));
        Assert.Equal(new AudioFormat(sampleRate, channels), ring.Format);
    }

    [Fact]
    public void NonFiniteSamples_BecomeZero()
    {
        float[] given = [float.NaN, 1f, 2f, float.PositiveInfinity, float.NegativeInfinity, 3f, float.MaxValue, float.MinValue, float.Epsilon, float.NaN];
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", null, 5) { Sample = i => given[i] });

        rig.Worker.RunOnce();

        Assert.Equal([0f, 1f, 2f, 0f, 0f, 3f, float.MaxValue, float.MinValue, float.Epsilon, 0f], StreamRig.Take(ring, 16_384));
    }

    // When the source is let go, and the number of its calls, the disposal included.
    [Theory]
    [InlineData("before its start", 1)]
    [InlineData("while it runs", 7)]
    [InlineData("twice", 7)]
    [InlineData("during a read", 4)]
    [InlineData("after its end", 4)]
    [InlineData("after a failed start", 2)]
    [InlineData("with the worker", 7)]
    public void Sources_AreDisposedOnce(string when, int count)
    {
        List<string> calls = [];
        using StreamRig rig = new();
        ScriptedSource source = new("a", calls, when == "after its end" ? 10 : 100_000)
        {
            OnStart = () => when == "after a failed start" ? new EngineError(ErrorKind.Io, "no file") : Result.Success,
            OnRead = (before, given) =>
            {
                if (when == "during a read")
                {
                    rig.Worker.Release(0);
                }

                return given;
            },
        };
        ScriptedSource other = new("b", null, 100_000);
        _ = rig.Add(0, source);
        _ = rig.Add(1, other);
        if (when != "before its start")
        {
            rig.Worker.RunOnce();
        }

        if (when is not ("with the worker" or "during a read"))
        {
            rig.Worker.Release(0);
            if (when == "twice")
            {
                rig.Worker.Release(0);
            }

            // Only the stream thread touches a source.
            Assert.Equal((false, 0), (rig.Worker.IsReleased(0), source.Disposals));
            rig.Worker.RunOnce();
        }

        if (when != "with the worker")
        {
            Assert.Equal((true, false), (rig.Worker.IsReleased(0), rig.Worker.IsReleased(1)));
            Assert.Equal((1, 0), (source.Disposals, other.Disposals));
            rig.Worker.Release(0);
            rig.Worker.RunOnce();
        }

        rig.Worker.Dispose();
        rig.Worker.Dispose();

        Assert.Equal((1, 1), (source.Disposals, other.Disposals));
        Assert.Equal((count, "a Dispose"), (calls.Count, calls[^1]));
        Assert.Empty(rig.Log);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposalThatThrows_IsLogged(bool logIsFull)
    {
        using StreamRig rig = new() { LogIsFull = logIsFull };
        ScriptedSource[] sources = [.. "abc".Select(name => new ScriptedSource($"{name}", null, 100_000) { OnDispose = Throw(name) })];
        for (int slot = 0; slot < 3; slot++)
        {
            _ = rig.Add(slot, sources[slot]);
        }

        rig.Worker.Release(0);
        rig.Worker.RunOnce();
        Assert.True(rig.Worker.IsReleased(0));
        rig.Worker.Dispose();

        // The third one is disposed behind the second, which throws. A log without memory loses the lines and nothing else.
        Assert.Equal([1, 1, 1], sources.Select(source => source.Disposals));
        string line = $"Error Audio: The stream source {typeof(ScriptedSource)} threw when it was disposed: System.NotSupportedException: ";
        Assert.Equal(logIsFull ? [] : [line + "a can't.", line + "b can't."], rig.Log.Select(entry => entry.Split('\n')[0].TrimEnd('\r')));

        static Action? Throw(char name) => name == 'c' ? null : () => throw new NotSupportedException($"{name} can't.");
    }

    [Fact]
    public void SlotIsReusedAfterRelease()
    {
        using StreamRig rig = new();
        Assert.True(rig.Worker.IsReleased(3));
        bool wasFree = false;
        StreamRing first = rig.Add(3, new ScriptedSource("a", null, 10) { OnDispose = () => wasFree = rig.Worker.IsReleased(3) });
        Assert.False(rig.Worker.IsReleased(3));
        rig.Worker.RunOnce();
        rig.Worker.Release(3);
        rig.Worker.RunOnce();
        Assert.True(rig.Worker.IsReleased(3));

        // Not before the source is gone.
        Assert.False(wasFree);

        ScriptedSource next = new("b", null, 100_000);
        StreamRing second = rig.Add(3, next);
        rig.Worker.RunOnce();

        Assert.Equal((StreamState.Running, 16_384), (second.Look(out int frames), frames));
        Assert.Equal((StreamState.Ended, 10), (first.Look(out frames), frames));
        Assert.Equal((false, 0), (rig.Worker.IsReleased(3), next.Disposals));
    }

    [Fact]
    public void FastReader_LeavesTheOthersTheirTurn()
    {
        // The frames of the first stream are taken as soon as they are there, so its ring is never full.
        List<string> calls = [];
        using StreamRig rig = new();
        StreamRing? ring = null;
        ring = rig.Add(0, new ScriptedSource("a", calls, 1_000_000)
        {
            OnRead = (before, given) =>
            {
                _ = StreamRig.Take(ring!, 16_384);
                return given;
            },
        });
        _ = rig.Add(1, new ScriptedSource("b", calls, 1_000_000));

        rig.Worker.RunOnce();

        Assert.Equal(["a Read 4096", "a Read 4096", "a Read 4096", "a Read 4096", "b Start 0 0 0"], calls[2..7]);
    }

    [Fact]
    public void Passes_DoNotAllocate()
    {
        // One stream is read all the time, one is full, one has ended and one has failed.
        const int Passes = 1_000;
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", null, long.MaxValue / 4));
        _ = rig.Add(1, new ScriptedSource("b", null, 100_000, channels: 1));
        _ = rig.Add(2, new ScriptedSource("c", null, 10));
        _ = rig.Add(3, new ScriptedSource("d", null, 10) { OnStart = () => new EngineError(ErrorKind.Io, "no file") });
        float[] block = new float[4_096 * 2];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long frames = Run(20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        frames += Run(Passes);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.True(frames >= Passes * 4_096, $"Only {frames} frames came.");

        long Run(int passes)
        {
            long frames = 0;
            for (int i = 0; i < passes; i++)
            {
                rig.Worker.RunOnce();
                frames += ring.Read(block);
            }

            return frames;
        }
    }
}
