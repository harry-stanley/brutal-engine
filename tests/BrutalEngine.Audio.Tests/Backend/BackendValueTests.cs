using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Backend;
using Xunit;

namespace BrutalEngine.Audio.Tests.Backend;

public sealed class BackendValueTests
{
    private const int Iterations = 1_000;

    [Fact]
    public void DeviceRequest_FieldsAndDefault()
    {
        // The positional shape from docs/design/audio.md section 2.
        Assert.Equal(
            "System.String? DeviceName, System.Int32? SampleRate, System.Int32? BufferFrames",
            PrimaryConstructor<AudioDeviceRequest>());
        Assert.Equal(
            ["System.Int32? BufferFrames { get; init; }", "System.Int32? SampleRate { get; init; }", "System.String? DeviceName { get; init; }"],
            PublicProperties<AudioDeviceRequest>());

        AudioDeviceRequest request = new("Speakers", 44_100, 256);
        Assert.Equal("Speakers", request.DeviceName);
        Assert.Equal(44_100, request.SampleRate);
        Assert.Equal(256, request.BufferFrames);
        (string? deviceName, int? sampleRate, int? bufferFrames) = request;
        Assert.Equal(("Speakers", 44_100, 256), (deviceName, sampleRate, bufferFrames));

        AudioDeviceRequest none = default;
        Assert.Null(none.DeviceName);
        Assert.Null(none.SampleRate);
        Assert.Null(none.BufferFrames);
    }

    [Fact]
    public void DeviceInfo_FieldsAndDefault()
    {
        Assert.Equal(
            "System.String! Name, BrutalEngine.Audio.AudioFormat PreferredFormat",
            PrimaryConstructor<AudioDeviceInfo>());
        Assert.Equal(
            ["BrutalEngine.Audio.AudioFormat PreferredFormat { get; init; }", "System.String! Name { get; }"],
            PublicProperties<AudioDeviceInfo>());

        AudioDeviceInfo info = new("Headphones", new AudioFormat(44_100, 2));
        Assert.Equal("Headphones", info.Name);
        Assert.Equal(new AudioFormat(44_100, 2), info.PreferredFormat);
        (string name, AudioFormat preferredFormat) = info;
        Assert.Equal(("Headphones", new AudioFormat(44_100, 2)), (name, preferredFormat));

        AudioDeviceInfo none = default;
        Assert.Equal(string.Empty, none.Name);
        Assert.Equal(default, none.PreferredFormat);
    }

    [Fact]
    public void DeviceInfo_NullName_Throws()
    {
        ArgumentNullException error = Assert.Throws<ArgumentNullException>(
            () => new AudioDeviceInfo(null!, new AudioFormat(48_000, 2)));

        Assert.Equal("Name", error.ParamName);
    }

    [Fact]
    public void DeviceInfo_EmptyName_IsKept()
    {
        AudioDeviceInfo info = new(string.Empty, new AudioFormat(48_000, 2));

        Assert.Equal(string.Empty, info.Name);
        Assert.Equal(new AudioFormat(48_000, 2), info.PreferredFormat);
    }

    [Fact]
    public void Equality_ByValue()
    {
        // Separate string instances, so equality can't come from reference identity.
        AudioDeviceRequest request = new(Copy("Speakers"), 44_100, 256);
        AssertEqual(request, new AudioDeviceRequest(Copy("Speakers"), 44_100, 256));
        AssertNotEqual(request, request with { DeviceName = "speakers" });
        AssertNotEqual(request, request with { DeviceName = null });
        AssertNotEqual(request, request with { SampleRate = 48_000 });
        AssertNotEqual(request, request with { SampleRate = null });
        AssertNotEqual(request, request with { BufferFrames = 512 });
        AssertNotEqual(request, request with { BufferFrames = null });
        AssertEqual(default, new AudioDeviceRequest(null, null, null));

        AudioDeviceInfo info = new(Copy("Headphones"), new AudioFormat(44_100, 2));
        AssertEqual(info, new AudioDeviceInfo(Copy("Headphones"), new AudioFormat(44_100, 2)));
        AssertNotEqual(info, new AudioDeviceInfo("headphones", new AudioFormat(44_100, 2)));
        AssertNotEqual(info, info with { PreferredFormat = new AudioFormat(48_000, 2) });
        AssertNotEqual(info, info with { PreferredFormat = new AudioFormat(44_100, 1) });

        // default reads as an empty name, and compares as one.
        AssertEqual(default, new AudioDeviceInfo(string.Empty, default));
        AssertNotEqual(default, new AudioDeviceInfo(string.Empty, new AudioFormat(48_000, 2)));
        AssertNotEqual(default, new AudioDeviceInfo("Headphones", default));
    }

    [Fact]
    public void DecoderRequestAndStart()
    {
        // The positional shapes from docs/design/audio.md sections 2 and 5.
        Assert.Equal("System.Int64 StartFrame, System.Int32 Loops, System.Int64 LoopStartFrame", PrimaryConstructor<AudioStreamStart>());
        Assert.Equal(
            "BrutalEngine.Audio.AudioCodec Codec, System.IntPtr Data, System.Int64 Length, BrutalEngine.Audio.AudioFormat Format, BrutalEngine.Audio.AudioStreamStart Start, System.Int64 FrameCount",
            PrimaryConstructor<AudioDecoderRequest>());

        AudioStreamStart start = new(100, -1, 200);
        AudioDecoderRequest request = new(AudioCodec.Vorbis, 0x1000, 300, new AudioFormat(44_100, 1), start, 400);
        AssertEqual(request, new AudioDecoderRequest(AudioCodec.Vorbis, 0x1000, 300, new AudioFormat(44_100, 1), new AudioStreamStart(100, -1, 200), 400));
        AssertNotEqual(request, request with { Data = 0x1001 });
        AssertNotEqual(request, request with { Start = start with { LoopStartFrame = -1 } });
        AssertEqual(default, new AudioStreamStart(0, 0, 0));
        AssertEqual(default, new AudioDecoderRequest(0, 0, 0, default, default, 0));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Calls every member of both records except <c>ToString</c>, folding each result into a checksum so none is
    /// dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        const string Name = "Speakers";
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            AudioDeviceRequest request = new(Name, 44_100 + i, 256);
            AudioDeviceRequest other = request with { DeviceName = null, BufferFrames = i };
            (string? deviceName, int? sampleRate, int? bufferFrames) = other;
            checksum += (deviceName?.Length ?? 1) + (sampleRate ?? 0) + (bufferFrames ?? 0);
            checksum += (request.DeviceName?.Length ?? 0) + (request.SampleRate ?? 0) + (request.BufferFrames ?? 0);
            checksum += request.Equals(other) ? 1 : 2;
            checksum += request == other || request != other ? request.GetHashCode() : 0;

            AudioDeviceInfo info = new(Name, new AudioFormat(48_000 + i, 2));
            AudioDeviceInfo copy = info with { PreferredFormat = new AudioFormat(44_100, 1) };
            (string name, AudioFormat format) = copy;
            checksum += name.Length + format.SampleRate + info.Name.Length + info.PreferredFormat.Channels;
            checksum += default(AudioDeviceInfo).Name.Length + (info.Equals(copy) ? 1 : 2);
            checksum += info == copy || info != copy ? info.GetHashCode() : 0;
        }

        return checksum;
    }

    private static string Copy(string text) => new(text.AsSpan());

    private static void AssertEqual<T>(T left, T right)
        where T : struct, IEquatable<T>
    {
        Assert.True(left.Equals(right));
        Assert.True(left.Equals((object)right));
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    private static void AssertNotEqual<T>(T left, T right)
        where T : struct, IEquatable<T>
    {
        Assert.False(left.Equals(right));
        Assert.False(right.Equals(left));
        Assert.False(left.Equals((object)right));
    }

    private static string PrimaryConstructor<T>()
    {
        ConstructorInfo constructor = Assert.Single(typeof(T).GetConstructors(), c => c.GetParameters().Length > 0);
        return Signatures.Parameters(constructor, new NullabilityInfoContext());
    }

    private static string[] PublicProperties<T>() =>
    [
        .. Signatures.DeclaredMembers(typeof(T))
            .Where(m => m.EndsWith('}'))
            .Where(m => typeof(T).GetProperty(m.Split(' ')[1]) is { GetMethod.IsPublic: true }),
    ];
}
