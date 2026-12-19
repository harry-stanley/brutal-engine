using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests.Backend;

public sealed class BackendContractTests
{
    [Theory]
    [InlineData(nameof(IAudioBackend))]
    [InlineData(nameof(IAudioDevice))]
    [InlineData(nameof(IAudioRenderer))]
    public void Interfaces_MatchNoteMembers(string name)
    {
        (Type type, Type[] bases, string[] members) = Expected(name);

        Assert.True(type.IsInterface);
        Assert.True(type.IsPublic);
        Assert.Equal("BrutalEngine.Audio.Backend", type.Namespace);
        Assert.Equal(bases, type.GetInterfaces());
        Assert.Equal([.. members.Order(StringComparer.Ordinal)], Signatures.DeclaredMembers(type));
    }

    [Fact]
    public void FakeBackend_OpenStartDispose_RendersWholeFrames()
    {
        using FakeAudioBackend backend = new([new AudioDeviceInfo("Headphones", new AudioFormat(44_100, 2))]);
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 3);

        // Non-default values for every request field, so the device shows each one arrived.
        Result<IAudioDevice> opened = Open(backend, new AudioDeviceRequest("Headphones", 22_050, 256), renderer);
        Assert.True(opened.IsSuccess);
        IAudioDevice device = opened.Value;
        int callsAtDispose;
        try
        {
            Assert.Equal(new AudioFormat(22_050, 2), device.Format);
            Assert.Equal(256, device.BufferFrames);
            Assert.Equal("Headphones", device.Name);
            Assert.Equal(AudioDevicePoll.Unchanged, device.Poll());
            Assert.Equal(0, renderer.Calls);

            device.Start();
            Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        }
        finally
        {
            device.Dispose();
            callsAtDispose = renderer.Calls;
        }

        // The renderer the backend was handed is the one the device called, on the device's thread, with whole frames.
        Assert.True(callsAtDispose >= 3);
        Assert.Equal(0, renderer.PartialFrameCalls);
        Assert.Equal(0, renderer.OwnerThreadCalls);
        Assert.Equal(256 * 2, renderer.LastLength);

        // Dispose returned after the last call, so no call comes after it.
        Assert.Equal(callsAtDispose, renderer.Calls);
        Assert.Throws<ObjectDisposedException>(() => device.Start());
    }

    [Fact]
    public void FakeBackend_DefaultRequest_OpensTheSystemDefault()
    {
        using FakeAudioBackend backend = new([new AudioDeviceInfo("Headphones", new AudioFormat(44_100, 2))]);
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);

        using IAudioDevice device = Open(backend, default, renderer).Value;

        Assert.Equal(FakeAudioBackend.DefaultDevice.Name, device.Name);
        Assert.Equal(FakeAudioBackend.DefaultDevice.PreferredFormat, device.Format);
        Assert.Equal(FakeAudioBackend.DefaultBufferFrames, device.BufferFrames);
    }

    [Fact]
    public void FakeBackend_UnknownName_IsAFailedResult()
    {
        using FakeAudioBackend backend = new([new AudioDeviceInfo("Headphones", new AudioFormat(44_100, 2))]);
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);

        Result<IAudioDevice> opened = Open(backend, new AudioDeviceRequest("headphones", null, null), renderer);

        Assert.True(opened.IsFailure);
        Assert.Equal(ErrorKind.NotFound, opened.Error.Kind);
    }

    [Fact]
    public void FakeBackend_GetPlaybackDevices_ReplacesTheListContents()
    {
        AudioDeviceInfo[] devices =
        [
            new("Speakers", new AudioFormat(48_000, 2)),
            new("Headphones", new AudioFormat(44_100, 2)),
        ];
        using FakeAudioBackend backend = new(devices);
        List<AudioDeviceInfo> destination = [new("Stale", default)];

        List(backend, destination);

        Assert.Equal(devices, destination);
        Assert.Equal("fake", backend.Name);
        Assert.Equal(AudioCodecs.None, backend.Codecs);
    }

    // Through generic constraints, so every call goes through the interface, not the fake's own members.
    private static Result<IAudioDevice> Open<TBackend>(TBackend backend, AudioDeviceRequest request, IAudioRenderer renderer)
        where TBackend : IAudioBackend => backend.OpenDevice(request, renderer);

    private static void List<TBackend>(TBackend backend, List<AudioDeviceInfo> destination)
        where TBackend : IAudioBackend => backend.GetPlaybackDevices(destination);

    // Written by hand from docs/design/audio.md section 2, "The backend interface" (CreateDecoder arrives with the
    // decoder contract and adds its row here).
    private static (Type Type, Type[] Bases, string[] Members) Expected(string name) => name switch
    {
        nameof(IAudioBackend) => (typeof(IAudioBackend), [typeof(IDisposable)],
        [
            "System.String! Name { get; }",
            "BrutalEngine.Audio.AudioCodecs Codecs { get; }",
            "BrutalEngine.Core.Result<BrutalEngine.Audio.Backend.IAudioDevice!> OpenDevice(in BrutalEngine.Audio.Backend.AudioDeviceRequest request, BrutalEngine.Audio.Backend.IAudioRenderer! renderer)",
            "System.Void GetPlaybackDevices(System.Collections.Generic.List<BrutalEngine.Audio.Backend.AudioDeviceInfo>! destination)",
        ]),
        nameof(IAudioDevice) => (typeof(IAudioDevice), [typeof(IDisposable)],
        [
            "BrutalEngine.Audio.AudioFormat Format { get; }",
            "System.Int32 BufferFrames { get; }",
            "System.String! Name { get; }",
            "System.Void Start()",
            "BrutalEngine.Audio.Backend.AudioDevicePoll Poll()",
        ]),
        nameof(IAudioRenderer) => (typeof(IAudioRenderer), [],
        [
            "System.Void Render(System.Span<System.Single> destination)",
        ]),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No member table for that interface."),
    };
}
