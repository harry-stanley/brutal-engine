using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    [InlineData(nameof(IAudioDecoder))]
    public void Interfaces_MatchNoteMembers(string name)
    {
        (Type type, Type[] bases, string[] members) = Expected(name);

        Assert.True(type.IsInterface);
        Assert.True(type.IsPublic);
        Assert.Equal("BrutalEngine.Audio.Backend", type.Namespace);
        Assert.Equal(bases, type.GetInterfaces());
        Assert.Equal([.. members.Order(StringComparer.Ordinal)], Signatures.DeclaredMembers(type));

        // A member with a default body could be forgotten by an implementation without an error.
        Assert.All(type.GetMethods(), method => Assert.True(method.IsAbstract, method.Name));
    }

    [Fact]
    public void FakeBackend_OpenStartDispose_RendersWholeFrames()
    {
        using FakeAudioBackend backend = new([new AudioDeviceInfo("Headphones", new AudioFormat(44_100, 2))]);

        // The third call signals the test, then waits on the renderer's gate until the test opens it.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 3, gateCall: 3);

        // Non-default values for every request field, so the device shows each one arrived.
        Result<IAudioDevice> opened = Open(backend, new AudioDeviceRequest("Headphones", 22_050, 256), renderer);
        Assert.True(opened.IsSuccess);
        IAudioDevice device = opened.Value;

        // Disposal stays on the owner thread, as the contract asks. Once this thread is armed, a helper opens the gate
        // when it sees this thread blocked: inside Dispose (the device waiting for its audio thread), or, when Dispose
        // returned without waiting, in the Join below, which comes after MarkDisposeReturned. Either way the held call
        // resumes only then, and records whether Dispose had already returned.
        Thread owner = Thread.CurrentThread;
        bool armed = false;
        bool ownerBlocked = false;
        Thread gateOpener = new(() =>
        {
            ownerBlocked = SpinWait.SpinUntil(
                () => Volatile.Read(ref armed) && (owner.ThreadState & ThreadState.WaitSleepJoin) != 0,
                TimeSpan.FromSeconds(30));
            renderer.Gate.Set();
        })
        { IsBackground = true, Name = "Gate opener" };
        int callsAtDisposeReturn;
        int returnsAtDisposeReturn;
        try
        {
            Assert.Equal(new AudioFormat(22_050, 2), device.Format);
            Assert.Equal(256, device.BufferFrames);
            Assert.Equal("Headphones", device.Name);
            Assert.Equal(AudioDevicePoll.Unchanged, device.Poll());
            Assert.Equal(0, renderer.Calls);

            device.Start();
            Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

            gateOpener.Start();
            Volatile.Write(ref armed, true);
            device.Dispose();
            returnsAtDisposeReturn = renderer.Returns;
            callsAtDisposeReturn = renderer.Calls;
            renderer.MarkDisposeReturned();
            Assert.True(gateOpener.Join(TimeSpan.FromSeconds(60)));
        }
        finally
        {
            renderer.Gate.Set();
            device.Dispose();
        }

        Assert.True(Volatile.Read(ref ownerBlocked));
        Assert.Equal(0, renderer.GateTimeouts);

        // Dispose returned after the last call: every call that started had returned, the held call finished before
        // Dispose returned, and no call started after it.
        Assert.Equal(3, callsAtDisposeReturn);
        Assert.Equal(callsAtDisposeReturn, returnsAtDisposeReturn);
        Assert.Equal(0, renderer.ResumedAfterDisposeReturned);
        Assert.Equal(3, renderer.Calls);

        // The renderer the backend was handed is the one the device called, on the device's thread, with whole frames.
        Assert.Equal(0, renderer.PartialFrameCalls);
        Assert.Equal(0, renderer.OwnerThreadCalls);
        Assert.Equal(256 * 2, renderer.LastLength);
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);
        using IAudioDevice device = OpenDefault(renderer);
        device.Start();

        Assert.Throws<InvalidOperationException>(device.Start);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Start_AfterDispose_Throws(bool startedBefore)
    {
        // A started device is both started and disposed: the disposed check wins.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);
        IAudioDevice device = OpenDefault(renderer);
        if (startedBefore)
        {
            device.Start();
        }

        device.Dispose();
        int calls = renderer.Calls;

        Assert.Throws<ObjectDisposedException>(device.Start);
        Assert.Equal(calls, renderer.Calls);
    }

    [Fact]
    public void Poll_AfterDispose_Throws()
    {
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);
        IAudioDevice device = OpenDefault(renderer);
        device.Dispose();

        Assert.Throws<ObjectDisposedException>(() => device.Poll());
    }

    [Fact]
    public void Dispose_Twice_IsNoOp()
    {
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);
        using var device = (FakeAudioDevice)OpenDefault(renderer);
        device.Start();
        Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        device.Dispose();
        int calls = renderer.Calls;

        device.Dispose();

        // The device was released once, and the second call neither throws nor restarts the calls.
        Assert.Equal(1, device.Releases);
        Assert.Equal(calls, renderer.Calls);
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

    [Fact]
    public void CreateDecoder_Unsupported()
    {
        using OfflineAudioBackend backend = new(new AudioFormat(48_000, 2));
        AudioDecoderRequest request = new(AudioCodec.Vorbis, 0, 0, new AudioFormat(48_000, 2), default, 0);
        EngineError expected = new(ErrorKind.Unsupported, "The offline backend can't decode Vorbis.");
        Exception? elsewhere = null;
        Thread other = new(() => elsewhere = Record.Exception(() => Assert.Equal(expected, backend.CreateDecoder(request).Error))) { IsBackground = true };
        other.Start();
        Assert.True(other.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish within 30 s.");

        Assert.Null(elsewhere);
        Assert.Equal(expected, backend.CreateDecoder(request).Error);
        Assert.Equal(AudioCodecs.None, backend.Codecs);

        backend.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => backend.CreateDecoder(request));
    }

    // Through generic constraints, so every call goes through the interface, not the fake's own members.
    private static Result<IAudioDevice> Open<TBackend>(TBackend backend, AudioDeviceRequest request, IAudioRenderer renderer)
        where TBackend : IAudioBackend => backend.OpenDevice(request, renderer);

    private static IAudioDevice OpenDefault(IAudioRenderer renderer)
    {
        using FakeAudioBackend backend = new([]);
        return Open(backend, default, renderer).Value;
    }

    private static void List<TBackend>(TBackend backend, List<AudioDeviceInfo> destination)
        where TBackend : IAudioBackend => backend.GetPlaybackDevices(destination);

    // Written by hand from docs/design/audio.md section 2, "The backend interface".
    private static (Type Type, Type[] Bases, string[] Members) Expected(string name) => name switch
    {
        nameof(IAudioBackend) => (typeof(IAudioBackend), [typeof(IDisposable)],
        [
            "System.String! Name { get; }",
            "BrutalEngine.Audio.AudioCodecs Codecs { get; }",
            "BrutalEngine.Core.Result<BrutalEngine.Audio.Backend.IAudioDevice!> OpenDevice(in BrutalEngine.Audio.Backend.AudioDeviceRequest request, BrutalEngine.Audio.Backend.IAudioRenderer! renderer)",
            "System.Void GetPlaybackDevices(System.Collections.Generic.List<BrutalEngine.Audio.Backend.AudioDeviceInfo>! destination)",
            "BrutalEngine.Core.Result<BrutalEngine.Audio.Backend.IAudioDecoder!> CreateDecoder(in BrutalEngine.Audio.Backend.AudioDecoderRequest request)",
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
        nameof(IAudioDecoder) => (typeof(IAudioDecoder), [typeof(IDisposable)],
        [
            "BrutalEngine.Core.Result<System.Int32> Decode(System.Span<System.Single> destination)",
        ]),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No member table for that interface."),
    };
}
