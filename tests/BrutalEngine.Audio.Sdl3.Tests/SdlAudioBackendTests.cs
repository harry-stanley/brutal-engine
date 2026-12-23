using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Brutal.SdlApi;
using Brutal.SdlApi.Mixer;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>
/// The backend against the real SDL and SDL_mixer, on SDL's <c>dummy</c> audio driver. Each test starts from a stopped
/// SDL and leaves it stopped.
/// </summary>
[Collection(SdlNativeTests.Name)]
public sealed class SdlAudioBackendTests : IDisposable
{
    private const string DriverVariable = "SDL_AUDIO_DRIVER";
    private const string MissingDriver = "brutalengine-missing-driver";
    private const string UnrelatedHint = "BRUTALENGINE_TEST_UNRELATED_HINT";

    private const string DummyRunning = "Information Audio: SDL's audio subsystem is running on the 'dummy' driver.";

    private const string MissingRefused =
        $"Information Audio: SDL refused the hint SDL_AUDIO_DRIVER={MissingDriver}: the SDL_AUDIO_DRIVER or SDL_AUDIODRIVER environment variable, or another SDL user's override of the hint, wins.";

    private const SdlInitFlags Nothing = 0;

    private readonly RecordingSink _sink = new();
    private readonly Logger _logger;

    public SdlAudioBackendTests()
    {
        _logger = new Logger(new LoggerOptions { Sinks = [_sink], MinimumLevel = LogLevel.Debug });
    }

    public void Dispose() => _logger.Dispose();

    [Fact]
    public void Create_Dummy_StartsAudioAndLogsTheDriver()
    {
        using IAudioBackend backend = Create("dummy");

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal("dummy", Sdl.PInvoke.GetCurrentAudioDriver());
        Assert.Equal("sdl3", backend.Name);
        Assert.Equal(AudioCodecs.None, backend.Codecs);
        Assert.Equal([DummyRunning], _sink.Entries);
    }

    [Fact]
    public void Dispose_Alone_StopsSdl()
    {
        // A hint the backend never touches: only SDL_Quit clears it, so its absence shows SDL fully stopped.
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(UnrelatedHint, "1"));

        Create("dummy").Dispose();

        Assert.Equal(Nothing, Sdl.PInvoke.WasInit(0));
        Assert.Null(Sdl.PInvoke.GetHint(UnrelatedHint));
        Assert.Null(Sdl.PInvoke.GetHint(DriverVariable));
        Assert.Equal([DummyRunning], _sink.Entries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dispose_WithVideoRunning_LeavesVideoRunning(bool videoFirst)
    {
        using var videoDriver = NativeEnvironmentVariable.Set("SDL_VIDEO_DRIVER", "dummy");
        using OtherSdlUser video = new(SdlInitFlags.Video);
        if (videoFirst)
        {
            video.Start();
        }

        using IAudioBackend backend = Create("dummy");
        if (!videoFirst)
        {
            video.Start();
        }

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));

        backend.Dispose();

        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        Assert.Equal(Nothing, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));

        // SDL_Quit, which clears every hint, didn't run: this is the backend's own reset.
        Assert.Null(Sdl.PInvoke.GetHint(DriverVariable));
    }

    [Fact]
    public void Dispose_AudioUsedElsewhere_KeepsAudioRunning()
    {
        using OtherSdlUser audio = new(SdlInitFlags.Audio);
        using IAudioBackend backend = Create("dummy");

        // Second, so that it runs on the backend's driver rather than the host's.
        audio.Start();

        backend.Dispose();

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal("dummy", Sdl.PInvoke.GetCurrentAudioDriver());
    }

    [Fact]
    public void Dispose_MixerUsedElsewhere_KeepsTheMixer()
    {
        Assert.NotEqual(0, SdlMixer.PInvoke.Init());
        try
        {
            Create("dummy").Dispose();

            Assert.True(SdlMixer.PInvoke.GetNumAudioDecoders() > 0);
        }
        finally
        {
            SdlMixer.Quit();
            Sdl.PInvoke.Quit();
        }
    }

    [Fact]
    public unsafe void Dispose_MixerUsedElsewhere_KeepsItsCallbacks()
    {
        Assert.NotEqual(0, SdlMixer.PInvoke.Init());
        try
        {
            // A mixer with no device: MIX_Generate mixes on this thread.
            SdlAudioSpec spec = new() { format = SdlAudioFormat.F32, channels = 2, freq = 48_000 };
            MixMixer mixer = SdlMixer.PInvoke.CreateMixer(&spec);
            int calls = 0;
            SdlMixer.SetPostMixCallback(mixer, (MixMixer _, in SdlAudioSpec _, Span<float> _) => calls++);

            Create("dummy").Dispose();

            // Sound: the buffer outlives the call, which writes at most the bytes it is told, 512 floats.
            float* buffer = stackalloc float[512];
            Assert.True(SdlMixer.PInvoke.Generate(mixer, buffer, 512 * sizeof(float)) >= 0, Sdl.PInvoke.GetError());
            Assert.Equal(1, calls);
        }
        finally
        {
            // This test registered the callback, so it uses BRUTAL's wrapper, which frees the callback handles too.
            SdlMixer.Quit();
            Sdl.PInvoke.Quit();
        }
    }

    [Fact]
    public void Dispose_Alone_StopsTheMixer()
    {
        using (Create("dummy"))
        {
            Assert.True(SdlMixer.PInvoke.GetNumAudioDecoders() > 0);
        }

        Assert.Equal(-1, SdlMixer.PInvoke.GetNumAudioDecoders());
    }

    [Fact]
    public void Dispose_Twice_StopsOnce()
    {
        IAudioBackend disposed = Create("dummy");
        disposed.Dispose();
        using IAudioBackend live = Create("dummy");

        disposed.Dispose();

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal("dummy", Sdl.PInvoke.GetHint(DriverVariable));
        Assert.True(SdlMixer.PInvoke.GetNumAudioDecoders() > 0);
    }

    [Fact]
    public void Create_MissingDriver_KeepsBackendAndReportsUnavailable()
    {
        // Keeps SDL running after the backend, so SDL_Quit can't hide a hint the backend didn't reset.
        using OtherSdlUser events = new(SdlInitFlags.Events);
        events.Start();
        using IAudioBackend backend = Create(MissingDriver);

        EngineError error = backend.OpenDevice(default, new TestRenderer()).Error;
        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.StartsWith("SDL_InitSubSystem failed: ", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{MissingDriver}' not available", error.Message, StringComparison.Ordinal);
        Assert.Equal(
            ["Warning Audio: SDL's audio subsystem didn't start, so no playback device can be opened: " + error.Message],
            _sink.Entries);

        backend.Dispose();

        Assert.Equal(SdlInitFlags.Events, Sdl.PInvoke.WasInit(0));
        Assert.Null(Sdl.PInvoke.GetHint(DriverVariable));
        Assert.Equal(-1, SdlMixer.PInvoke.GetNumAudioDecoders());
    }

    [Theory]
    [InlineData("SDL_AUDIO_DRIVER")]
    [InlineData("SDL_AUDIODRIVER")]
    public void Create_EnvironmentDriver_WinsOverTheOption(string name)
    {
        using var variable = NativeEnvironmentVariable.Set(name, "dummy");
        using IAudioBackend backend = Create(MissingDriver);

        Assert.Equal("dummy", Sdl.PInvoke.GetCurrentAudioDriver());
        Assert.Equal([MissingRefused, DummyRunning], _sink.Entries);

        backend.Dispose();

        Assert.Equal([MissingRefused, DummyRunning], _sink.Entries);
    }

    [Fact]
    public void Dispose_DriverOverriddenElsewhere_KeepsTheOverride()
    {
        // Keeps SDL running after the backend: SDL_Quit would clear the override.
        using OtherSdlUser events = new(SdlInitFlags.Events);
        events.Start();
        Assert.NotEqual(0, Sdl.PInvoke.SetHintWithPriority(DriverVariable, "dummy", SdlHintPriority.Override));
        using IAudioBackend backend = Create(MissingDriver);

        Assert.Equal("dummy", Sdl.PInvoke.GetCurrentAudioDriver());

        backend.Dispose();

        Assert.Equal("dummy", Sdl.PInvoke.GetHint(DriverVariable));
        Assert.Equal([MissingRefused, DummyRunning], _sink.Entries);
    }

    // SDL_ResetHint would delete it, and a hint belongs to whoever set it last.
    [Fact]
    public void Dispose_DriverSetElsewhereMeanwhile_KeepsTheirs()
    {
        // Keeps SDL running after the backend: SDL_Quit would clear the hint.
        using OtherSdlUser events = new(SdlInitFlags.Events);
        events.Start();
        using IAudioBackend backend = Create("dummy");
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(DriverVariable, "disk"));

        backend.Dispose();

        Assert.Equal("disk", Sdl.PInvoke.GetHint(DriverVariable));
    }

    [Fact]
    public void Create_MixerInitFails_IsNative()
    {
        // Set beforehand: SDL_Quit would clear it, so it also shows that nothing was stopped.
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(UnrelatedHint, "1"));
        try
        {
            string? text = null;
            Result<IAudioBackend> result = SdlAudioBackend.CreateCore(Options("dummy", _logger), () =>
            {
                byte failed = Sdl.PInvoke.SetEnvironmentVariable(0, "BRUTALENGINE_TEST", "1", 1);
                text = Sdl.PInvoke.GetError();
                return failed;
            }, new HeapAllocator());

            using IAudioBackend? leaked = result.GetValueOrDefault(null!);
            Assert.False(string.IsNullOrEmpty(text));
            Assert.Equal(new EngineError(ErrorKind.Native, "MIX_Init failed: " + text), result.Error);
            Assert.Equal(Nothing, Sdl.PInvoke.WasInit(0));
            Assert.Null(Sdl.PInvoke.GetHint(DriverVariable));
            Assert.Equal("1", Sdl.PInvoke.GetHint(UnrelatedHint));
            Assert.Empty(_sink.Entries);
        }
        finally
        {
            Sdl.PInvoke.Quit();
        }
    }

    // Every line Create can log. With the environment variable set: the refused hint, then the driver in use. Without it:
    // the subsystem that didn't start.
    [Theory]
    [InlineData(1, "dummy")]
    [InlineData(2, "dummy")]
    [InlineData(1, null)]
    public void Create_LoggerThrows_UndoesTheSteps(int line, string? environmentDriver)
    {
        InvalidOperationException failure = new("clock failure");
        using Logger logger = new(new LoggerOptions { Sinks = [_sink], MinimumLevel = LogLevel.Debug, TimeProvider = new ThrowingClock(line, failure) });
        using OtherSdlUser events = new(SdlInitFlags.Events);
        events.Start();
        using (NativeEnvironmentVariable.Set(DriverVariable, environmentDriver))
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Create(MissingDriver, logger).Dispose()));
        }

        Assert.Equal(line - 1, _sink.Entries.Count);
        Assert.Equal(SdlInitFlags.Events, Sdl.PInvoke.WasInit(0));
        Assert.Null(Sdl.PInvoke.GetHint(DriverVariable));
        Assert.Equal(-1, SdlMixer.PInvoke.GetNumAudioDecoders());

        using IAudioBackend later = Create("dummy");
        Assert.Equal("dummy", Sdl.PInvoke.GetCurrentAudioDriver());
    }

    [Theory]
    [InlineData("null options", typeof(ArgumentNullException))]
    [InlineData("null logger", typeof(ArgumentNullException))]
    [InlineData("empty driver", typeof(ArgumentException))]
    [InlineData("white-space driver", typeof(ArgumentException))]
    [InlineData("disposed logger", typeof(ObjectDisposedException))]
    public void Create_InvalidOptions_ThrowBeforeSdl(string invalid, Type expected)
    {
        Logger disposed = new(new LoggerOptions { Sinks = [] });
        disposed.Dispose();
        SdlAudioBackendOptions? options = invalid switch
        {
            "null options" => null,
            "null logger" => Options("dummy", null!),
            "empty driver" => Options("", _logger),
            "white-space driver" => Options(" \t", _logger),
            _ => Options("dummy", disposed),
        };
        int calls = 0;

        Exception? thrown = Record.Exception(() => SdlAudioBackend.CreateCore(options!, () =>
        {
            // MIX_Init is the first native call; failing it also keeps a regression from leaving a backend behind.
            calls++;
            return 0;
        }, new HeapAllocator()));

        Assert.IsType(expected, thrown);
        Assert.Equal(0, calls);
        if (thrown is ArgumentException argument)
        {
            Assert.Equal("options", argument.ParamName);
        }
    }

    // The null arguments show the order too: the thread and the disposal are checked before them.
    [Theory]
    [InlineData("Name")]
    [InlineData("Codecs")]
    [InlineData("OpenDevice")]
    [InlineData("GetPlaybackDevices")]
    [InlineData("Dispose")]
    public void Members_OtherThreadOrDisposed_Throw(string member)
    {
        using IAudioBackend backend = Create("dummy");
        Action call = member switch
        {
            "Name" => () => _ = backend.Name,
            "Codecs" => () => _ = backend.Codecs,
            "OpenDevice" => () => _ = backend.OpenDevice(default, null!),
            "GetPlaybackDevices" => () => backend.GetPlaybackDevices(null!),
            _ => backend.Dispose,
        };

        Assert.Equal("IAudioBackend." + member, Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call)).ApiName);
        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));

        backend.Dispose();

        _ = Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call));
        if (member != "Dispose")
        {
            _ = Assert.Throws<ObjectDisposedException>(call);
        }
    }

    [Fact]
    public void Members_NullArguments_Throw()
    {
        using IAudioBackend backend = Create("dummy");

        _ = Assert.Throws<ArgumentNullException>("renderer", () => _ = backend.OpenDevice(default, null!));
        _ = Assert.Throws<ArgumentNullException>("destination", () => backend.GetPlaybackDevices(null!));
    }

    [Fact]
    public void GetPlaybackDevices_ClearsTheList()
    {
        using IAudioBackend backend = Create("dummy");
        List<AudioDeviceInfo> devices = [new("Left over", new AudioFormat(48_000, 2))];

        backend.GetPlaybackDevices(devices);

        Assert.Empty(devices);
    }

    [Fact]
    public void CreateDecoder_Unsupported()
    {
        using IAudioBackend backend = Create("dummy");
        AudioDecoderRequest request = new(AudioCodec.Vorbis, 0, 0, new AudioFormat(48_000, 2), default, 0);
        EngineError expected = new(ErrorKind.Unsupported, "The sdl3 backend can't decode Vorbis.");

        Assert.Equal(expected, backend.CreateDecoder(request).Error);
        Assert.Null(ThrownOnAnotherThread(() => Assert.Equal(expected, backend.CreateDecoder(request).Error)));

        backend.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => backend.CreateDecoder(request));
        _ = Assert.IsType<ObjectDisposedException>(ThrownOnAnotherThread(() => backend.CreateDecoder(request)));
    }

    private static SdlAudioBackendOptions Options(string? driver, Logger logger) => new() { Logger = logger, Driver = driver };

    private static Exception? ThrownOnAnotherThread(Action call)
    {
        Exception? thrown = null;
        Thread thread = new(() => thrown = Record.Exception(call)) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish within 30 s.");
        return thrown;
    }

    private IAudioBackend Create(string? driver, Logger? logger = null) => SdlAudioBackend.Create(Options(driver, logger ?? _logger)).Value;

    /// <summary>Another user of SDL in the process: one subsystem from <see cref="Start"/> until its disposal.</summary>
    private sealed class OtherSdlUser(SdlInitFlags subsystem) : IDisposable
    {
        private bool _started;

        public void Start()
        {
            Assert.True(Sdl.PInvoke.InitSubSystem(subsystem) != 0, Sdl.PInvoke.GetError());
            _started = true;
        }

        public void Dispose()
        {
            if (_started)
            {
                Sdl.PInvoke.QuitSubSystem(subsystem);
            }

            if (Sdl.PInvoke.WasInit(0) == 0)
            {
                Sdl.PInvoke.Quit();
            }
        }
    }

    /// <summary>A clock that throws from its N-th reading on (1-based). The logger reads it once per line.</summary>
    private sealed class ThrowingClock(int throwFromCall, Exception exception) : TimeProvider
    {
        private int _calls;

        public override DateTimeOffset GetUtcNow() => ++_calls >= throwFromCall ? throw exception : DateTimeOffset.UnixEpoch;
    }

    private sealed class RecordingSink : ILogSink
    {
        public List<string> Entries { get; } = [];

        public void Write(scoped in LogEntry entry) =>
            Entries.Add($"{entry.Level} {entry.Category}: {Encoding.UTF8.GetString(entry.Message)}");

        public void Flush()
        {
        }
    }
}
