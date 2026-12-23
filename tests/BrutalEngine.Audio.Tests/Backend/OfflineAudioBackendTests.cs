using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests.Backend;

/// <summary>The offline backend with renderers of the test's own. What it says to a codec is in <see cref="BackendContractTests"/>.</summary>
public sealed class OfflineAudioBackendTests
{
    private static readonly AudioFormat _stereo = new(48_000, 2);

    [Fact]
    public void Render_FillsInOrder()
    {
        // The renderer numbers the samples it writes, so a gap, a repeat or a sample left out shows. An empty span makes no call.
        ScriptedRenderer renderer = new();
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        List<float> heard = [];

        foreach (int frames in (int[])[3, 0, 256, 1, 1_000])
        {
            float[] span = new float[frames * 2];
            backend.Render(span);
            heard.AddRange(span);
        }

        Assert.Equal(Enumerable.Range(1, 1_260 * 2).Select(sample => (float)sample), heard);
        Assert.Equal([6, 512, 2, 2_000], renderer.Lengths);
    }

    [Theory]
    [InlineData("never opened", 2, typeof(InvalidOperationException))]
    [InlineData("not started", 2, typeof(InvalidOperationException))]
    [InlineData("device disposed", 2, typeof(InvalidOperationException))]
    [InlineData("backend disposed", 2, typeof(ObjectDisposedException))]
    [InlineData("started", 1, typeof(ArgumentException))]
    [InlineData("started", 513, typeof(ArgumentException))]
    [InlineData("never opened", 0, typeof(InvalidOperationException))]
    [InlineData("not started", 1, typeof(InvalidOperationException))]
    [InlineData("backend disposed", 1, typeof(ObjectDisposedException))]
    public void Render_Misuse_Throws(string state, int length, Type expected)
    {
        // The last three rows have two reasons each: the disposal counts before the state, and the state before the span.
        ScriptedRenderer renderer = new();
        using OfflineAudioBackend backend = new(_stereo);
        if (state != "never opened")
        {
            IAudioDevice device = backend.OpenDevice(default, renderer).Value;
            if (state != "not started")
            {
                device.Start();
            }

            if (state == "device disposed")
            {
                device.Dispose();
            }
        }

        if (state == "backend disposed")
        {
            backend.Dispose();
        }

        Exception? thrown = Record.Exception(() => backend.Render(new float[length]));

        Assert.IsType(expected, thrown);
        Assert.Empty(renderer.Lengths);
        if (thrown is ArgumentException argument)
        {
            Assert.Equal("destination", argument.ParamName);
        }
    }

    [Theory]
    [InlineData(48_000, null, null, 48_000, 256)]
    [InlineData(44_100, null, 1, 44_100, 1)]
    [InlineData(48_000, 22_050, 1_024, 22_050, 1_024)]
    [InlineData(8_000, 192_000, null, 192_000, 256)]
    [InlineData(192_000, 8_000, null, 8_000, 256)]
    public void Format_IsNegotiated(int rate, int? requestedRate, int? requestedFrames, int expectedRate, int expectedFrames)
    {
        using OfflineAudioBackend backend = new(new AudioFormat(rate, 2));

        using IAudioDevice device = backend.OpenDevice(new AudioDeviceRequest(null, requestedRate, requestedFrames), new ScriptedRenderer()).Value;

        Assert.Equal(new AudioFormat(expectedRate, 2), device.Format);
        Assert.Equal(expectedFrames, device.BufferFrames);
        Assert.Equal("offline", device.Name);
        Assert.Equal(AudioDevicePoll.Unchanged, device.Poll());
    }

    [Theory]
    [InlineData(48_000, 1)]
    [InlineData(48_000, 3)]
    [InlineData(7_999, 2)]
    [InlineData(192_001, 2)]
    public void Create_InvalidFormat_Throws(int rate, int channels) =>
        Assert.Throws<ArgumentOutOfRangeException>("format", () => new OfflineAudioBackend(new AudioFormat(rate, channels)));

    [Theory]
    [InlineData(7_999, null)]
    [InlineData(192_001, null)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    public void OpenDevice_InvalidRequest_Throws(int? rate, int? frames)
    {
        // Also while a device is open and for a request with a name: an argument counts before both failures.
        using OfflineAudioBackend backend = new(_stereo);
        AudioDeviceRequest request = new(null, rate, frames);
        Refused(request);
        Assert.False(backend.IsDeviceOpen);

        using IAudioDevice device = backend.OpenDevice(default, new ScriptedRenderer()).Value;
        Refused(request with { DeviceName = "offline" });

        void Refused(AudioDeviceRequest refused) =>
            Assert.Throws<ArgumentOutOfRangeException>("request", () => backend.OpenDevice(refused, new ScriptedRenderer()));
    }

    [Fact]
    public void OneDeviceAtATime()
    {
        ScriptedRenderer first = new();
        ScriptedRenderer second = new();
        using OfflineAudioBackend backend = new(_stereo);
        List<AudioDeviceInfo> devices = [new("Left over", _stereo)];
        backend.GetPlaybackDevices(devices);
        Assert.Empty(devices);
        Assert.False(backend.IsDeviceOpen);
        Assert.Equal(ErrorKind.NotFound, Open("offline", second).Error.Kind);

        IAudioDevice device = Open(null, first).Value;
        Assert.True(backend.IsDeviceOpen);
        Assert.Equal(ErrorKind.Unavailable, Open(null, second).Error.Kind);
        Assert.Equal(ErrorKind.NotFound, Open("offline", second).Error.Kind);

        // The refused opens left the first device as it was.
        device.Start();
        backend.Render(new float[2]);
        Assert.Equal([2], first.Lengths);

        device.Dispose();
        Assert.False(backend.IsDeviceOpen);
        using IAudioDevice next = Open(null, second).Value;

        // The first device is gone for good: a second Dispose doesn't close the one that is open now.
        device.Dispose();
        next.Start();
        backend.Render(new float[4]);
        Assert.Equal([2], first.Lengths);
        Assert.Equal([4], second.Lengths);

        Result<IAudioDevice> Open(string? name, IAudioRenderer renderer) => backend.OpenDevice(new AudioDeviceRequest(name, null, null), renderer);
    }

    [Fact]
    public void Device_Misuse_Throws()
    {
        using OfflineAudioBackend backend = new(_stereo);
        IAudioDevice started = Started(backend, new ScriptedRenderer());
        Assert.Equal("The device has already started.", Assert.Throws<InvalidOperationException>(started.Start).Message);
        started.Dispose();
        using IAudioDevice open = backend.OpenDevice(default, new ScriptedRenderer()).Value;

        // The disposed device is started too: the disposal counts first, also while another device is open.
        _ = Assert.Throws<ObjectDisposedException>(started.Start);
        _ = Assert.Throws<ObjectDisposedException>(() => started.Poll());
    }

    [Fact]
    public void ThrowingRenderer_StaysUsable()
    {
        InvalidTimeZoneException failure = new("renderer failure");
        ScriptedRenderer renderer = new();
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        renderer.During = () => throw failure;
        float[] span = new float[4];

        Assert.Same(failure, Assert.Throws<InvalidTimeZoneException>(() => backend.Render(span)));
        Assert.Equal([1f, 2f, 3f, 4f], span);

        // From another thread too, so nothing of the failed call is still held.
        renderer.During = null;
        float[] after = new float[2];
        Assert.Null(ThrownOnAnotherThread(() => backend.Render(after)));
        Assert.Equal([5f, 6f], after);
        Assert.True(backend.IsDeviceOpen);
    }

    [Theory]
    [InlineData("Render", false, typeof(InvalidOperationException))]
    [InlineData("device", false, typeof(InvalidOperationException))]
    [InlineData("backend", false, typeof(InvalidOperationException))]
    [InlineData("Render", true, typeof(InvalidOperationException))]
    [InlineData("device", true, typeof(WrongThreadException))]
    [InlineData("backend", true, typeof(WrongThreadException))]
    public void CallsFromInsideTheRenderer_Throw(string call, bool onAnotherThread, Type expected)
    {
        // On another thread, the thread counts before the renderer that runs.
        ScriptedRenderer renderer = new();
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        Action inner = call switch
        {
            "Render" => () => backend.Render(new float[2]),
            "device" => device.Dispose,
            _ => backend.Dispose,
        };
        Exception? thrown = null;
        renderer.During = () =>
        {
            // Only once, so that a Render that isn't refused ends too.
            renderer.During = null;
            thrown = Record.Exception(inner);
        };

        Action render = () => backend.Render(new float[2]);
        Assert.Null(onAnotherThread ? ThrownOnAnotherThread(render) : Record.Exception(render));

        Assert.IsType(expected, thrown);
        backend.Render(new float[4]);
        Assert.Equal([2, 4], renderer.Lengths);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_WaitsForARenderOnAnotherThread(bool wholeBackend)
    {
        // The renderer holds its call until this thread is blocked: in Dispose, or, if that didn't wait, in the Join behind it.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1, gateCall: 1);
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        Thread owner = Thread.CurrentThread;
        bool armed = false;
        Thread rendering = new(() => backend.Render(new float[2])) { IsBackground = true };
        Thread gateOpener = new(() =>
        {
            _ = SpinWait.SpinUntil(() => Volatile.Read(ref armed) && (owner.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(30));
            renderer.Gate.Set();
        })
        { IsBackground = true };
        try
        {
            rendering.Start();
            Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            gateOpener.Start();
            Volatile.Write(ref armed, true);

            (wholeBackend ? (IDisposable)backend : device).Dispose();

            renderer.MarkDisposeReturned();
        }
        finally
        {
            renderer.Gate.Set();
            Assert.True(rendering.Join(TimeSpan.FromSeconds(60)), "The render thread didn't finish within 60 s.");
        }

        Assert.True(gateOpener.Join(TimeSpan.FromSeconds(60)), "The gate opener didn't finish within 60 s.");
        Assert.Equal(0, renderer.GateTimeouts);
        Assert.Equal(0, renderer.ResumedAfterDisposeReturned);
        Assert.Equal(1, renderer.Calls);
    }

    [Fact]
    public void SecondRender_WaitsForTheFirst()
    {
        // The first call is held until the second thread is blocked behind it.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1, gateCall: 1);
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        Exception? thrown = null;
        Thread first = new(() => backend.Render(new float[2])) { IsBackground = true };
        Thread second = new(() => thrown = Record.Exception(() => backend.Render(new float[4]))) { IsBackground = true };
        first.Start();
        try
        {
            Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            second.Start();
            Assert.True(SpinWait.SpinUntil(() => (second.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, TimeSpan.FromSeconds(30)));
            Assert.Equal(1, renderer.Calls);
        }
        finally
        {
            renderer.Gate.Set();
            Assert.True(first.Join(TimeSpan.FromSeconds(60)), "The first render didn't finish within 60 s.");
        }

        Assert.True(second.Join(TimeSpan.FromSeconds(60)), "The second render didn't finish within 60 s.");
        Assert.Null(thrown);
        Assert.Equal(2, renderer.Calls);
        Assert.Equal(4, renderer.LastLength);
    }

    [Fact]
    public void Dispose_NoWaitingRenderCallsAfterIt()
    {
        // One render holds the renderer, this thread waits in Dispose, and then a second render waits too. Whichever of the
        // two goes on first, no call may start once Dispose has returned.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1, gateCall: 1);
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, renderer);
        Thread owner = Thread.CurrentThread;
        bool armed = false;
        Thread first = new(() => backend.Render(new float[2])) { IsBackground = true };
        Thread second = new(() => _ = Record.Exception(() => backend.Render(new float[2]))) { IsBackground = true };
        Thread gateOpener = new(() =>
        {
            _ = SpinWait.SpinUntil(() => Volatile.Read(ref armed) && (owner.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(30));
            second.Start();
            _ = SpinWait.SpinUntil(() => (second.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0, TimeSpan.FromSeconds(30));
            renderer.Gate.Set();
        })
        { IsBackground = true };
        first.Start();
        Assert.True(renderer.Rendered.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        gateOpener.Start();
        Volatile.Write(ref armed, true);

        device.Dispose();

        int calls = renderer.Calls;
        Assert.True(gateOpener.Join(TimeSpan.FromSeconds(60)), "The gate opener didn't finish within 60 s.");
        Assert.True(first.Join(TimeSpan.FromSeconds(60)), "The first render didn't finish within 60 s.");
        Assert.True(second.Join(TimeSpan.FromSeconds(60)), "The second render didn't finish within 60 s.");
        Assert.Equal(calls, renderer.Calls);
    }

    [Fact]
    public void Dispose_ClosesTheDevice()
    {
        ScriptedRenderer renderer = new();
        OfflineAudioBackend backend = new(_stereo);
        IAudioDevice device = Started(backend, renderer);

        backend.Dispose();
        backend.Dispose();

        _ = Assert.Throws<ObjectDisposedException>(device.Start);
        _ = Assert.Throws<ObjectDisposedException>(() => device.Poll());
        device.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => backend.Render(new float[2]));
        Assert.Empty(renderer.Lengths);
    }

    // The null arguments show the order too: the thread and the disposal are checked before them.
    [Theory]
    [InlineData("OfflineAudioBackend.Name")]
    [InlineData("OfflineAudioBackend.Codecs")]
    [InlineData("OfflineAudioBackend.IsDeviceOpen")]
    [InlineData("OfflineAudioBackend.OpenDevice")]
    [InlineData("OfflineAudioBackend.GetPlaybackDevices")]
    [InlineData("OfflineAudioBackend.Dispose")]
    [InlineData("IAudioDevice.Format")]
    [InlineData("IAudioDevice.BufferFrames")]
    [InlineData("IAudioDevice.Name")]
    [InlineData("IAudioDevice.Start")]
    [InlineData("IAudioDevice.Poll")]
    [InlineData("IAudioDevice.Dispose")]
    public void Members_OtherThreadOrDisposed_Throw(string member)
    {
        using OfflineAudioBackend backend = new(_stereo);
        using IAudioDevice device = Started(backend, new ScriptedRenderer());
        Action call = member switch
        {
            "OfflineAudioBackend.Name" => () => _ = backend.Name,
            "OfflineAudioBackend.Codecs" => () => _ = backend.Codecs,
            "OfflineAudioBackend.IsDeviceOpen" => () => _ = backend.IsDeviceOpen,
            "OfflineAudioBackend.OpenDevice" => () => _ = backend.OpenDevice(default, null!),
            "OfflineAudioBackend.GetPlaybackDevices" => () => backend.GetPlaybackDevices(null!),
            "OfflineAudioBackend.Dispose" => backend.Dispose,
            "IAudioDevice.Format" => () => _ = device.Format,
            "IAudioDevice.BufferFrames" => () => _ = device.BufferFrames,
            "IAudioDevice.Name" => () => _ = device.Name,
            "IAudioDevice.Start" => device.Start,
            "IAudioDevice.Poll" => () => _ = device.Poll(),
            _ => device.Dispose,
        };

        Assert.Equal(member, Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call)).ApiName);
        Assert.True(backend.IsDeviceOpen);

        backend.Dispose();

        _ = Assert.IsType<WrongThreadException>(ThrownOnAnotherThread(call));
        Type? disposed = member is "OfflineAudioBackend.Dispose" or "IAudioDevice.Dispose" or "IAudioDevice.Format" or "IAudioDevice.BufferFrames" or "IAudioDevice.Name"
            ? null
            : typeof(ObjectDisposedException);
        Assert.Equal(disposed, Record.Exception(call)?.GetType());
    }

    [Fact]
    public void Members_NullArguments_Throw()
    {
        using OfflineAudioBackend backend = new(_stereo);

        _ = Assert.Throws<ArgumentNullException>("renderer", () => _ = backend.OpenDevice(default, null!));
        _ = Assert.Throws<ArgumentNullException>("destination", () => backend.GetPlaybackDevices(null!));
        Assert.Equal("offline", backend.Name);
        Assert.Equal(AudioCodecs.None, backend.Codecs);
    }

    [Fact]
    public void Render_DoesNotAllocate()
    {
        // Another backend warms the code up, so that the first call after Start is measured too.
        using RecordingRenderer renderer = new(channels: 2, signalAfter: 1);
        float[] span = new float[512];
        _ = Allocated(10);

        Assert.Equal(0, Allocated(1_000));
        Assert.Equal(1_010, renderer.Calls);

        long Allocated(int times)
        {
            using OfflineAudioBackend backend = new(_stereo);
            using IAudioDevice device = Started(backend, renderer);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < times; i++)
            {
                backend.Render(span);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static IAudioDevice Started(OfflineAudioBackend backend, IAudioRenderer renderer)
    {
        IAudioDevice device = backend.OpenDevice(default, renderer).Value;
        device.Start();
        return device;
    }

    private static Exception? ThrownOnAnotherThread(Action call)
    {
        Exception? thrown = null;
        Thread thread = new(() => thrown = Record.Exception(call)) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish within 30 s.");
        return thrown;
    }

    /// <summary>Numbers the samples it writes from 1 on, notes the length of each call, and then does what the test asks for.</summary>
    private sealed class ScriptedRenderer : IAudioRenderer
    {
        private int _sample;

        public List<int> Lengths { get; } = [];

        public Action? During { get; set; }

        public void Render(Span<float> destination)
        {
            Lengths.Add(destination.Length);
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] = ++_sample;
            }

            During?.Invoke();
        }
    }
}
