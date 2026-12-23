using System;
using System.Collections.Generic;
using Brutal.SdlApi;
using Brutal.SdlApi.Mixer;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The backend <see cref="SdlAudioBackend.Create"/> returns: one user of SDL_mixer and of SDL's audio subsystem
/// (docs/design/audio.md section 6, "Lifetime"). It records what its start did and undoes exactly that.
/// </summary>
internal sealed class SdlAudioSession : IAudioBackend
{
    private const string DriverHint = Sdl.Constants.HintAudioDriver;

    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly StartSteps _steps;
    private readonly string? _driver;
    private readonly LogCategory _log;
    private readonly INativeAllocator _allocator;
    private readonly Func<string, bool, bool>? _outcome;

    // SDL's message when its audio subsystem didn't start; otherwise null.
    private readonly string? _startError;

    // The open device, until it is disposed.
    private SdlAudioDevice? _device;

    // Volatile, because CreateDecoder reads it on any thread.
    private volatile bool _disposed;

    private SdlAudioSession(
        StartSteps steps, string? driver, LogCategory log, string? startError, INativeAllocator allocator, Func<string, bool, bool>? outcome)
    {
        _steps = steps;
        _driver = driver;
        _log = log;
        _allocator = allocator;
        _outcome = outcome;
        _startError = startError;
    }

    // What a start has done so far, so that stopping undoes exactly that and nothing another SDL user started.
    [Flags]
    private enum StartSteps
    {
        None = 0,
        Mixer = 1,
        DriverHint = 2,
        Subsystem = 4,
    }

    /// <summary>The backend's name, <c>sdl3</c>.</summary>
    public string Name
    {
        get
        {
            ThrowIfUnusable("IAudioBackend.Name");
            return "sdl3";
        }
    }

    /// <summary>The codecs the backend decodes: <see cref="AudioCodecs.None"/>.</summary>
    public AudioCodecs Codecs
    {
        get
        {
            ThrowIfUnusable("IAudioBackend.Codecs");
            return AudioCodecs.None;
        }
    }

    /// <summary>Starts SDL_mixer and SDL's audio subsystem for validated options.</summary>
    /// <param name="options">The options, already validated.</param>
    /// <param name="initMixer"><c>MIX_Init</c>, or a test's stand-in for it.</param>
    /// <param name="allocator">Where a device's memory comes from.</param>
    /// <param name="outcome"><see langword="null"/>, or a test's judge of a device's SDL calls.</param>
    /// <returns>The session, or the <see cref="ErrorKind.Native"/> error of a failed <c>MIX_Init</c>.</returns>
    /// <remarks>Every SDL call comes before the log lines. One that throws undoes the steps done.</remarks>
    public static Result<IAudioBackend> Start(
        SdlAudioBackendOptions options, Func<byte> initMixer, INativeAllocator allocator, Func<string, bool, bool>? outcome)
    {
        // First, so that a disposed logger throws before any native call.
        LogCategory log = options.Logger.CreateCategory("Audio");
        Result mixer = SdlAudioCheck.Check(initMixer(), "MIX_Init");
        if (mixer.IsFailure)
        {
            return mixer.Error;
        }

        StartSteps steps = StartSteps.Mixer;
        try
        {
            bool hintRefused = false;
            if (options.Driver is { } driver)
            {
                if (Sdl.PInvoke.SetHint(DriverHint, driver) != 0)
                {
                    steps |= StartSteps.DriverHint;
                }
                else
                {
                    // Not a step to undo: resetting the hint would remove another user's override.
                    hintRefused = true;
                }
            }

            Result audio = SdlAudioCheck.Check(Sdl.PInvoke.InitSubSystem(SdlInitFlags.Audio), "SDL_InitSubSystem");
            string? driverInUse = null;
            if (audio.IsSuccess)
            {
                steps |= StartSteps.Subsystem;
                driverInUse = Sdl.PInvoke.GetCurrentAudioDriver();
            }

            if (hintRefused)
            {
                // Not an error (section 6). SDL also reads SDL 2's name of the variable.
                log.Information($"SDL refused the hint {DriverHint}={options.Driver}: the {DriverHint} or SDL_AUDIODRIVER environment variable, or another SDL user's override of the hint, wins.");
            }

            string? startError = audio.TryGetError(out EngineError error) ? error.Message : null;
            if (startError is null)
            {
                log.Information($"SDL's audio subsystem is running on the '{driverInUse}' driver.");
            }
            else
            {
                log.Warning($"SDL's audio subsystem didn't start, so no playback device can be opened: {startError}");
            }

            return new Result<IAudioBackend>(new SdlAudioSession(steps, options.Driver, log, startError, allocator, outcome));
        }
        catch
        {
            Stop(steps, options.Driver);
            throw;
        }
    }

    /// <summary>Opens the system's default playback device, paused.</summary>
    /// <param name="request">The rate and the period, which is lowered to 8,192 frames if it is longer. No device name.</param>
    /// <param name="renderer">What the device plays once it has started.</param>
    /// <returns>
    /// The device; or <see cref="ErrorKind.Unavailable"/> with SDL's message when its audio subsystem didn't start or the
    /// device can't be opened, or while the backend's device is open; or <see cref="ErrorKind.NotFound"/> for a name.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The rate or the period is out of range, whether audio runs or not.</exception>
    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer)
    {
        ThrowIfUnusable("IAudioBackend.OpenDevice");
        ArgumentNullException.ThrowIfNull(renderer);
        if (request.SampleRate is < 8_000 or > 192_000)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.SampleRate, "AudioDeviceRequest.SampleRate must be from 8,000 to 192,000 Hz, or null.");
        }

        if (request.BufferFrames < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.BufferFrames, "AudioDeviceRequest.BufferFrames must be 1 or more, or null.");
        }

        if (_startError is not null)
        {
            return new EngineError(ErrorKind.Unavailable, _startError);
        }

        if (request.DeviceName is not null)
        {
            return new EngineError(ErrorKind.NotFound, "The sdl3 backend opens the system's default device only, which has no name in a request.");
        }

        if (_device is not null)
        {
            return new EngineError(ErrorKind.Unavailable, "The sdl3 backend's device is already open.");
        }

        Result<SdlAudioDevice> opened = SdlAudioDevice.Open(this, _log, request, renderer, _allocator, _outcome);
        if (opened.TryGetError(out EngineError error))
        {
            return error;
        }

        _device = opened.Value;
        return new Result<IAudioDevice>(_device);
    }

    /// <summary>Lets the next open go ahead. Called by the open device when it has closed.</summary>
    internal void OnDeviceClosed() => _device = null;

    /// <summary>Clears the list and adds nothing: this backend lists no devices.</summary>
    /// <param name="destination">The list to clear.</param>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <see langword="null"/>.</exception>
    public void GetPlaybackDevices(List<AudioDeviceInfo> destination)
    {
        ThrowIfUnusable("IAudioBackend.GetPlaybackDevices");
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
    }

    /// <summary>Makes no decoder: every codec is <see cref="ErrorKind.Unsupported"/>, as <see cref="Codecs"/> says. Any thread.</summary>
    /// <param name="request">What to decode; only its codec is read, for the message.</param>
    /// <returns>The error, which names the codec.</returns>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request)
    {
        // Any thread, so there is no thread check.
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new EngineError(ErrorKind.Unsupported, $"The sdl3 backend can't decode {request.Codec}.");
    }

    /// <summary>
    /// Closes the open device and undoes the start's steps on the owner thread, in reverse; later calls there do nothing.
    /// Writes no log line, so the logger's clock can't make it throw.
    /// </summary>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IAudioBackend.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _device?.Dispose();
        Stop(_steps, _driver);
    }

    /// <summary>Resets a hint this backend set, but only while its value is still the one it set.</summary>
    /// <param name="name">The hint.</param>
    /// <param name="value">The value the backend set and SDL took.</param>
    /// <remarks>
    /// SDL_ResetHint deletes any value, whoever set it. Another user who set the very same one since can't be told apart.
    /// </remarks>
    internal static void ResetHint(string name, string value)
    {
        if (Sdl.PInvoke.GetHint(name) == value)
        {
            // SDL has just given the value, so it has one to reset and the status says nothing new.
            _ = Sdl.PInvoke.ResetHint(name);
        }
    }

    // Teardown returns nothing to check, and writes no log line, so a throwing logger can't stop it part-way.
    private static void Stop(StartSteps steps, string? driver)
    {
        if ((steps & StartSteps.Subsystem) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Audio);
        }

        if ((steps & StartSteps.DriverHint) != 0)
        {
            ResetHint(DriverHint, driver!);
        }

        if ((steps & StartSteps.Mixer) != 0)
        {
            // MIX_Quit itself, which is counted, not BRUTAL's SdlMixer.Quit: the wrapper also frees the callback handles
            // of every other SDL_mixer user in the process. The engine registers no SDL_mixer callbacks.
            SdlMixer.PInvoke.Quit();
        }

        // SDL_Quit stops every subsystem, another SDL user's included, so only when none is left.
        if (Sdl.PInvoke.WasInit(0) == 0)
        {
            Sdl.PInvoke.Quit();
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
