using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Audio.Internal;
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

        // Nothing is called or published behind the end.
        int count = calls.Count;
        rig.Worker.RunOnce();
        Assert.Equal(count, calls.Count);
        Assert.Equal((StreamState.Ended, 0), (ring.Look(out there), there));
        Assert.False(rig.Failures.TryRead(out _));
    }

    // How many frames come behind the first 17,408, and what the last pass asks for. Its piece of 3,072 frames is as short as
    // that because the ring's memory ends there.
    [Theory]
    [InlineData(1_000_000, false, 16_384, new[] { 4_096, 4_096, 4_096, 3_072, 1_024 })]
    [InlineData(15_360, true, 15_360, new[] { 4_096, 4_096, 4_096, 3_072, 1_024 })]
    [InlineData(15_359, true, 15_359, new[] { 4_096, 4_096, 4_096, 3_072 })]
    public void ShortPiece_EndsAStreamOnlyWhenItIsntFilled(int frames, bool ends, int given, int[] asked)
    {
        List<string> calls = [];
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", calls, 17_408 + frames));
        rig.Worker.RunOnce();
        _ = StreamRig.Take(ring, 1_024);
        rig.Worker.RunOnce();
        _ = StreamRig.Take(ring, 16_384);
        calls.Clear();

        rig.Worker.RunOnce();

        Assert.Equal(asked.Select(piece => $"a Read {piece}"), calls);
        Assert.Equal((ends ? StreamState.Ended : StreamState.Running, given), (ring.Look(out int there), there));
        Assert.Equal(Enumerable.Range((17_408 * 2) + 1, given * 2).Select(i => (float)i), StreamRig.Take(ring, 16_384));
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

    // What goes wrong, the error, and the frames given before it.
    [Theory]
    [InlineData("start fails", ErrorKind.Io, "no file", 0)]
    [InlineData("start throws", ErrorKind.Unspecified, "start broke", 0)]
    [InlineData("format throws", ErrorKind.Unspecified, "format broke", 0)]
    [InlineData("0 channels", ErrorKind.Unsupported, "0 channels at 48000 Hz", 0)]
    [InlineData("3 channels", ErrorKind.Unsupported, "3 channels at 48000 Hz", 0)]
    [InlineData("7,999 Hz", ErrorKind.Unsupported, "2 channels at 7999 Hz", 0)]
    [InlineData("192,001 Hz", ErrorKind.Unsupported, "2 channels at 192001 Hz", 0)]
    [InlineData("read fails", ErrorKind.Io, "disk gone", 4_096)]
    [InlineData("read throws", ErrorKind.Unspecified, "read broke", 4_096)]
    [InlineData("read has no result", ErrorKind.Unspecified, "", 4_096)]
    [InlineData("-1 frames", ErrorKind.InvalidData, "gave -1 frames where 4096 were asked for", 4_096)]
    [InlineData("1 frame too many", ErrorKind.InvalidData, "gave 4097 frames where 4096 were asked for", 4_096)]
    public void Failure_EndsTheStream(string what, ErrorKind kind, string message, int good)
    {
        List<string> calls = [];
        int channels = what switch { "0 channels" => 0, "3 channels" => 3, _ => 2 };

        // Three channels would be written behind the ring's memory if they were taken, so there are only a few of their frames.
        int length = channels == 3 ? 100 : 100_000;
        ScriptedSource source = new("a", calls, length, channels, what switch { "7,999 Hz" => 7_999, "192,001 Hz" => 192_001, _ => 48_000 })
        {
            OnStart = () => what switch
            {
                "start fails" => new EngineError(ErrorKind.Io, "no file", nativeCode: 7),
                "start throws" => throw new NotSupportedException("start broke"),
                _ => Result.Success,
            },
            OnFormat = () => _ = what == "format throws" ? throw new NotSupportedException("format broke") : 0,
            OnRead = (before, given) => before == 0 ? new Result<int>(given) : what switch
            {
                "read fails" => new EngineError(ErrorKind.Io, "disk gone", nativeCode: 7),
                "read throws" => throw new NotSupportedException("read broke"),
                "read has no result" => default(Result<int>),
                "-1 frames" => -1,
                "1 frame too many" => given + 1,
                _ => given,
            },
        };
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, source);
        StreamRing other = rig.Add(1, new ScriptedSource("b", null, 100_000));

        // The numbers in a message don't depend on the machine's language.
        CultureInfo culture = CultureInfo.CurrentCulture;
        var minus = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        minus.NumberFormat.NegativeSign = "minus ";
        CultureInfo.CurrentCulture = minus;
        try
        {
            rig.Worker.RunOnce();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal((StreamState.Failed, good), (ring.Look(out int frames), frames));
        Assert.True(rig.Failures.TryRead(out StreamEventEntry failure));
        Assert.Equal((StreamRig.VoiceOf(0), kind), (failure.Voice, failure.Error.Kind));
        Assert.Equal(kind == ErrorKind.Io ? 7 : 0, failure.Error.NativeCode);
        Assert.Contains(message, failure.Error.Message, StringComparison.Ordinal);
        Assert.True(message.Length > 0 || failure.Error.Message.Length == 0);
        Assert.Equal(Enumerable.Range(1, good * 2).Select(i => (float)i), StreamRig.Take(ring, 16_384));
        Assert.Equal(good > 0, calls.Contains("a Read 4096"));

        // It is reported once, stays failed, the ring stays as it is, and only the disposal follows. The other stream goes on.
        int count = calls.Count;
        _ = StreamRig.Take(other, 5_000);
        rig.Worker.RunOnce();
        Assert.False(rig.Failures.TryRead(out _));
        Assert.Equal((StreamState.Failed, 0), (ring.Look(out frames), frames));
        Assert.Equal(count, calls.Count);
        Assert.Equal((StreamState.Running, 15_480), (other.Look(out frames), frames));
        rig.Worker.Release(0);
        rig.Worker.RunOnce();
        Assert.Equal((1, "a Dispose"), (source.Disposals, calls[^1]));
        Assert.Equal(count + 1, calls.Count);
        Assert.Equal((StreamState.Failed, 0), (ring.Look(out frames), frames));
    }

    [Fact]
    public void FailureWithoutRoom_IsCounted()
    {
        using StreamRig rig = new(failureSlots: 2);
        StreamRing[] rings =
            [.. Enumerable.Range(0, 3).Select(slot => rig.Add(slot, new ScriptedSource("a", null, 10) { OnStart = () => new EngineError(ErrorKind.Io, "no file") }))];

        rig.Worker.RunOnce();

        Assert.All(rings, ring => Assert.Equal(StreamState.Failed, ring.Look(out _)));
        Assert.Equal((2, 1), (rig.Failures.Count, rig.Failures.DroppedCount));
    }

    // The text of the exception, and how much of it the error has; -1 for the name of its type, -2 for a fixed text, which
    // takes no memory.
    [Theory]
    [InlineData("5,000 characters", 1_024)]
    [InlineData("1,024 characters", 1_024)]
    [InlineData("two halves around 1,024", 1_023)]
    [InlineData("empty", -1)]
    [InlineData("null", -1)]
    [InlineData("throws", -2)]
    public void ExceptionMessage_IsCut(string what, int length)
    {
        string? text = what switch
        {
            "5,000 characters" => new string('x', 4_999) + "y",
            "1,024 characters" => new string('x', 1_023) + "y",
            "two halves around 1,024" => new string('x', 1_023) + "\U0001F3B5",
            "empty" => "",
            _ => null,
        };
        MessageException exception = new(() => what == "throws" ? throw new NotSupportedException("No message.") : text);
        using StreamRig rig = new();
        StreamRing ring = rig.Add(0, new ScriptedSource("a", null, 10) { OnStart = () => throw exception });

        rig.Worker.RunOnce();

        Assert.Equal(StreamState.Failed, ring.Look(out _));
        Assert.True(rig.Failures.TryRead(out StreamEventEntry failure));
        string expected = length switch
        {
            -2 => "The stream's source threw an exception whose message can't be read.",
            -1 => typeof(MessageException).ToString(),
            _ => text![..length],
        };
        Assert.Equal(new EngineError(ErrorKind.Unspecified, expected), failure.Error);
    }

    [Fact]
    public void NonFiniteSamples_BecomeZero()
    {
        float[] given = [float.NaN, 1f, 2f, float.PositiveInfinity, float.NegativeInfinity, 3f, float.MaxValue, float.MinValue, float.Epsilon, float.NaN];
        float[] expected = [0f, 1f, 2f, 0f, 0f, 3f, float.MaxValue, float.MinValue, float.Epsilon, 0f];
        using StreamRig rig = new();

        // Two full reads and a short one.
        StreamRing ring = rig.Add(0, new ScriptedSource("a", null, 10_000) { Sample = i => given[i % 10] });

        rig.Worker.RunOnce();

        Assert.Equal(Enumerable.Range(0, 20_000).Select(i => expected[i % 10]), StreamRig.Take(ring, 16_384));
    }

    // When the source is let go, and the number of its calls, the disposal included.
    [Theory]
    [InlineData("before its start", 1)]
    [InlineData("during its start", 3)]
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
            OnStart = () =>
            {
                if (when == "during its start")
                {
                    rig.Worker.Release(0);
                }

                return when == "after a failed start" ? new EngineError(ErrorKind.Io, "no file") : Result.Success;
            },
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

        if (when is not ("with the worker" or "during a read" or "during its start"))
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
        bool isFast = true;
        using StreamRig rig = new();
        StreamRing? ring = null;
        ring = rig.Add(0, new ScriptedSource("a", calls, 1_000_000)
        {
            OnRead = (before, given) =>
            {
                _ = StreamRig.Take(ring!, isFast ? 16_384 : 0);
                return given;
            },
        });
        _ = rig.Add(1, new ScriptedSource("b", calls, 1_000_000));

        rig.Worker.RunOnce();

        Assert.Equal(["a Read 4096", "a Read 4096", "a Read 4096", "a Read 4096", "b Start 0 0 0"], calls[2..7]);

        // Also when a read is cut at the end of the ring's memory, which makes one read more: 16,384 frames in all.
        isFast = false;
        rig.Worker.RunOnce();
        _ = StreamRig.Take(ring, 1_025);
        rig.Worker.RunOnce();
        _ = StreamRig.Take(ring, 16_384);
        isFast = true;
        calls.Clear();
        rig.Worker.RunOnce();
        Assert.Equal(["a Read 3071", "a Read 4096", "a Read 4096", "a Read 4096", "a Read 1025"], calls);
    }

    [Fact]
    public void ThreadThatCantStart_LeavesTheSource()
    {
        int starts = 0;
        using StreamRig rig = new(startThread: _ => starts += starts < 2 ? throw new InsufficientMemoryException($"No thread, {++starts}.") : 1);
        List<string> calls = [];
        ScriptedSource source = new("a", calls, 10);

        _ = Assert.Throws<InsufficientMemoryException>(rig.Worker.Start);
        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Add(0, source));

        rig.Worker.RunOnce();
        Assert.Empty(calls);
        Assert.Equal((true, false), (rig.Worker.IsReleased(0), rig.Worker.Has(source)));

        // The next one tries again, and all streams have one thread.
        StreamRing ring = rig.Add(0, source);
        _ = rig.Add(1, new ScriptedSource("b", null, 10));
        rig.Worker.RunOnce();
        Assert.Equal((3, StreamState.Ended), (starts, ring.Look(out _)));
    }

    [Fact]
    public void Has_FromTheHandoverToTheDisposal()
    {
        using StreamRig rig = new();
        ScriptedSource[] sources = [new("a", null, 10), new("b", null, 10), new("c", null, 10)];
        _ = rig.Add(1, sources[0]);
        _ = rig.Add(3, sources[1]);
        AssertHas(true, true, false);

        // Released, but not disposed yet.
        rig.Worker.Release(1);
        AssertHas(true, true, false);
        rig.Worker.RunOnce();
        AssertHas(false, true, false);

        void AssertHas(params bool[] expected) => Assert.Equal(expected, sources.Select(rig.Worker.Has));
    }

    [Fact]
    public void WithoutAStream_NoThreadStarts()
    {
        int starts = 0;
        using (StreamRig rig = new(startThread: _ => starts++))
        {
            rig.Worker.Release(0);
        }

        Assert.Equal(0, starts);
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

    [Fact]
    public void StartEndAndDisposal_DoNotAllocate()
    {
        using StreamRig rig = new();

        // The first round warms up the exact calls.
        _ = Run();
        Assert.Equal(0, Run());

        long Run()
        {
            StreamRing[] rings = [.. Enumerable.Range(0, 4).Select(slot => rig.Add(slot, new ScriptedSource("a", null, slot * 3_000)))];
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.Worker.RunOnce();
            for (int slot = 0; slot < 4; slot++)
            {
                rig.Worker.Release(slot);
            }

            rig.Worker.RunOnce();
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.All(rings, ring => Assert.Equal(StreamState.Ended, ring.Look(out _)));
            Assert.All(Enumerable.Range(0, 4), slot => Assert.True(rig.Worker.IsReleased(slot)));
            return allocated;
        }
    }

    private sealed class MessageException(Func<string?> message) : Exception
    {
        public override string Message => message()!;
    }
}
