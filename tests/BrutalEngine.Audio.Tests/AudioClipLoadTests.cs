using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed unsafe class AudioClipLoadTests : IDisposable
{
    // Three mono frames and two stereo frames: valid payloads the rows below break one field at a time.
    private static readonly ClipPayloadWriter _int16 = ClipPayloadWriter.Int16(1, 10, -20, 30);
    private static readonly ClipPayloadWriter _float32 = ClipPayloadWriter.Float32(2, 0.5f, -0.5f, 0.25f, -0.25f);

    // Every field rule. A failure row has the documented kind and how the message starts, which names the field; a row
    // with no kind is the nearest valid value and loads.
    private static readonly Dictionary<string, Row> _rows = new()
    {
        ["valid Int16"] = Valid(_int16),
        ["valid Float32"] = Valid(_float32),

        ["empty payload"] = new(_int16, [], ErrorKind.InvalidData, "length 0, shorter than the 20-byte header"),
        ["19 bytes"] = new(_int16, _int16.Write()[..19], ErrorKind.InvalidData, "length 19, shorter than the 20-byte header"),

        ["Version 0"] = Invalid(_int16 with { Version = 0 }, "Version 0,"),
        ["Version 2"] = Unsupported(_int16 with { Version = 2 }, "Version 2,"),
        // The low byte alone would read as 0 and as 1: Version is 2 bytes.
        ["Version 256"] = Unsupported(_int16 with { Version = 256 }, "Version 256,"),
        ["Version 257"] = Unsupported(_int16 with { Version = 257 }, "Version 257,"),

        ["SampleFormat 0"] = Invalid(_int16 with { SampleFormat = 0 }, "SampleFormat 0,"),
        ["SampleFormat 3"] = Invalid(_int16 with { SampleFormat = 3 }, "SampleFormat 3,"),
        ["SampleFormat 255"] = Invalid(_int16 with { SampleFormat = 255 }, "SampleFormat 255,"),

        ["Channels 0"] = Invalid(_int16 with { Channels = 0 }, "Channels 0,"),
        ["Channels 3"] = Unsupported(_int16 with { Channels = 3 }, "Channels 3,"),
        ["Channels 255"] = Unsupported(_int16 with { Channels = 255 }, "Channels 255,"),

        ["SampleRate 0"] = Unsupported(_int16 with { SampleRate = 0 }, "SampleRate 0,"),
        ["SampleRate 7999"] = Unsupported(_int16 with { SampleRate = 7_999 }, "SampleRate 7999,"),
        ["SampleRate 8000"] = Valid(_int16 with { SampleRate = 8_000 }),
        ["SampleRate 192000"] = Valid(_int16 with { SampleRate = 192_000 }),
        ["SampleRate 192001"] = Unsupported(_int16 with { SampleRate = 192_001 }, "SampleRate 192001,"),
        ["SampleRate uint.MaxValue"] = Unsupported(_int16 with { SampleRate = uint.MaxValue }, "SampleRate 4294967295,"),

        ["FrameCount 0"] = Invalid(_int16 with { FrameCount = 0, Samples = [] }, "FrameCount 0,"),
        // 1 GiB of samples exactly, in every shape: the limit passes, so the bare header fails on its length instead.
        ["FrameCount at 1 GiB, Int16 mono"] = Invalid(HeaderOnly(1, 1, 0x2000_0000), "length 20, expected 1073741844 "),
        ["FrameCount at 1 GiB, Int16 stereo"] = Invalid(HeaderOnly(1, 2, 0x1000_0000), "length 20, expected 1073741844 "),
        ["FrameCount at 1 GiB, Float32 mono"] = Invalid(HeaderOnly(2, 1, 0x1000_0000), "length 20, expected 1073741844 "),
        ["FrameCount at 1 GiB, Float32 stereo"] = Invalid(HeaderOnly(2, 2, 0x0800_0000), "length 20, expected 1073741844 "),
        ["FrameCount above 1 GiB, Int16 mono"] = Invalid(HeaderOnly(1, 1, 0x2000_0001), "FrameCount 536870913 makes 1073741826 bytes"),
        ["FrameCount above 1 GiB, Int16 stereo"] = Invalid(HeaderOnly(1, 2, 0x1000_0001), "FrameCount 268435457 makes 1073741828 bytes"),
        ["FrameCount above 1 GiB, Float32 mono"] = Invalid(HeaderOnly(2, 1, 0x1000_0001), "FrameCount 268435457 makes 1073741828 bytes"),
        ["FrameCount above 1 GiB, Float32 stereo"] = Invalid(HeaderOnly(2, 2, 0x0800_0001), "FrameCount 134217729 makes 1073741832 bytes"),
        // Exactly 2^32 bytes of samples: 0 in 32 bits, which would match this payload's length.
        ["FrameCount wraps 32 bits, Float32 stereo"] = Invalid(HeaderOnly(2, 2, 0x2000_0000), "FrameCount 536870912 makes 4294967296 bytes"),
        ["FrameCount wraps 32 bits, Int16 mono"] = Invalid(HeaderOnly(1, 1, 0x8000_0000), "FrameCount 2147483648 makes 4294967296 bytes"),
        ["FrameCount uint.MaxValue"] = Invalid(HeaderOnly(2, 2, uint.MaxValue), "FrameCount 4294967295 makes 34359738360 bytes"),

        ["LoopStart one below FrameCount"] = Valid(_int16 with { LoopStart = 2 }),
        ["LoopStart one below FrameCount, past 16 bits"] = Valid(ClipPayloadWriter.Int16(1, new short[70_000]) with { LoopStart = 69_999 }),
        ["LoopStart equal to FrameCount"] = Invalid(_int16 with { LoopStart = 3 }, "LoopStart 3,"),
        // Two stereo frames hold four samples: the limit counts frames.
        ["LoopStart equal to FrameCount, stereo"] = Invalid(_float32 with { LoopStart = 2 }, "LoopStart 2,"),
        ["LoopStart uint.MaxValue"] = Invalid(_int16 with { LoopStart = uint.MaxValue }, "LoopStart 4294967295,"),

        ["Reserved byte 16"] = Invalid(_int16 with { Reserved = 0x0000_0001 }, "Reserved 0x00000001,"),
        ["Reserved byte 17"] = Invalid(_int16 with { Reserved = 0x0000_0200 }, "Reserved 0x00000200,"),
        ["Reserved byte 18"] = Invalid(_int16 with { Reserved = 0x0003_0000 }, "Reserved 0x00030000,"),
        ["Reserved byte 19"] = Invalid(_int16 with { Reserved = 0x8000_0000 }, "Reserved 0x80000000,"),

        ["Int16 one byte short"] = new(_int16, _int16.Write()[..^1], ErrorKind.InvalidData, "length 25, expected 26 "),
        ["Int16 one byte long"] = new(_int16, [.. _int16.Write(), 0], ErrorKind.InvalidData, "length 27, expected 26 "),
        ["Float32 one byte short"] = new(_float32, _float32.Write()[..^1], ErrorKind.InvalidData, "length 35, expected 36 "),
        ["Float32 one byte long"] = new(_float32, [.. _float32.Write(), 0], ErrorKind.InvalidData, "length 37, expected 36 "),
        ["header only"] = Invalid(_int16 with { Samples = [] }, "length 20, expected 26 "),

        ["NaN first"] = Invalid(ClipPayloadWriter.Float32(2, float.NaN, 0f, 0f, 0f), "sample 0 is NaN,"),
        ["NaN in the middle"] = Invalid(ClipPayloadWriter.Float32(1, 0f, float.NaN, 0f), "sample 1 is NaN,"),
        ["NaN last"] = Invalid(ClipPayloadWriter.Float32(2, 0f, 0f, 0f, float.NaN), "sample 3 is NaN,"),
        ["positive infinity"] = Invalid(ClipPayloadWriter.Float32(1, float.PositiveInfinity, 0f), "sample 0 is Infinity,"),
        ["positive infinity last"] = Invalid(ClipPayloadWriter.Float32(1, 0f, float.PositiveInfinity), "sample 1 is Infinity,"),
        ["negative infinity"] = Invalid(ClipPayloadWriter.Float32(1, float.NegativeInfinity, 0f), "sample 0 is -Infinity,"),
        ["negative infinity last"] = Invalid(ClipPayloadWriter.Float32(1, 0f, float.NegativeInfinity), "sample 1 is -Infinity,"),
        // Only Float32 samples have to be finite: these four Int16 samples are two NaNs when read as floats.
        ["Int16 samples with the bits of a NaN"] = Valid(ClipPayloadWriter.Int16(2, -1, -1, -1, -1)),

        // The order: each row breaks two neighbouring checks, and the earlier one is reported. A FrameCount of 0 always
        // breaks LoopStart too.
        ["19 bytes and Version 0"] = new(_int16, (_int16 with { Version = 0 }).Write()[..19], ErrorKind.InvalidData, "length 19,"),
        ["Version 0 and SampleFormat 0"] = Invalid(_int16 with { Version = 0, SampleFormat = 0 }, "Version 0,"),
        ["Version 2 and SampleFormat 3"] = Unsupported(_int16 with { Version = 2, SampleFormat = 3 }, "Version 2,"),
        ["SampleFormat 3 and Channels 3"] = Invalid(_int16 with { SampleFormat = 3, Channels = 3 }, "SampleFormat 3,"),
        ["Channels 0 and SampleRate 7999"] = Invalid(_int16 with { Channels = 0, SampleRate = 7_999 }, "Channels 0,"),
        ["Channels 3 and SampleRate 7999"] = Unsupported(_int16 with { Channels = 3, SampleRate = 7_999 }, "Channels 3,"),
        ["SampleRate 7999 and FrameCount 0"] = Unsupported(_int16 with { SampleRate = 7_999, FrameCount = 0 }, "SampleRate 7999,"),
        ["FrameCount above 1 GiB and LoopStart above it"] = Invalid(
            HeaderOnly(1, 1, 0x2000_0001) with { LoopStart = 0x2000_0002 }, "FrameCount 536870913 makes"),
        ["LoopStart 3 and Reserved 1"] = Invalid(_int16 with { LoopStart = 3, Reserved = 1 }, "LoopStart 3,"),
        ["Reserved 1 and header only"] = Invalid(_int16 with { Reserved = 1, Samples = [] }, "Reserved 0x00000001,"),
        ["one byte long and NaN"] = new(
            _float32, [.. ClipPayloadWriter.Float32(1, float.NaN).Write(), 0], ErrorKind.InvalidData, "length 25, expected 24 "),
    };

    private readonly TrackingAllocator _tracking = new(new HeapAllocator(), nameof(AudioClipLoadTests));
    private readonly CallCountingAllocator _allocator;

    public AudioClipLoadTests() => _allocator = new CallCountingAllocator(_tracking);

    public static TheoryData<string> FieldRules => new(_rows.Keys);

    public static TheoryData<string> Failures => new(_rows.Where(static row => row.Value.Kind is not null).Select(static row => row.Key));

    public void Dispose() => _tracking.ThrowIfLeaks();

    [Fact]
    public void Load_Int16Mono_HandWritten()
    {
        // Written byte by byte from the design note's table, so the byte order and every offset are pinned.
        byte[] payload =
        [
            0x01, 0x00,             // Version 1
            0x01,                   // SampleFormat Int16
            0x01,                   // Channels 1
            0x44, 0xAC, 0x00, 0x00, // SampleRate 44,100
            0x03, 0x00, 0x00, 0x00, // FrameCount 3
            0x01, 0x00, 0x00, 0x00, // LoopStart 1
            0x00, 0x00, 0x00, 0x00, // Reserved
            0x34, 0x12, 0xFE, 0xFF, 0x00, 0x80,
        ];

        using AudioClip clip = AudioClip.Load(payload, _allocator, "step").Value;

        Assert.Equal("step", clip.Name);
        Assert.Equal(new AudioFormat(44_100, 1), clip.Format);
        Assert.Equal(AudioSampleFormat.Int16, clip.SampleFormat);
        Assert.Equal(3, clip.FrameCount);
        Assert.Equal(1, clip.LoopStartFrame);
        Assert.Equal(TimeSpan.FromTicks(680), clip.Duration);
        Assert.Equal(6, clip.SizeBytes);
        Assert.False(clip.IsDisposed);
        Assert.Equal(3, clip.SampleCount);
        Assert.Equal<short>([0x1234, -2, short.MinValue], new ReadOnlySpan<short>(clip.SampleData, 3).ToArray());
    }

    [Fact]
    public void Load_Float32Stereo_HandWritten()
    {
        byte[] payload =
        [
            0x01, 0x00,             // Version 1
            0x02,                   // SampleFormat Float32
            0x02,                   // Channels 2
            0x80, 0xBB, 0x00, 0x00, // SampleRate 48,000
            0x02, 0x00, 0x00, 0x00, // FrameCount 2
            0x01, 0x00, 0x00, 0x00, // LoopStart 1
            0x00, 0x00, 0x00, 0x00, // Reserved
            0x00, 0x00, 0x00, 0xBF, // -0.5
            0x00, 0x00, 0x00, 0x80, // -0
            0x01, 0x00, 0x00, 0x00, // the smallest subnormal
            0xFF, 0xFF, 0x7F, 0x7F, // the largest finite value
        ];

        using AudioClip clip = AudioClip.Load(payload, _allocator, name: null).Value;

        Assert.Null(clip.Name);
        Assert.Equal(new AudioFormat(48_000, 2), clip.Format);
        Assert.Equal(AudioSampleFormat.Float32, clip.SampleFormat);
        Assert.Equal(2, clip.FrameCount);
        Assert.Equal(1, clip.LoopStartFrame);
        Assert.Equal(TimeSpan.FromTicks(416), clip.Duration);
        Assert.Equal(16, clip.SizeBytes);
        Assert.False(clip.IsDisposed);
        Assert.Equal(4, clip.SampleCount);

        // Compared as bits, because -0 equals 0 as a float.
        uint[] expected = [0xBF00_0000, 0x8000_0000, 0x0000_0001, 0x7F7F_FFFF];
        Assert.Equal(expected, new ReadOnlySpan<uint>(clip.SampleData, 4).ToArray());
    }

    [Fact]
    public void ClipPayloadWriter_WritesTheTable()
    {
        // The writer the other rows rely on, against bytes written by hand; every field has its own value.
        ClipPayloadWriter writer = ClipPayloadWriter.Int16(2, 0x1234, -2) with
        {
            Version = 0x0102,
            SampleRate = 0x0304_0506,
            FrameCount = 0x0708_090A,
            LoopStart = 0x0B0C_0D0E,
            Reserved = 0x0F10_1112,
        };

        Assert.Equal(
            [
                0x02, 0x01, 0x01, 0x02, 0x06, 0x05, 0x04, 0x03, 0x0A, 0x09, 0x08, 0x07, 0x0E, 0x0D, 0x0C, 0x0B, 0x12, 0x11, 0x10, 0x0F,
                0x34, 0x12, 0xFE, 0xFF,
            ],
            writer.Write());
        Assert.Equal(
            [0x01, 0x00, 0x02, 0x01, 0x80, 0xBB, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0, 0, 0, 0, 0, 0, 0, 0, 0x00, 0x00, 0x00, 0xBF],
            ClipPayloadWriter.Float32(1, -0.5f).Write());
    }

    [Theory]
    [MemberData(nameof(FieldRules))]
    public void Load_FieldRules(string row)
    {
        (ClipPayloadWriter source, byte[] payload, ErrorKind? kind, string message) = _rows[row];

        Result<AudioClip> loaded = AudioClip.Load(payload, _allocator, "clip");

        using AudioClip? clip = loaded.GetValueOrDefault(null!);
        if (kind is null)
        {
            Assert.True(loaded.IsSuccess, loaded.ToString());
            AssertMatches(source, loaded.Value);
            return;
        }

        Assert.True(loaded.TryGetError(out EngineError error), "the payload loaded");
        Assert.Equal(kind, error.Kind);
        Assert.StartsWith("clip payload: " + message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Load_Failure_AllocatesNothing(string row)
    {
        Result<AudioClip> loaded = AudioClip.Load(_rows[row].Payload, _allocator, "clip");

        using AudioClip? clip = loaded.GetValueOrDefault(null!);
        Assert.True(loaded.IsFailure);
        Assert.Equal(0, _allocator.AllocateCalls);
        Assert.Equal(0, _allocator.FreeCalls);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData(float.PositiveInfinity, "Infinity")]
    [InlineData(float.NegativeInfinity, "-Infinity")]
    [InlineData(float.NaN, "NaN")]
    public void Load_FailureMessage_IgnoresTheCulture(float sample, string text)
    {
        // A culture that writes every number its own way, so the row doesn't depend on the host's locale.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.PositiveInfinitySymbol = "inf";
        culture.NumberFormat.NegativeInfinitySymbol = "~inf";
        culture.NumberFormat.NaNSymbol = "none";
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberGroupSeparator = "_";
        culture.NumberFormat.NumberGroupSizes = [2];
        float[] samples = new float[1_235];
        samples[1_234] = sample;
        byte[] payload = ClipPayloadWriter.Float32(1, samples).Write();
        CultureInfo saved = CultureInfo.CurrentCulture;
        Result<AudioClip> loaded;
        CultureInfo.CurrentCulture = culture;
        try
        {
            loaded = AudioClip.Load(payload, _allocator, "clip");
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }

        Assert.True(loaded.TryGetError(out EngineError error), "the payload loaded");
        Assert.Equal($"clip payload: sample 1234 is {text}, expected a finite value", error.Message);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Load_EveryTruncation_FailsOnLength(int sampleFormat)
    {
        byte[] payload = (sampleFormat == 1 ? _int16 : _float32).Write();
        for (int length = 0; length < payload.Length; length++)
        {
            Result<AudioClip> loaded = AudioClip.Load(payload.AsSpan(0, length), _allocator, name: null);

            Assert.True(loaded.TryGetError(out EngineError error), $"{length} bytes loaded");
            Assert.Equal(ErrorKind.InvalidData, error.Kind);
            Assert.StartsWith($"clip payload: length {length},", error.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, _allocator.AllocateCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_NullAllocator_Throws(bool validPayload)
    {
        // Checked before the payload: misuse throws whatever the data holds.
        byte[] payload = validPayload ? _int16.Write() : [];

        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => AudioClip.Load(payload, null!, "clip"));

        Assert.Equal("allocator", e.ParamName);
    }

    [Fact]
    public void Load_AllocatorFails_ExceptionPropagates()
    {
        FailingAllocator failing = new(_allocator) { FailAfter = 0 };

        _ = Assert.Throws<InsufficientMemoryException>(() => AudioClip.Load(_int16.Write(), failing, "clip"));

        Assert.Equal(0, _allocator.AllocateCalls);
        Assert.Equal(0, _allocator.FreeCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sfx/step 1")]
    public void Load_Name_KeptAsGiven(string? name)
    {
        using AudioClip clip = AudioClip.Load(_int16.Write(), _allocator, name).Value;

        Assert.Equal(name, clip.Name);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(2, 3)]
    public void Load_UnalignedSlice_ReadsOnlyTheSlice(int sampleFormat, int offset)
    {
        // A payload is a slice of a pack: it can start at any address, and other data surrounds it.
        ClipPayloadWriter source = (sampleFormat == 1 ? _int16 : _float32) with { LoopStart = 1 };
        byte[] payload = source.Write();
        byte[] pack = new byte[offset + payload.Length + 5];
        Array.Fill(pack, (byte)0xFF);
        payload.CopyTo(pack, offset);

        using AudioClip clip = AudioClip.Load(pack.AsSpan(offset, payload.Length), _allocator, name: null).Value;

        AssertMatches(source, clip);
    }

    [Fact]
    public void Load_PayloadChangedAfter_ClipUnchanged()
    {
        byte[] payload = _float32.Write();
        using AudioClip clip = AudioClip.Load(payload, _allocator, name: null).Value;

        Array.Fill(payload, (byte)0xFF);

        AssertMatches(_float32, clip);
    }

    [Fact]
    public void Load_RandomPayloads_RoundTrip()
    {
        // Samples of any bits; for Float32 the lowest exponent bit is cleared where they would be a NaN or an infinity.
        Gen<ClipPayloadWriter> payloads =
            from sampleFormat in Gen.Int[1, 2]
            from channels in Gen.Int[1, 2]
            from sampleRate in Gen.UInt[8_000, 192_000]
            from frames in Gen.Int[1, 200]
            from loopStart in Gen.Int[0, frames - 1]
            from bits in Gen.UInt.Array[frames * channels]
            select (sampleFormat == 1
                ? ClipPayloadWriter.Int16(channels, Array.ConvertAll(bits, static b => (short)b))
                : ClipPayloadWriter.Float32(channels, Array.ConvertAll(bits, static b => BitConverter.UInt32BitsToSingle(MakeFinite(b)))))
                with
            { SampleRate = sampleRate, LoopStart = (uint)loopStart };

        payloads.Sample(source =>
        {
            using AudioClip clip = AudioClip.Load(source.Write(), _allocator, name: null).Value;
            AssertMatches(source, clip);
        });

        Assert.NotEqual(0, _allocator.AllocateCalls);
        Assert.Equal(_allocator.AllocateCalls, _allocator.FreeCalls);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Load_Dispose_FreesBlock(int sampleFormat, bool voiceHeld)
    {
        ClipPayloadWriter source = sampleFormat == 1 ? _int16 : _float32;
        AudioClip clip = AudioClip.Load(source.Write(), _allocator, "clip").Value;
        NativeAllocationInfo block = Assert.Single(_tracking.GetLiveAllocations());
        Assert.Equal((nuint)source.Samples.Length, block.ByteCount);
        Assert.Equal((nuint)16, block.Alignment);
        Assert.Equal(block.Address, (nint)clip.SampleData);
        if (voiceHeld)
        {
            clip.AddVoiceReference();
        }

        clip.Dispose();

        Assert.True(clip.IsDisposed);
        if (voiceHeld)
        {
            Assert.Equal(0, _allocator.FreeCalls);
            AssertMatches(source, clip);
            clip.ReleaseVoiceReference();
        }

        Assert.Equal(1, _allocator.FreeCalls);
        clip.Dispose();
        Assert.Equal(1, _allocator.FreeCalls);
        Assert.Equal(1, _allocator.AllocateCalls);
        Assert.Equal(0, _tracking.LiveAllocationCount);
    }

    private static uint MakeFinite(uint bits) => (bits & 0x7F80_0000) == 0x7F80_0000 ? bits & ~0x0080_0000u : bits;

    private static ClipPayloadWriter HeaderOnly(int sampleFormat, int channels, uint frameCount) =>
        new() { SampleFormat = sampleFormat, Channels = channels, FrameCount = frameCount };

    private static Row Valid(ClipPayloadWriter source) => new(source, source.Write(), null, "");

    private static Row Invalid(ClipPayloadWriter source, string message) => new(source, source.Write(), ErrorKind.InvalidData, message);

    private static Row Unsupported(ClipPayloadWriter source, string message) => new(source, source.Write(), ErrorKind.Unsupported, message);

    // The block holds the samples in the host's byte order, which is the payload's on every host the tests run on.
    private static void AssertMatches(ClipPayloadWriter source, AudioClip clip)
    {
        Assert.Equal(new AudioFormat((int)source.SampleRate, source.Channels), clip.Format);
        Assert.Equal(source.SampleFormat, (int)clip.SampleFormat);
        Assert.Equal(source.FrameCount, clip.FrameCount);
        Assert.Equal(source.LoopStart, clip.LoopStartFrame);
        Assert.Equal(source.FrameCount * source.Channels, clip.SampleCount);
        Assert.Equal(source.Samples.Length, clip.SizeBytes);
        Assert.Equal(source.Samples, new ReadOnlySpan<byte>(clip.SampleData, source.Samples.Length).ToArray());
    }

    /// <summary>One payload and what loading it gives.</summary>
    /// <param name="Source">The fields the payload was written from.</param>
    /// <param name="Payload">The bytes to load.</param>
    /// <param name="Kind">The expected error's kind, or null when the payload loads.</param>
    /// <param name="Message">How the expected error's message goes on after its prefix: the field, then its value.</param>
    private sealed record Row(ClipPayloadWriter Source, byte[] Payload, ErrorKind? Kind, string Message);

    /// <summary>Forwards to another allocator and counts every call, so a test sees one that was made and undone.</summary>
    private sealed class CallCountingAllocator(INativeAllocator inner) : INativeAllocator
    {
        private int _allocates;
        private int _frees;

        public int AllocateCalls => Volatile.Read(ref _allocates);

        public int FreeCalls => Volatile.Read(ref _frees);

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            _ = Interlocked.Increment(ref _allocates);
            return inner.Allocate(byteCount, alignment, callerFile, callerLine);
        }

        public void Free(void* memory)
        {
            _ = Interlocked.Increment(ref _frees);
            inner.Free(memory);
        }
    }
}
