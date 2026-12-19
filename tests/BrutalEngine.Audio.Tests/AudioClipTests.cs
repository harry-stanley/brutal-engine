using System;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed unsafe class AudioClipTests : IDisposable
{
    private readonly TrackingAllocator _tracking = new(new HeapAllocator(), nameof(AudioClipTests));
    private readonly FreeCountingAllocator _allocator;

    public AudioClipTests() => _allocator = new FreeCountingAllocator(_tracking);

    public void Dispose() => _tracking.ThrowIfLeaks();

    [Fact]
    public void Create_CopiesSamples_ReportsProperties()
    {
        // Three stereo frames; the values include a subnormal, the largest finite float and a negative zero, so a
        // conversion or a partial copy shows in the bits.
        float[] samples = [0.5f, -0.25f, 1f, -1f, float.Epsilon, float.MaxValue];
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
