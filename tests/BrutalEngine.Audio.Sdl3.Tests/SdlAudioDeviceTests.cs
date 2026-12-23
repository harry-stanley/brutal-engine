using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
/// The playback device on SDL's <c>dummy</c> driver, which plays nothing and calls back as fast as it can here, and on its
/// <c>disk</c> driver, which writes to a file.
/// </summary>
[Collection(SdlNativeTests.Name)]
public sealed unsafe class SdlAudioDeviceTests : IDisposable
{
    private const string MissingDriver = "brutalengine-missing-driver";
    private const uint DefaultDevice = 0xFFFF_FFFF;
    private const string PeriodHint = Sdl.Constants.HintAudioDeviceSampleFrames;

    private readonly RecordingSink _sink = new();
    private readonly FailingClock _clock = new();
    private readonly Logger _logger;
    private readonly FailingAllocator _heap = new();
    private readonly TrackingAllocator _allocator;
    private IAudioBackend? _backend;

    // Decides over the device's SDL calls: the call, and whether it really succeeded.
    private Func<string, bool, bool>? _outcome;

    public SdlAudioDeviceTests()
    {
        _allocator = new TrackingAllocator(_heap, "SDL audio device");
        _logger = new Logger(new LoggerOptions { Sinks = [_sink], MinimumLevel = LogLevel.Warning, TimeProvider = _clock });
    }

    // Closes the device too, when a failed test left it open. SDL stops with its last user, which clears the hints.
    public void Dispose()
    {
        _backend?.Dispose();
        _logger.Dispose();
        _allocator.ThrowIfLeaks();
    }

    // SDL's own periods: 1,024 frames up to 48,000 Hz and 4,096 above 96,000, at 44,100 Hz or more. The dummy driver prefers
    // 44,100 Hz, unless another user of SDL has opened the device with more. A period in the request goes to SDL as a hint,
    // which is gone again once the device is open. BufferFrames is the period in frames of Format's rate, rounded up.
    [Theory]
    [InlineData(8_000, null, null, 8_000, 186)]
    [InlineData(8_000, 64, null, 8_000, 12)]
    [InlineData(22_050, null, null, 22_050, 512)]
    [InlineData(48_000, null, null, 48_000, 1024)]
    [InlineData(192_000, null, null, 192_000, 4096)]
    [InlineData(null, null, null, 44_100, 1024)]
    [InlineData(null, null, 384_000, 48_000, 512)]
    [InlineData(48_000, 1, null, 48_000, 1)]
    [InlineData(48_000, 64, null, 48_000, 64)]
    [InlineData(48_000, 8_192, null, 48_000, 8_192)]
    public void Open_RateAndBuffer(int? asked, int? askedFrames, int? otherUser, int rate, int bufferFrames)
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
            using IAudioDevice device = backend.OpenDevice(new(null, asked, askedFrames), new TestRenderer()).Value;

            Assert.Equal(new AudioFormat(rate, 2), device.Format);
            Assert.Equal(bufferFrames, device.BufferFrames);
            Assert.Equal(Sdl.PInvoke.GetAudioDeviceName(DefaultDevice), device.Name);
            Assert.NotEmpty(device.Name);
            Assert.Null(Sdl.PInvoke.GetHint(PeriodHint));
        }
        finally
        {
            Sdl.PInvoke.CloseAudioDevice(other);
        }
    }

    // SDL's buffer size is an int in bytes: int.MaxValue frames don't open, and other large numbers wrap to a short buffer.
    [Theory]
    [InlineData(8_192)]
    [InlineData(8_193)]
    [InlineData(int.MaxValue)]
    public void LongPeriod_PlaysAs8192Frames(int asked)
    {
        TestRenderer renderer = new();
        using IAudioDevice device = Create("dummy", period: null).OpenDevice(new(null, 48_000, asked), renderer).Value;
        Assert.Equal(8_192, device.BufferFrames);

        device.Start();
        renderer.WaitForCalls(20);

        Assert.Equal("8192", renderer.FirstFrames(1));
    }

    // Whoever set it and with whatever priority: SDL uses that value, and it is still there afterwards.
    [Theory]
    [InlineData("environment", 64)]
    [InlineData("Default", 64)]
    [InlineData("Normal", 64)]
    [InlineData("Normal", 1000)]
    [InlineData("Override", 64)]
    public void PeriodHint_OfAnotherUser_Stays(string setBy, int asked)
    {
        IAudioBackend backend = Create("dummy", period: null);
        using var variable = NativeEnvironmentVariable.Set(PeriodHint, setBy == "environment" ? "1000" : null);
        if (setBy != "environment")
        {
            Assert.NotEqual(0, Sdl.PInvoke.SetHintWithPriority(PeriodHint, "1000", Enum.Parse<SdlHintPriority>(setBy)));
        }

        using IAudioDevice device = backend.OpenDevice(new(null, null, asked), new TestRenderer()).Value;

        Assert.Equal((1000, "1000"), (device.BufferFrames, Sdl.PInvoke.GetHint(PeriodHint)));
    }

    [Theory]
    [InlineData(1024, 48_000, 48_000, 64, 1024)]
    [InlineData(1024, 48_000, 22_050, 64, 471)]
    [InlineData(1024, 44_100, 192_000, null, 4459)]
    [InlineData(int.MaxValue, 8_000, 192_000, null, int.MaxValue)]
    [InlineData(0, 48_000, 8_000, 64, 64)]
    [InlineData(0, 48_000, 8_000, 8_193, 8_192)]
    [InlineData(0, 48_000, 8_000, null, 0)]
    [InlineData(1024, 0, 8_000, 64, 64)]
    public void ChooseBufferFrames_Table(int reported, int reportedRate, int rate, int? requested, int expected) =>
        Assert.Equal(expected, SdlAudioDevice.ChooseBufferFrames(reported, reportedRate, rate, requested));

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
        Assert.Equal(first is null ? 0 : 1, _allocator.TotalAllocationCount);
        if (first is not null)
        {
            renderer.WaitForCalls(renderer.Calls + 3);
        }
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
        Assert.Equal(0, _allocator.TotalAllocationCount);
        Assert.Equal(driver == "dummy", backend.OpenDevice(new(null, null, 1), new TestRenderer()).IsSuccess);
    }

    // The disk driver can't make a file in a folder that doesn't exist, so SDL's open really fails.
    [Fact]
    public void Open_DriverRefuses_LeavesNothing()
    {
        IAudioBackend backend = Create("disk", period: null);
        SetHint(Sdl.Constants.HintAudioDiskOutputFile, "/brutalengine-no-such-folder/audio.raw");

        EngineError error = backend.OpenDevice(new(null, null, 64), new TestRenderer()).Error;

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.StartsWith("SDL_OpenAudioDeviceStream failed: ", error.Message, StringComparison.Ordinal);
        Assert.Contains("brutalengine-no-such-folder", error.Message, StringComparison.Ordinal);
        Assert.Equal((1, 0), (_allocator.TotalAllocationCount, _allocator.LiveAllocationCount));

        Assert.Null(Sdl.PInvoke.GetHint(PeriodHint));

        // The refused open doesn't count as the backend's device, and leaves no handle, which would keep the renderer.
        AssertCollected(FailToOpen(backend, "SDL_OpenAudioDeviceStream", null));
    }

    // Each step after its real call went well, so everything it made is there to be undone: the memory, the handle, which
    // would keep the renderer, SDL's device, which has its own format back once it is closed, and the hint.
    [Theory]
    [InlineData("memory", true)]
    [InlineData("SDL_OpenAudioDeviceStream", false)]
    [InlineData("SDL_OpenAudioDeviceStream", true)]
    [InlineData("SDL_GetAudioStreamDevice", false)]
    [InlineData("SDL_GetAudioStreamDevice", true)]
    [InlineData("SDL_GetAudioDeviceFormat", false)]
    [InlineData("SDL_GetAudioDeviceFormat", true)]
    [InlineData("SDL_GetAudioDeviceName", false)]
    [InlineData("SDL_GetAudioDeviceName", true)]
    public void FailedStep_LeavesNothing(string step, bool throws)
    {
        InvalidOperationException failure = new("scripted");
        bool fails = true;
        _outcome = (call, succeeded) => succeeded && (!fails || call != step || (throws ? throw failure : false));
        _heap.Failure = step == "memory" ? failure : null;
        IAudioBackend backend = Create("dummy", period: null);

        WeakReference renderer = FailToOpen(backend, step, throws ? failure : null);

        Assert.Equal(0, _allocator.LiveAllocationCount);
        Assert.Null(Sdl.PInvoke.GetHint(PeriodHint));

        // Sound: SDL fills in the spec, a local of this frame, during the call, and takes NULL for the period.
        SdlAudioSpec spec = default;
        Assert.NotEqual(0, Sdl.PInvoke.GetAudioDeviceFormat(DefaultDevice, &spec, null));
        Assert.Equal(SdlAudioFormat.S16le, spec.format);
        AssertCollected(renderer);

        fails = false;
        _heap.Failure = null;
        using IAudioDevice device = backend.OpenDevice(new(null, null, 64), new TestRenderer()).Value;
        Assert.Equal(64, device.BufferFrames);
        Assert.Empty(_sink.Entries);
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
        renderer.WaitForCalls(1);

        backend.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(() => _ = device.Poll());
        Assert.Equal(0, _allocator.LiveAllocationCount);
        device.Dispose();
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(0));
    }

    // Nothing holds a closed device: neither the handle SDL found it by nor the backend.
    [Fact]
    public void OpenAndDispose_ManyTimes()
    {
        IAudioBackend backend = Create("dummy");
        var closed = new WeakReference[50];
        for (int i = 0; i < closed.Length; i++)
        {
            closed[i] = OpenStartAndDispose(backend);
        }

        Assert.Equal((50, 0), (_allocator.TotalAllocationCount, _allocator.LiveAllocationCount));
        AssertCollected(closed);
    }

    // SDL's first request is one period at the renderer's rate, 1,024 frames of 48,000 Hz being 512 of 24,000: rounded up to
    // whole blocks of 256 frames, in calls of at most 8,192.
    [Theory]
    [InlineData(48_000, 64, "256")]
    [InlineData(48_000, 256, "256")]
    [InlineData(48_000, 257, "512")]
    [InlineData(48_000, 8_192, "8192")]
    [InlineData(48_000, 20_000, "8192 8192 3840")]
    [InlineData(22_050, 1_024, "512")]
    [InlineData(192_000, 1_024, "1024")]
    public void Started_CallsTheRenderer(int sampleRate, int period, string firstFrames)
    {
        TestRenderer renderer = new();
        using IAudioDevice device = Create("dummy", period).OpenDevice(new(null, sampleRate, null), renderer).Value;

        // SDL's thread runs from the open on.
        Assert.False(TestContext.Current.CancellationToken.WaitHandle.WaitOne(20));
        Assert.Equal(0, renderer.Calls);

        device.Start();
        renderer.WaitForCalls(20);

        Assert.Equal(firstFrames, renderer.FirstFrames(firstFrames.Split(' ').Length));
        Assert.Equal(0, renderer.WrongLengths);
        Assert.NotEqual(Environment.CurrentManagedThreadId, renderer.ThreadId);
    }

    [Fact]
    public void Dispose_WaitsForTheCallback()
    {
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim gate = new();
        using ManualResetEventSlim disposed = new();
        SdlAudioDevice? device = null;
        bool stillHeld = false;
        bool left = false;

        // Read here, because SDL's thread has no test context.
        CancellationToken cancelled = TestContext.Current.CancellationToken;
        TestRenderer renderer = new(_ =>
        {
            if (!entered.IsSet)
            {
                entered.Set();
                bool opened = gate.Wait(TimeSpan.FromSeconds(30), cancelled);

                // By now the owner thread is in Dispose: what this call still uses must be there.
                stillHeld = opened && HandleOf(device!).IsAllocated && _allocator.LiveAllocationCount == 1;
                Volatile.Write(ref left, true);
            }
        });
        device = (SdlAudioDevice)Create("dummy").OpenDevice(default, renderer).Value;
        device.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(30), cancelled));

        // Opens the gate when Dispose has come back too early, or else after a time in which it would have.
        Thread opener = new(() =>
        {
            _ = disposed.Wait(200);
            gate.Set();
        });
        opener.Start();
        device.Dispose();
        bool leftBefore = Volatile.Read(ref left);
        disposed.Set();
        Assert.True(opener.Join(TimeSpan.FromSeconds(30)));
        cancelled.ThrowIfCancellationRequested();

        Assert.True(leftBefore, "Dispose returned while the renderer was still running.");
        Assert.True(stillHeld, "Dispose freed the handle or the memory while the renderer was still running.");
        int calls = renderer.Calls;
        Assert.False(TestContext.Current.CancellationToken.WaitHandle.WaitOne(20));
        Assert.Equal(calls, renderer.Calls);
    }

    // Read inside the renderer, so the window holds 10,000 whole callbacks: a period of 256 frames makes one call each. The
    // second call opens it, because the first one attaches SDL's thread to the runtime and compiles.
    [Fact]
    public void Callbacks_DoNotAllocate()
    {
        const int First = 2;
        const int Last = First + 10_000;
        int calls = 0;
        long before = -1;
        long after = -1;
        TestRenderer renderer = new(_ =>
        {
            calls++;
            if (calls == First)
            {
                before = GC.GetAllocatedBytesForCurrentThread();
            }
            else if (calls == Last)
            {
                Volatile.Write(ref after, GC.GetAllocatedBytesForCurrentThread());
            }
        });
        using IAudioDevice device = Create("dummy").OpenDevice(new(null, 48_000, null), renderer).Value;
        device.Start();

        TestRenderer.WaitUntil(() => Volatile.Read(ref after) >= 0, "10,000 callbacks");

        Assert.Equal(0, after - before);
    }

    // 1,000 frames aren't a whole number of blocks, so what one call leaves over has to come first in the next.
    [Fact]
    public void DiskDriver_WritesWhatWasRendered()
    {
        long rendered = 0;
        TestRenderer renderer = new(destination => WriteRamp(destination, ref rendered));

        float[] file = PlayToFile(renderer, (_, _) => renderer.WaitForCalls(40));

        // The silence is what SDL wrote before Start.
        int start = Array.FindIndex(file, sample => sample != 0f);
        Assert.True(start >= 0 && file.Length - start >= 20 * 1024 * 2, $"{file.Length} samples, sound from {start} on");
        for (int i = start; i < file.Length; i++)
        {
            Assert.True(file[i] == Ramp(i - start), $"Sample {i - start} of the ramp is {file[i]}.");
        }
    }

    // What a call leaves over serves the next ones, so SDL never holds a whole block more than it has played.
    [Fact]
    public void DiskDriver_LessThanOneBlockWaits()
    {
        long rendered = 0;
        TestRenderer renderer = new(destination => WriteRamp(destination, ref rendered));

        float[] file = PlayToFile(renderer, (_, _) => renderer.WaitForCalls(40), period: 64);

        int start = Array.FindIndex(file, sample => sample != 0f);
        Assert.InRange(rendered - (file.Length - start), 0, (256 * 2) - 1);
    }

    // The renderer isn't called again, the process lives, what it had written before is still played, and the first poll
    // says why the rest is silent.
    [Fact]
    public void ThrowingRenderer_IsReportedOnce()
    {
        long rendered = 0;
        TestRenderer renderer = null!;
        renderer = new TestRenderer(destination =>
        {
            WriteRamp(destination, ref rendered);
            if (renderer.Calls == 3)
            {
                throw new InvalidOperationException("renderer failure");
            }
        });

        float[] file = PlayToFile(renderer, (device, path) =>
        {
            renderer.WaitForCalls(3);
            long length = new FileInfo(path).Length;
            TestRenderer.WaitUntil(() => new FileInfo(path).Length >= length + (1 << 18), "256 KiB more in the file");
            Assert.Empty(_sink.Entries);
            Assert.Equal(AudioDevicePoll.Unchanged, device.Poll());
            string line = Assert.Single(_sink.Entries);
            Assert.StartsWith("Error Audio: The audio device 'System audio playback device' plays silence from now on, because the renderer threw: "
                + "System.InvalidOperationException: renderer failure", line, StringComparison.Ordinal);
            _ = device.Poll();
            _ = Assert.Single(_sink.Entries);
        });

        Assert.Equal(3, renderer.Calls);
        int start = Array.FindIndex(file, sample => sample != 0f);
        Assert.True(start >= 0);
        for (int i = start; i < file.Length; i++)
        {
            float expected = i - start < 2 * 1024 * 2 ? Ramp(i - start) : 0f;
            Assert.True(file[i] == expected, $"Sample {i - start} is {file[i]}, not {expected}.");
        }
    }

    // An exception's text is the renderer's code too. It is cut to 2,048 characters.
    [Theory]
    [InlineData("throws")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("long")]
    [InlineData("longest")]
    public void ThrowingRenderer_TextIsBounded(string text)
    {
        TestRenderer renderer = new(_ => throw new HostileException(text));
        using IAudioDevice device = Create("dummy").OpenDevice(default, renderer).Value;
        device.Start();
        TestRenderer.WaitUntil(() => device.Poll() != AudioDevicePoll.Unchanged || _sink.Entries.Count > 0, "the report");

        string expected = text switch
        {
            "long" or "longest" => new string('x', 2048),
            _ => typeof(HostileException).ToString(),
        };
        Assert.EndsWith("the renderer threw: " + expected, Assert.Single(_sink.Entries), StringComparison.Ordinal);
    }

    // Three refused chunks in one line, however often the device is polled, and the renderer is called on.
    [Fact]
    public void RefusedChunks_AreReportedOnce()
    {
        int puts = 0;
        _outcome = (call, succeeded) => succeeded && (call != "SDL_PutAudioStreamData" || ++puts > 3);
        TestRenderer renderer = new();
        using IAudioDevice device = Create("dummy", 20_000).OpenDevice(new(null, 48_000, null), renderer).Value;
        device.Start();
        renderer.WaitForCalls(10);

        Assert.Equal("8192 8192 3840", renderer.FirstFrames(3));
        Assert.Equal(AudioDevicePoll.Unchanged, device.Poll());
        _ = device.Poll();

        Assert.Equal(["Error Audio: SDL refused 3 chunks of sound for the audio device 'System audio playback device', which played silence instead."], _sink.Entries);
    }

    // Both can happen before one poll, and each has its line.
    [Fact]
    public void RefusedChunkAndException_AreBothReported()
    {
        _outcome = (call, succeeded) => succeeded && call != "SDL_PutAudioStreamData";
        using IAudioDevice device = PlayUntilTheSecondCallThrows();

        _ = device.Poll();
        _ = device.Poll();

        Assert.Collection(
            _sink.Entries,
            line => Assert.Contains("because the renderer threw: ", line, StringComparison.Ordinal),
            line => Assert.Contains("SDL refused 1 chunks", line, StringComparison.Ordinal));
    }

    // The exception is forgotten only once its line is out.
    [Fact]
    public void Poll_LogThrows_ReportsAtTheNextPoll()
    {
        using IAudioDevice device = PlayUntilTheSecondCallThrows();
        _clock.Failure = new InvalidOperationException("no time");

        Assert.Same(_clock.Failure, Assert.Throws<InvalidOperationException>(() => _ = device.Poll()));
        _clock.Failure = null;
        _ = device.Poll();

        Assert.Contains("because the renderer threw: ", Assert.Single(_sink.Entries), StringComparison.Ordinal);
    }

    [Fact]
    public void Start_SdlRefuses_IsLogged()
    {
        _outcome = (call, succeeded) => succeeded && call != "SDL_ResumeAudioStreamDevice";
        using IAudioDevice device = Create("dummy").OpenDevice(default, new TestRenderer()).Value;

        device.Start();

        Assert.StartsWith("Error Audio: The audio device 'System audio playback device' didn't start, so it plays nothing: SDL_ResumeAudioStreamDevice failed",
            Assert.Single(_sink.Entries), StringComparison.Ordinal);
        _ = Assert.Throws<InvalidOperationException>(device.Start);
    }

    private static float Ramp(long sample) => ((sample % 32_767) + 1) / 65_536f;

    private static void WriteRamp(Span<float> destination, ref long rendered)
    {
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = Ramp(rendered++);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_failure")]
    private static extern ref Exception? FailureOf(SdlAudioDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_self")]
    private static extern ref GCHandle HandleOf(SdlAudioDevice device);

    private static void AssertCollected(params WeakReference[] references)
    {
        for (int i = 0; i < 10 && Array.Exists(references, reference => reference.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.DoesNotContain(references, reference => reference.IsAlive);
    }

    // A method of its own, so that no local of the caller's keeps the renderer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FailToOpen(IAudioBackend backend, string step, Exception? failure)
    {
        TestRenderer renderer = new();
        AudioDeviceRequest request = new(null, null, 64);
        if (failure is not null)
        {
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => _ = backend.OpenDevice(request, renderer)));
        }
        else
        {
            EngineError error = backend.OpenDevice(request, renderer).Error;
            Assert.Equal(ErrorKind.Unavailable, error.Kind);
            Assert.StartsWith(step + " failed", error.Message, StringComparison.Ordinal);
        }

        return new WeakReference(renderer);
    }

    // A method of its own, so that no local of the caller's keeps the device.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenStartAndDispose(IAudioBackend backend)
    {
        TestRenderer renderer = new();
        IAudioDevice device = backend.OpenDevice(default, renderer).Value;
        device.Start();
        renderer.WaitForCalls(1);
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

    // Plays through the disk driver until the test has what it needs, and returns what the closed file holds.
    private float[] PlayToFile(TestRenderer renderer, Action<IAudioDevice, string> wait, int period = 1000)
    {
        string path = Path.Combine(Path.GetTempPath(), $"brutalengine-audio-{Guid.NewGuid():N}.raw");
        try
        {
            IAudioBackend backend = Create("disk", period);
            SetHint(Sdl.Constants.HintAudioDiskOutputFile, path);
            using (IAudioDevice device = backend.OpenDevice(new(null, 48_000, null), renderer).Value)
            {
                device.Start();
                wait(device, path);
            }

            return MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(path)).ToArray();
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Waits until the device has the exception, not only until the renderer has thrown it.
    private IAudioDevice PlayUntilTheSecondCallThrows()
    {
        TestRenderer renderer = null!;
        renderer = new TestRenderer(_ =>
        {
            if (renderer.Calls == 2)
            {
                throw new InvalidOperationException("renderer failure");
            }
        });
        IAudioDevice device = Create("dummy").OpenDevice(default, renderer).Value;
        device.Start();
        TestRenderer.WaitUntil(() => FailureOf((SdlAudioDevice)device) is not null, "the exception");
        return device;
    }

    // The period is SDL's hint: a short one also makes SDL close the device quickly, because it lets two periods play out.
    private IAudioBackend Create(string driver, int? period = 256)
    {
        SetHint(Sdl.Constants.HintAudioDummyTimescale, "0");
        SetHint(Sdl.Constants.HintAudioDiskTimescale, "0.1");
        if (period is { } frames)
        {
            SetHint(PeriodHint, FormattableString.Invariant($"{frames}"));
        }

        _backend = SdlAudioBackend.CreateCore(new SdlAudioBackendOptions { Logger = _logger, Driver = driver }, SdlMixer.PInvoke.Init, _allocator, _outcome).Value;
        return _backend;
    }

    private sealed class FailingClock : TimeProvider
    {
        public Exception? Failure { get; set; }

        public override DateTimeOffset GetUtcNow() => Failure is null ? DateTimeOffset.UnixEpoch : throw Failure;
    }

    private sealed class HostileException(string text) : Exception
    {
        public override string ToString() => text switch
        {
            "null" => null!,
            "empty" => "",
            "long" => new string('x', 2048) + "y",
            "longest" => new string('x', 2048),
            _ => throw new InvalidOperationException("no text"),
        };
    }
}
