using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed unsafe class AudioClipTests : IDisposable
{
    private static readonly TimeSpan _joinTimeout = TimeSpan.FromSeconds(60);

    private readonly TrackingAllocator _tracking = new(new HeapAllocator(), nameof(AudioClipTests));
    private readonly FreeCountingAllocator _allocator;

    public AudioClipTests() => _allocator = new FreeCountingAllocator(_tracking);

    public void Dispose() => _tracking.ThrowIfLeaks();

    [Fact]
    public void Create_CopiesSamples_ReportsProperties()
    {
        // Three stereo frames; the values include a subnormal, the largest finite float and a negative zero, so a
        // conversion or a partial copy shows in the bits.
        float[] samples = [0.5f, -0.25f, -0f, -1f, float.Epsilon, float.MaxValue];
        using var clip = AudioClip.Create(samples, new AudioFormat(48_000, 2), _allocator);

        Assert.Equal(new AudioFormat(48_000, 2), clip.Format);
        Assert.Equal(AudioSampleFormat.Float32, clip.SampleFormat);
        Assert.Equal(3, clip.FrameCount);
        Assert.Equal(0, clip.LoopStartFrame);
        Assert.Equal(TimeSpan.FromTicks(625), clip.Duration);
        Assert.Equal(24, clip.SizeBytes);
        Assert.Null(clip.Name);
        Assert.False(clip.IsDisposed);
        Assert.Equal(6, clip.SampleCount);
        AssertSamples(samples, clip);

        NativeAllocationInfo block = Assert.Single(_tracking.GetLiveAllocations());
        Assert.Equal((nuint)24, block.ByteCount);
        Assert.Equal((nuint)16, block.Alignment);
        Assert.Equal(block.Address, (nint)clip.SampleData);
    }

    [Fact]
    public void Create_SourceChangedAfter_ClipUnchanged()
    {
        float[] samples = [0.1f, 0.2f, 0.3f, -0.0f];
        float[] original = (float[])samples.Clone();
        using var clip = AudioClip.Create(samples, new AudioFormat(44_100, 1), _allocator);

        Array.Fill(samples, 0.9f);

        AssertSamples(original, clip);
    }

    [Theory]
    [InlineData(44_100, 1, 44_100, 10_000_000L)]
    [InlineData(44_100, 2, 1, 226L)]
    [InlineData(48_000, 2, 3, 625L)]
    // 129 / 48,000 s is exactly 26,875 ticks, but in double arithmetic it comes to 26,874.999...: the duration is
    // computed in whole ticks, not through seconds as a double.
    [InlineData(48_000, 1, 129, 26_875L)]
    [InlineData(8_000, 1, 8_001, 10_001_250L)]
    [InlineData(192_000, 2, 96_000, 5_000_000L)]
    public void Create_Duration_IsFramesOverRateRoundedDownToTicks(int sampleRate, int channels, int frames, long expectedTicks)
    {
        float[] samples = new float[frames * channels];
        using var clip = AudioClip.Create(samples, new AudioFormat(sampleRate, channels), _allocator);

        Assert.Equal(frames, clip.FrameCount);
        Assert.Equal(TimeSpan.FromTicks(expectedTicks), clip.Duration);
        Assert.Equal(frames * channels * 4L, clip.SizeBytes);
    }

    [Theory]
    [InlineData("null allocator")]
    [InlineData("rate 7999")]
    [InlineData("rate 192001")]
    [InlineData("rate -8000")]
    [InlineData("rate int.MinValue")]
    [InlineData("channels 0")]
    [InlineData("channels 3")]
    [InlineData("channels -1")]
    [InlineData("empty")]
    [InlineData("stereo length 1")]
    [InlineData("stereo length 3")]
    [InlineData("NaN")]
    [InlineData("positive infinity")]
    [InlineData("negative infinity")]
    [InlineData("NaN first")]
    [InlineData("NaN last")]
    [InlineData("null allocator and rate 7999")]
    [InlineData("rate 7999 and empty")]
    [InlineData("channels 3 and NaN")]
    public void Create_Misuse_ThrowsBeforeAllocating(string misuse)
    {
        float[] four = [0.1f, 0.2f, 0.3f, 0.4f];
        AudioFormat mono = new(48_000, 1);
        AudioFormat stereo = new(48_000, 2);
        (Action create, Type type, string paramName, string message) = misuse switch
        {
            "null allocator" => (() => AudioClip.Create(four, mono, null!), typeof(ArgumentNullException), "allocator", ""),
            "rate 7999" => (Create(four, new AudioFormat(7_999, 1)), typeof(ArgumentOutOfRangeException), "format", "8,000 to 192,000 Hz"),
            "rate 192001" => (Create(four, new AudioFormat(192_001, 1)), typeof(ArgumentOutOfRangeException), "format", "8,000 to 192,000 Hz"),
            "rate -8000" => (Create(four, new AudioFormat(-8_000, 1)), typeof(ArgumentOutOfRangeException), "format", "8,000 to 192,000 Hz"),
            "rate int.MinValue" => (Create(four, new AudioFormat(int.MinValue, 1)), typeof(ArgumentOutOfRangeException), "format", "8,000 to 192,000 Hz"),
            "channels 0" => (Create(four, new AudioFormat(48_000, 0)), typeof(ArgumentOutOfRangeException), "format", "1 or 2 channels"),
            "channels 3" => (Create([0f, 0f, 0f], new AudioFormat(48_000, 3)), typeof(ArgumentOutOfRangeException), "format", "1 or 2 channels"),
            "channels -1" => (Create(four, new AudioFormat(48_000, -1)), typeof(ArgumentOutOfRangeException), "format", "1 or 2 channels"),
            "empty" => (Create([], mono), typeof(ArgumentException), "interleaved", "at least one frame"),
            "stereo length 1" => (Create([0.5f], stereo), typeof(ArgumentException), "interleaved", "1 samples aren't a whole number of 2-channel frames"),
            "stereo length 3" => (Create([0.5f, 0.5f, 0.5f], stereo), typeof(ArgumentException), "interleaved", "3 samples aren't a whole number of 2-channel frames"),
            "NaN" => (Create([0.5f, float.NaN, 0.5f], mono), typeof(ArgumentException), "interleaved", "Sample 1 is NaN"),
            "positive infinity" => (Create([0.5f, 0.5f, float.PositiveInfinity, 0.5f], stereo), typeof(ArgumentException), "interleaved", "Sample 2 is Infinity"),
            "negative infinity" => (Create([float.NegativeInfinity, 0.5f], mono), typeof(ArgumentException), "interleaved", "Sample 0 is -Infinity"),
            "NaN first" => (Create([float.NaN, 0.5f, 0.5f, 0.5f], stereo), typeof(ArgumentException), "interleaved", "Sample 0 is NaN"),
            "NaN last" => (Create([0.5f, 0.5f, 0.5f, float.NaN], stereo), typeof(ArgumentException), "interleaved", "Sample 3 is NaN"),
            "null allocator and rate 7999" => (() => AudioClip.Create(four, new AudioFormat(7_999, 1), null!), typeof(ArgumentNullException), "allocator", ""),
            "rate 7999 and empty" => (Create([], new AudioFormat(7_999, 1)), typeof(ArgumentOutOfRangeException), "format", "8,000 to 192,000 Hz"),
            "channels 3 and NaN" => (Create([float.NaN, 0f, 0f], new AudioFormat(48_000, 3)), typeof(ArgumentOutOfRangeException), "format", "1 or 2 channels"),
            _ => throw new ArgumentOutOfRangeException(nameof(misuse), misuse, "Unknown misuse row."),
        };

        Exception e = Assert.Throws(type, create);

        ArgumentException argument = Assert.IsAssignableFrom<ArgumentException>(e);
        Assert.Equal(paramName, argument.ParamName);
        Assert.Contains(message, argument.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData(8_000, 1)]
    [InlineData(8_000, 2)]
    [InlineData(192_000, 1)]
    [InlineData(192_000, 2)]
    public void Create_FormatEdges_Accepted(int sampleRate, int channels)
    {
        float[] samples = [0.25f, -0.5f, 0.75f, -1f];
        using var clip = AudioClip.Create(samples, new AudioFormat(sampleRate, channels), _allocator);

        Assert.Equal(new AudioFormat(sampleRate, channels), clip.Format);
        Assert.Equal(4 / channels, clip.FrameCount);
        AssertSamples(samples, clip);
    }

    [Fact]
    public void Dispose_NoVoices_FreesOnce()
    {
        var clip = AudioClip.Create([0.5f, -0.5f], new AudioFormat(48_000, 1), _allocator);
        Assert.Equal(1, _tracking.LiveAllocationCount);

        clip.Dispose();

        Assert.True(clip.IsDisposed);
        Assert.Equal(0, _tracking.LiveAllocationCount);
        Assert.Equal(1, _allocator.FreeCount);

        clip.Dispose();

        Assert.True(clip.IsDisposed);
        Assert.Equal(1, _allocator.FreeCount);
        Assert.Equal(1, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Dispose_WithVoice_FreedAtLastRelease(int voices, bool releaseFirst)
    {
        float[] samples = [0.5f, -0.5f, 0.25f, -0.25f];
        var clip = AudioClip.Create(samples, new AudioFormat(48_000, 2), _allocator);
        for (int i = 0; i < voices; i++)
        {
            clip.AddVoiceReference();
        }

        if (releaseFirst)
        {
            for (int i = 0; i < voices; i++)
            {
                clip.ReleaseVoiceReference();
                Assert.False(clip.IsDisposed);
                Assert.Equal(1, _tracking.LiveAllocationCount);
            }

            clip.Dispose();
        }
        else
        {
            clip.Dispose();
            Assert.True(clip.IsDisposed);

            // A second Dispose while voices still hold the block does nothing: it takes no voice's reference.
            clip.Dispose();
            Assert.True(clip.IsDisposed);
            Assert.Equal(0, _allocator.FreeCount);
            _ = Assert.Throws<ObjectDisposedException>(clip.AddVoiceReference);
            for (int i = 0; i < voices; i++)
            {
                Assert.Equal(0, _allocator.FreeCount);
                AssertSamples(samples, clip);
                clip.ReleaseVoiceReference();
            }
        }

        Assert.True(clip.IsDisposed);
        Assert.Equal(1, _allocator.FreeCount);
        Assert.Equal(0, _tracking.LiveAllocationCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddVoiceReference_AfterDispose_Throws(bool voiceHeld)
    {
        var clip = AudioClip.Create([0.5f], new AudioFormat(48_000, 1), _allocator);
        if (voiceHeld)
        {
            clip.AddVoiceReference();
        }

        clip.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(clip.AddVoiceReference);
        Assert.Equal(typeof(AudioClip).FullName, e.ObjectName);
        Assert.Equal(voiceHeld ? 0 : 1, _allocator.FreeCount);
        if (voiceHeld)
        {
            // The refused add took nothing: the held voice's release is still the last reference.
            clip.ReleaseVoiceReference();
            Assert.Equal(1, _allocator.FreeCount);
        }

        Assert.Equal(0, _tracking.LiveAllocationCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReleaseVoiceReference_NoVoice_ThrowsAndChangesNothing(bool disposed)
    {
        var clip = AudioClip.Create([0.5f], new AudioFormat(48_000, 1), _allocator);
        clip.AddVoiceReference();
        clip.ReleaseVoiceReference();
        if (disposed)
        {
            clip.Dispose();
        }

        Assert.Throws<InvalidOperationException>(clip.ReleaseVoiceReference);

        Assert.Equal(disposed, clip.IsDisposed);
        Assert.Equal(disposed ? 1 : 0, _allocator.FreeCount);
        Assert.Equal(disposed ? 0 : 1, _tracking.LiveAllocationCount);
        clip.Dispose();
        Assert.Equal(1, _allocator.FreeCount);
    }

    [Fact]
    public void References_Concurrent_FreedOnce()
    {
        // Many clips, one after another, so the owner's Dispose meets a running add/release pair in most rounds, not
        // only in the first one.
        const int Rounds = 64;
        const int Workers = 4;
        const int PairsBeforeDispose = 1_000;
        const int MaxPairs = 10_000_000;
        CancellationToken token = TestContext.Current.CancellationToken;
        var clips = new AudioClip[Rounds];
        for (int round = 0; round < Rounds; round++)
        {
            clips[round] = AudioClip.Create([0.5f, -0.5f], new AudioFormat(48_000, 2), _allocator);
            for (int i = 0; i < Workers; i++)
            {
                clips[round].AddVoiceReference();
            }
        }

        using Barrier start = new(Workers + 1);
        ConcurrentQueue<Exception> failures = new();
        long[] pairs = new long[Rounds];
        int[] finished = new int[Rounds];

        // Each worker holds one reference to the round's clip throughout, like a playing voice, and races add/release
        // pairs against the owner's Dispose until a refused add shows the clip disposed; its last release may be the
        // one that frees. Every earlier round's clip was freed before this round's barrier released the threads.
        void Worker()
        {
            for (int round = 0; round < Rounds; round++)
            {
                AudioClip clip = clips[round];
                try
                {
                    start.SignalAndWait(token);
                    for (int i = 0; i < MaxPairs; i++)
                    {
                        try
                        {
                            clip.AddVoiceReference();
                        }
                        catch (ObjectDisposedException)
                        {
                            break;
                        }

                        clip.ReleaseVoiceReference();
                        _ = Interlocked.Increment(ref pairs[round]);
                    }

                    _ = Interlocked.Increment(ref finished[round]);
                    Assert.True(clip.IsDisposed, "the worker stopped before the clip was disposed");
                    Assert.Equal(round, _allocator.FreeCount);
                    clip.ReleaseVoiceReference();
                }
                catch (Exception e)
                {
                    failures.Enqueue(e);
                }
            }
        }

        void Owner()
        {
            for (int round = 0; round < Rounds; round++)
            {
                try
                {
                    start.SignalAndWait(token);
                    SpinWait spin = default;
                    while (Interlocked.Read(ref pairs[round]) < PairsBeforeDispose && Volatile.Read(ref finished[round]) < Workers
                        && failures.IsEmpty)
                    {
                        token.ThrowIfCancellationRequested();
                        spin.SpinOnce();
                    }

                    clips[round].Dispose();
                }
                catch (Exception e)
                {
                    failures.Enqueue(e);
                }
            }
        }

        var threads = new Thread[Workers + 1];
        for (int i = 0; i < Workers; i++)
        {
            threads[i] = new Thread(Worker) { IsBackground = true };
        }

        threads[Workers] = new Thread(Owner) { IsBackground = true };
        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.True(thread.Join(_joinTimeout), "a thread didn't finish in time");
        }

        Assert.Empty(failures);
        Assert.All(clips, clip => Assert.True(clip.IsDisposed));
        Assert.Equal(Rounds, _allocator.FreeCount);
        Assert.Equal(0, _tracking.LiveAllocationCount);
    }

    [Fact]
    public void PropertiesAndVoiceReferences_AfterCreate_AllocateNothing()
    {
        const int Iterations = 1_000;
        using var clip = AudioClip.Create([0.5f, -0.5f], new AudioFormat(48_000, 2), _allocator);

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = ReadEveryMemberWithAVoice(clip);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Iterations; i++)
        {
            checksum += ReadEveryMemberWithAVoice(clip);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
        Assert.Equal(1, _tracking.LiveAllocationCount);
    }

    private static long ReadEveryMemberWithAVoice(AudioClip clip)
    {
        clip.AddVoiceReference();
        long sum = clip.FrameCount + clip.LoopStartFrame + clip.SizeBytes + clip.Duration.Ticks + clip.Format.SampleRate
            + clip.Format.Channels + (long)clip.SampleFormat + clip.SampleCount + (clip.IsDisposed ? 1 : 0)
            + (clip.Name?.Length ?? 0) + (long)clip.SampleData;
        clip.ReleaseVoiceReference();
        return sum;
    }

    private Action Create(float[] samples, AudioFormat format) => () => AudioClip.Create(samples, format, _allocator);

    private static void AssertSamples(float[] expected, AudioClip clip)
    {
        Assert.Equal(expected.Length, clip.SampleCount);
        ReadOnlySpan<float> actual = new(clip.SampleData, (int)clip.SampleCount);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i]), BitConverter.SingleToInt32Bits(actual[i]));
        }
    }

    /// <summary>Forwards to another allocator and counts the frees, so a test sees a block freed twice or not at all.</summary>
    private sealed class FreeCountingAllocator(INativeAllocator inner) : INativeAllocator
    {
        private int _frees;

        public int FreeCount => Volatile.Read(ref _frees);

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            inner.Allocate(byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory)
        {
            _ = Interlocked.Increment(ref _frees);
            inner.Free(memory);
        }
    }
}
