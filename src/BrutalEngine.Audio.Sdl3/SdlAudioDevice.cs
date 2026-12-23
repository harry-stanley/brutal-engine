using System;
using Brutal.SdlApi;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The system's default playback device, opened as an SDL audio stream (docs/design/audio.md section 6, "The default device
/// and its format").
/// </summary>
/// <remarks>
/// <para>
/// <b>Threads:</b> every member belongs to the owner thread, the one that opened the device.
/// </para>
/// <para>
/// <b>Ownership:</b> it owns the SDL stream. Destroying that closes SDL's device too.
/// </para>
/// </remarks>
internal sealed unsafe class SdlAudioDevice : IAudioDevice
{
    private const int Channels = 2;
    private const int FallbackRate = 48_000;

    // SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK (SDL_audio.h). BRUTAL has no name for it.
    private const uint DefaultDevice = 0xFFFF_FFFF;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly SdlAudioSession _session;
    private readonly LogCategory _log;
    private SdlAudioStream _stream;
    private AudioFormat _format;
    private int _bufferFrames;
    private string _name = "";
    private bool _started;
    private bool _disposed;

    private SdlAudioDevice(SdlAudioSession session, LogCategory log)
    {
        _session = session;
        _log = log;
    }

    /// <summary>The rate asked for, or the device's preferred one, and 2 channels; SDL converts to the hardware's.</summary>
    public AudioFormat Format => OnOwner(_format, "IAudioDevice.Format");

    /// <summary>The frames SDL's device takes at a time, counted at the hardware's rate.</summary>
    public int BufferFrames => OnOwner(_bufferFrames, "IAudioDevice.BufferFrames");

    /// <summary>The name SDL gives the device that was the system's default when this one opened.</summary>
    public string Name => OnOwner(_name, "IAudioDevice.Name");

    /// <summary>Opens the default device, paused, for a request that has been checked.</summary>
    /// <param name="session">The backend, which is told when the device closes.</param>
    /// <param name="log">Where the device logs.</param>
    /// <param name="sampleRate">The rate asked for, or <see langword="null"/> for the device's preferred one.</param>
    /// <returns>The device; or <see cref="ErrorKind.Unavailable"/> with the SDL call that failed and SDL's message.</returns>
    /// <remarks>All or nothing: a step that fails or throws undoes the ones before it.</remarks>
    public static Result<SdlAudioDevice> Open(SdlAudioSession session, LogCategory log, int? sampleRate)
    {
        SdlAudioDevice device = new(session, log);
        bool opened = false;
        try
        {
            if (device.OpenStream(ChooseRate(sampleRate, PreferredRate())).TryGetError(out EngineError error))
            {
                return new EngineError(ErrorKind.Unavailable, error.Message);
            }

            opened = true;
            return device;
        }
        finally
        {
            if (!opened)
            {
                device.Release();
            }
        }
    }

    /// <summary>The rate to open the stream with.</summary>
    /// <param name="requested">The rate asked for, or <see langword="null"/>.</param>
    /// <param name="preferred">The default device's own rate, or <see langword="null"/> when SDL couldn't tell.</param>
    /// <returns>
    /// The first of them there is; but 48,000 for a preferred rate that is missing or outside 22,050 to 192,000 Hz, which would
    /// sound dull or make the mixer do needless work.
    /// </returns>
    internal static int ChooseRate(int? requested, int? preferred) =>
        requested ?? (preferred is >= 22_050 and <= 192_000 ? preferred.Value : FallbackRate);

    /// <summary>Resumes the stream, which opened paused.</summary>
    /// <remarks>If SDL can't, the device stays silent and the reason is logged at <c>Error</c>.</remarks>
    public void Start()
    {
        ThrowIfUnusable("IAudioDevice.Start");
        if (_started)
        {
            throw new InvalidOperationException("The device has already started.");
        }

        _started = true;
        if (Check(Sdl.PInvoke.ResumeAudioStreamDevice(_stream) != 0, "SDL_ResumeAudioStreamDevice").TryGetError(out EngineError error))
        {
            _log.Error($"The audio device '{_name}' didn't start, so it plays nothing: {error.Message}");
        }
    }

    /// <summary>Reports nothing yet: SDL itself moves the stream when the system's default device changes.</summary>
    /// <returns><see cref="AudioDevicePoll.Unchanged"/>.</returns>
    public AudioDevicePoll Poll()
    {
        ThrowIfUnusable("IAudioDevice.Poll");
        return AudioDevicePoll.Unchanged;
    }

    /// <summary>Closes the device. A second call does nothing.</summary>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IAudioDevice.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Release();
        _session.OnDeviceClosed();
    }

    // Null when SDL can't tell; the caller then has a rate of its own, so it's no error.
    private static int? PreferredRate()
    {
        // Sound: SDL fills in the spec, a local of this frame, during the call, and takes NULL for the period.
        SdlAudioSpec spec = default;
        return Sdl.PInvoke.GetAudioDeviceFormat(DefaultDevice, &spec, null) != 0 ? spec.freq : null;
    }

    private Result OpenStream(int sampleRate)
    {
        // Sound: SDL copies the spec during the call and fills it in during the second one; it is a local of this frame.
        SdlAudioSpec spec = new() { format = SdlAudioFormat.F32, channels = Channels, freq = sampleRate };
        _stream = Sdl.PInvoke.OpenAudioDeviceStream(DefaultDevice, &spec, null, null);
        if (Check(!_stream.IsNull(), "SDL_OpenAudioDeviceStream").TryGetError(out EngineError error))
        {
            return error;
        }

        uint device = Sdl.PInvoke.GetAudioStreamDevice(_stream);
        if (Check(device != 0, "SDL_GetAudioStreamDevice").TryGetError(out error))
        {
            return error;
        }

        int bufferFrames = 0;
        if (Check(Sdl.PInvoke.GetAudioDeviceFormat(device, &spec, &bufferFrames) != 0, "SDL_GetAudioDeviceFormat").TryGetError(out error))
        {
            return error;
        }

        string? name = Sdl.PInvoke.GetAudioDeviceName(device);
        if (Check(name is not null, "SDL_GetAudioDeviceName").TryGetError(out error))
        {
            return error;
        }

        _format = new AudioFormat(sampleRate, Channels);
        _bufferFrames = bufferFrames;
        _name = name!;
        return Result.Success;
    }

    // Undoes what OpenStream did, however far it got.
    private void Release()
    {
        if (!_stream.IsNull())
        {
            Sdl.PInvoke.DestroyAudioStream(_stream);
            _stream = default;
        }
    }

    private static Result Check(bool succeeded, string call) => SdlAudioCheck.Check(succeeded ? (byte)1 : (byte)0, call);

    private T OnOwner<T>(T value, string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        return value;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
