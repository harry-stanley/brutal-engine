using System;
using System.Collections.Generic;
using System.Threading;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Backend;

/// <summary>
/// A backend that plays nothing: the caller pulls the sound into memory with <see cref="Render"/>, as fast as it likes. For
/// tests, tools and bounces to a file (docs/design/audio.md section 2, "The backend interface").
/// </summary>
/// <remarks>
/// <para>
/// It has one device, <c>offline</c>, which isn't in the list of playback devices, and only one may be open at a time. The
/// device never calls its renderer by itself: each <see cref="Render"/> makes one call. It decodes nothing.
/// </para>
/// <para>
/// <b>Threads:</b> every member belongs to the owner thread, the one that created the backend, and so do the device's. Only
/// <see cref="Render"/> and <see cref="CreateDecoder"/> may be called on any thread. The checks that throw come
/// in this order: the thread, the disposal, the state, the arguments.
/// </para>
/// <para>
/// <b>From inside the renderer,</b> <see cref="Render"/> and the <see cref="IDisposable.Dispose"/> of the device and of the
/// backend throw <see cref="InvalidOperationException"/> and change nothing: they would have to wait for the call they are
/// made from.
/// </para>
/// </remarks>
public sealed class OfflineAudioBackend : IAudioBackend
{
    private const int Channels = 2;
    private const int DefaultBufferFrames = 256;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly int _sampleRate;

    // Held while the renderer runs, so that a Dispose on the owner thread waits for a Render on another one.
    private readonly Lock _rendering = new();

    // The open device; changed on the owner thread, under the lock.
    private Device? _device;

    // Volatile, because CreateDecoder reads it without the lock.
    private volatile bool _disposed;

    /// <summary>Creates the backend, without a device. The calling thread becomes its owner thread.</summary>
    /// <param name="format">
    /// What the device renders: 2 channels, and a rate from 8,000 to 192,000 Hz, which counts when a request names none.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> breaks one of these rules.</exception>
    public OfflineAudioBackend(AudioFormat format)
    {
        if (format.Channels != Channels)
        {
            throw new ArgumentOutOfRangeException(nameof(format), format.Channels, "The offline backend renders 2 channels.");
        }

        if (!IsRate(format.SampleRate))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format.SampleRate, "The sample rate must be from 8,000 to 192,000 Hz.");
        }

        _sampleRate = format.SampleRate;
    }

    /// <summary>The backend's name, <c>offline</c>.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public string Name
    {
        get
        {
            ThrowIfUnusable("OfflineAudioBackend.Name");
            return "offline";
        }
    }

    /// <summary>The codecs the backend decodes: <see cref="AudioCodecs.None"/>.</summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public AudioCodecs Codecs
    {
        get
        {
            ThrowIfUnusable("OfflineAudioBackend.Codecs");
            return AudioCodecs.None;
        }
    }

    /// <summary>Whether a device is open, started or not.</summary>
    /// <value><see langword="true"/> from a successful <see cref="OpenDevice"/> until that device is disposed.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public bool IsDeviceOpen
    {
        get
        {
            ThrowIfUnusable("OfflineAudioBackend.IsDeviceOpen");
            return _device is not null;
        }
    }

    /// <summary>Opens the device. It renders once it has started, and only in <see cref="Render"/>.</summary>
    /// <param name="request">
    /// The sample rate, from 8,000 to 192,000 Hz, or <see langword="null"/> for the backend's; and the period, 1 frame or
    /// more, or <see langword="null"/> for 256. The period is only reported: each <see cref="Render"/> has its own length.
    /// </param>
    /// <param name="renderer">What fills the memory. Borrowed until the device is disposed.</param>
    /// <returns>
    /// The device, owned by the caller; or <see cref="ErrorKind.NotFound"/> when the request names a device, because none is
    /// listed; or <see cref="ErrorKind.Unavailable"/> while another device is open.
    /// </returns>
    /// <remarks>Owner thread. Allocates.</remarks>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The sample rate or the period in <paramref name="request"/> is out of range.</exception>
    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer)
    {
        ThrowIfUnusable("OfflineAudioBackend.OpenDevice");
        ArgumentNullException.ThrowIfNull(renderer);
        int sampleRate = request.SampleRate ?? _sampleRate;
        int bufferFrames = request.BufferFrames ?? DefaultBufferFrames;
        if (!IsRate(sampleRate))
        {
            throw new ArgumentOutOfRangeException(nameof(request), sampleRate, "AudioDeviceRequest.SampleRate must be from 8,000 to 192,000 Hz, or null.");
        }

        if (bufferFrames < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), bufferFrames, "AudioDeviceRequest.BufferFrames must be 1 or more, or null.");
        }

        if (request.DeviceName is not null)
        {
            return new EngineError(ErrorKind.NotFound, "The offline backend lists no playback devices; its device opens without a name.");
        }

        if (_device is not null)
        {
            return new EngineError(ErrorKind.Unavailable, "The offline backend's device is already open.");
        }

        Device device = new(this, renderer, new AudioFormat(sampleRate, Channels), bufferFrames);
        lock (_rendering)
        {
            _device = device;
        }

        return new Result<IAudioDevice>(device);
    }

    /// <summary>Clears the list and adds nothing: the device opens without a name.</summary>
    /// <param name="destination">The list to clear.</param>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <see langword="null"/>.</exception>
    public void GetPlaybackDevices(List<AudioDeviceInfo> destination)
    {
        ThrowIfUnusable("OfflineAudioBackend.GetPlaybackDevices");
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
    }

    /// <summary>Makes no decoder: every codec is <see cref="ErrorKind.Unsupported"/>. Any thread.</summary>
    /// <param name="request">What to decode; only its codec is read, for the message.</param>
    /// <returns>The error, which names the codec.</returns>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new EngineError(ErrorKind.Unsupported, $"The offline backend can't decode {request.Codec}.");
    }

    /// <summary>
    /// Has the open device's renderer fill the whole span, in one call on the calling thread. The next call goes on where
    /// this one ended.
    /// </summary>
    /// <param name="destination">
    /// Whole frames of interleaved 32-bit float samples, left before right. An empty span does nothing: the renderer isn't
    /// called.
    /// </param>
    /// <remarks>
    /// <para>
    /// Any thread: the calling one is the audio thread for the length of the call, and the rules of
    /// <see cref="IAudioRenderer.Render"/> hold on it. One call at a time: a second one waits for the first, and so does the
    /// <see cref="IDisposable.Dispose"/> of the device or the backend.
    /// </para>
    /// <para>
    /// An exception the renderer throws comes out of this call, and the device stays open and started. What it had written
    /// until then is in the span. Allocates nothing itself, unless it has to wait for another call.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// No device is open, or it hasn't started, or the call comes from inside the renderer.
    /// </exception>
    /// <exception cref="ArgumentException">The length of <paramref name="destination"/> is odd, so it isn't whole frames.</exception>
    public void Render(Span<float> destination)
    {
        ThrowIfRendering();
        lock (_rendering)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_device is not { IsStarted: true } device)
            {
                throw new InvalidOperationException(_device is null ? "No device is open." : "The device hasn't started.");
            }

            if (destination.Length % Channels != 0)
            {
                throw new ArgumentException("The span must hold whole frames of 2 samples.", nameof(destination));
            }

            if (!destination.IsEmpty)
            {
                device.Renderer.Render(destination);
            }
        }
    }

    /// <summary>
    /// Closes the open device, if there is one, and ends the backend. It waits for a <see cref="Render"/> that runs on
    /// another thread; no call of the renderer starts after it. A second call does nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    /// <exception cref="InvalidOperationException">The call comes from inside the renderer. Nothing is disposed.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("OfflineAudioBackend.Dispose");
        ThrowIfRendering();
        lock (_rendering)
        {
            _device = null;
            _disposed = true;
        }
    }

    private static bool IsRate(int sampleRate) => sampleRate is >= AudioClip.MinSampleRate and <= AudioClip.MaxSampleRate;

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    // The lock lets its own thread in again, so without this a call from the renderer would close the device under it.
    private void ThrowIfRendering()
    {
        if (_rendering.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException("The renderer can't render again or dispose the device or the backend while it renders.");
        }
    }

    // Open while it is its backend's device: closing it, by its own Dispose or the backend's, only takes it out there.
    private sealed class Device(OfflineAudioBackend backend, IAudioRenderer renderer, AudioFormat format, int bufferFrames) : IAudioDevice
    {
        // Written under the lock by the owner thread, and read under it by Render.
        internal bool IsStarted { get; private set; }

        internal IAudioRenderer Renderer => renderer;

        public AudioFormat Format => OnOwner(format, "IAudioDevice.Format");

        public int BufferFrames => OnOwner(bufferFrames, "IAudioDevice.BufferFrames");

        public string Name => OnOwner("offline", "IAudioDevice.Name");

        public void Start()
        {
            ThrowIfUnusable("IAudioDevice.Start");
            if (IsStarted)
            {
                throw new InvalidOperationException("The device has already started.");
            }

            lock (backend._rendering)
            {
                IsStarted = true;
            }
        }

        public AudioDevicePoll Poll()
        {
            ThrowIfUnusable("IAudioDevice.Poll");
            return AudioDevicePoll.Unchanged;
        }

        public void Dispose()
        {
            backend._owner.ThrowIfNotCurrentThread("IAudioDevice.Dispose");
            if (backend._device != this)
            {
                return;
            }

            backend.ThrowIfRendering();
            lock (backend._rendering)
            {
                backend._device = null;
            }
        }

        private T OnOwner<T>(T value, string apiName)
        {
            backend._owner.ThrowIfNotCurrentThread(apiName);
            return value;
        }

        private void ThrowIfUnusable(string apiName)
        {
            backend._owner.ThrowIfNotCurrentThread(apiName);
            ObjectDisposedException.ThrowIf(backend._device != this, this);
        }
    }
}
