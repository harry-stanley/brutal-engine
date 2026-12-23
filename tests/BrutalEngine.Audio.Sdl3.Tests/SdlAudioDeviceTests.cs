using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>
/// The playback device on SDL's <c>dummy</c> driver, which plays nothing.
/// </summary>
[Collection(SdlNativeTests.Name)]
public sealed unsafe class SdlAudioDeviceTests : IDisposable
{
    private const string MissingDriver = "brutalengine-missing-driver";
    private const uint DefaultDevice = 0xFFFF_FFFF;

    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private IAudioBackend? _backend;

    // Closes the device too, when a failed test left it open. SDL stops with its last user, which clears the hints.
    public void Dispose()
    {
        _backend?.Dispose();
        _logger.Dispose();
    }

    // SDL's own periods: 1,024 frames up to 48,000 Hz and 4,096 above 96,000, at 44,100 Hz or more. The dummy driver prefers
    // 44,100 Hz, unless another user of SDL has opened the device with more.
    [Theory]
    [InlineData(8_000, null, 8_000, 1024)]
    [InlineData(22_050, null, 22_050, 1024)]
    [InlineData(48_000, null, 48_000, 1024)]
    [InlineData(192_000, null, 192_000, 4096)]
    [InlineData(null, null, 44_100, 1024)]
    [InlineData(null, 384_000, 48_000, 4096)]
    public void Open_RateAndBuffer(int? asked, int? otherUser, int rate, int bufferFrames)
    {
        IAudioBackend backend = Create("dummy", period: null);
        uint other = 0;
        if (otherUser is { } otherRate)
        {
            // Sound: SDL copies the spec, a local of this frame, during the call.
            SdlAudioSpec spec = new() { format = SdlAudioFormat.F32, channels = 2, freq = otherRate };
            other = Sdl.PInvoke.OpenAudioDevice(DefaultDevice, &spec);
            Assert.True(other != 0, Sdl.PInvoke.GetError());
        }

        try
        {
            using IAudioDevice device = backend.OpenDevice(new(null, asked, null), new TestRenderer()).Value;

            Assert.Equal(new AudioFormat(rate, 2), device.Format);
            Assert.Equal(bufferFrames, device.BufferFrames);
            Assert.Equal(Sdl.PInvoke.GetAudioDeviceName(DefaultDevice), device.Name);
            Assert.NotEmpty(device.Name);
        }
        finally
        {
            Sdl.PInvoke.CloseAudioDevice(other);
        }
    }

    [Theory]
    [InlineData(8_000, 44_100, 8_000)]
    [InlineData(null, 22_049, 48_000)]
    [InlineData(null, 22_050, 22_050)]
    [InlineData(null, 192_000, 192_000)]
    [InlineData(null, 192_001, 48_000)]
    [InlineData(null, null, 48_000)]
    public void ChooseRate_Table(int? requested, int? preferred, int expected) =>
        Assert.Equal(expected, SdlAudioDevice.ChooseRate(requested, preferred));

    [Theory]
    [InlineData("a second open", ErrorKind.Unavailable, "already open")]
    [InlineData("a named device", ErrorKind.NotFound, "default device only")]
    [InlineData("no audio subsystem", ErrorKind.Unavailable, $"'{MissingDriver}' not available")]
    public void Refusals(string refusal, ErrorKind kind, string message)
    {
        IAudioBackend backend = Create(refusal == "no audio subsystem" ? MissingDriver : "dummy");
        TestRenderer renderer = new();
        using IAudioDevice? first = refusal == "a second open" ? backend.OpenDevice(default, renderer).Value : null;
        first?.Start();

        // With a name, so that the row without a subsystem shows which reason counts first.
        string? name = refusal == "a second open" ? null : "Speakers";
        EngineError error = backend.OpenDevice(new(name, null, null), new TestRenderer()).Error;

        Assert.Equal(kind, error.Kind);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(7_999, null, "dummy")]
    [InlineData(192_001, null, "dummy")]
    [InlineData(null, 0, "dummy")]
    [InlineData(null, -1, "dummy")]
    [InlineData(7_999, null, MissingDriver)]
    [InlineData(192_001, null, MissingDriver)]
    [InlineData(null, 0, MissingDriver)]
    [InlineData(null, -1, MissingDriver)]
    public void InvalidRequest_Throws(int? sampleRate, int? bufferFrames, string driver)
    {
        IAudioBackend backend = Create(driver);

        // Before the name is looked at, and after the renderer.
        AudioDeviceRequest request = new("Speakers", sampleRate, bufferFrames);
        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>("request", () => _ = backend.OpenDevice(request, new TestRenderer()));
        Assert.Contains(sampleRate is null ? "BufferFrames must be 1 or more" : "SampleRate must be from 8,000 to 192,000 Hz", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(sampleRate ?? bufferFrames, thrown.ActualValue);
        _ = Assert.Throws<ArgumentNullException>("renderer", () => _ = backend.OpenDevice(request, null!));

        // Nothing was opened, and the smallest period is a valid one.
        Assert.Equal(driver == "dummy", backend.OpenDevice(new(null, null, 1), new TestRenderer()).IsSuccess);
    }

    // The disk driver can't make a file in a folder that doesn't exist, so SDL's open really fails.
    [Fact]
    public void Open_DriverRefuses_LeavesNothing()
    {
        IAudioBackend backend = Create("disk");
        SetHint(Sdl.Constants.HintAudioDiskOutputFile, "/brutalengine-no-such-folder/audio.raw");

        EngineError error = backend.OpenDevice(default, new TestRenderer()).Error;

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.StartsWith("SDL_OpenAudioDeviceStream failed: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("brutalengine-no-such-folder", error.Message, StringComparison.Ordinal);

        // The refused open doesn't count as the backend's device.
        Assert.StartsWith("SDL_OpenAudioDeviceStream failed: ", backend.OpenDevice(default, new TestRenderer()).Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Format", false)]
    [InlineData("BufferFrames", false)]
    [InlineData("Name", false)]
    [InlineData("Start", true)]
    [InlineData("Poll", true)]
    [InlineData("Dispose", false)]
    public void Members_OtherThreadOrDisposed_Throw(string member, bool throwsOnceDisposed)
    {
        IAudioDevice device = Create("dummy").OpenDevice(default, new TestRenderer()).Value;
        Action call = member switch
        {
            "Format" => () => _ = device.Format,
            "BufferFrames" => () => _ = device.BufferFrames,
            "Name" => () => _ = device.Name,
            "Start" => device.Start,
            "Poll" => () => Assert.Equal(AudioDevicePoll.Unchanged, device.Poll()),
            _ => device.Dispose,
        };

        Assert.Equal("IAudioDevice." + member, Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call)).ApiName);

        // The refused call did nothing: a refused Start doesn't count as one, nor a refused Dispose.
        device.Start();
        _ = Assert.Throws<InvalidOperationException>(device.Start);
        if (member != "Start")
        {
            call();
        }

        device.Dispose();

        _ = Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call));
        Exception? thrown = Record.Exception(call);
        Assert.Equal(throwsOnceDisposed ? typeof(ObjectDisposedException) : null, thrown?.GetType());
    }

    [Fact]
    public void BackendDispose_ClosesTheDevice()
    {
        TestRenderer renderer = new();
        IAudioBackend backend = Create("dummy");
        IAudioDevice device = backend.OpenDevice(default, renderer).Value;
        device.Start();

        backend.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => _ = device.Poll());
        device.Dispose();
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(0));
    }

    // Nothing holds a closed device: the backend doesn't.
    [Fact]
    public void OpenAndDispose_ManyTimes()
    {
        IAudioBackend backend = Create("dummy");
        var closed = new WeakReference[50];
        for (int i = 0; i < closed.Length; i++)
        {
            closed[i] = OpenStartAndDispose(backend);
        }

        for (int i = 0; i < 10 && Array.Exists(closed, device => device.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.DoesNotContain(closed, device => device.IsAlive);
    }

    // A method of its own, so that no local of the caller's keeps the device.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenStartAndDispose(IAudioBackend backend)
    {
        TestRenderer renderer = new();
        IAudioDevice device = backend.OpenDevice(default, renderer).Value;
        device.Start();
        device.Dispose();
        return new WeakReference(device);
    }

    private static Exception? ThrownOnAnotherThread(Action call)
    {
        Exception? thrown = null;
        Thread thread = new(() => thrown = Record.Exception(call)) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish within 30 s.");
        return thrown;
    }

    private static void SetHint(string name, string value) => Assert.NotEqual(0, Sdl.PInvoke.SetHint(name, value));

    // The period is SDL's hint: a short one also makes SDL close the device quickly, because it lets two periods play out.
    private IAudioBackend Create(string driver, int? period = 256)
    {
        SetHint(Sdl.Constants.HintAudioDummyTimescale, "0");
        if (period is { } frames)
        {
            SetHint(Sdl.Constants.HintAudioDeviceSampleFrames, FormattableString.Invariant($"{frames}"));
        }

        _backend = SdlAudioBackend.Create(new SdlAudioBackendOptions { Logger = _logger, Driver = driver }).Value;
        return _backend;
    }
}
