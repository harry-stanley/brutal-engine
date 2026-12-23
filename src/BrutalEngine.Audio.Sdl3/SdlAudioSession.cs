using System;
using System.Collections.Generic;
using Brutal.SdlApi;
using Brutal.SdlApi.Mixer;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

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

    // SDL's message when its audio subsystem didn't start; otherwise null.
    private readonly string? _startError;

    // Volatile, because CreateDecoder reads it on any thread.
    private volatile bool _disposed;

    private SdlAudioSession(StartSteps steps, string? startError)
    {
        _steps = steps;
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
    /// <returns>The session, or the <see cref="ErrorKind.Native"/> error of a failed <c>MIX_Init</c>.</returns>
    /// <remarks>Every SDL call comes before the log lines. One that throws undoes the steps done.</remarks>
    public static Result<IAudioBackend> Start(SdlAudioBackendOptions options, Func<byte> initMixer)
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

            return new Result<IAudioBackend>(new SdlAudioSession(steps, startError));
        }
        catch
        {
            Stop(steps);
            throw;
        }
    }

    /// <summary>Opens no device: returns the reason as <see cref="ErrorKind.Unavailable"/>.</summary>
    /// <param name="request">The device asked for; not read.</param>
    /// <param name="renderer">The renderer; not kept.</param>
    /// <returns>
    /// SDL's message when its audio subsystem didn't start; otherwise that this backend doesn't open playback devices.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/> is <see langword="null"/>.</exception>
    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer)
    {
        ThrowIfUnusable("IAudioBackend.OpenDevice");
        ArgumentNullException.ThrowIfNull(renderer);
        return new EngineError(ErrorKind.Unavailable, _startError ?? "This backend doesn't open playback devices yet.");
    }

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
    /// Undoes the start's steps on the owner thread, in reverse; later calls there do nothing. Writes no
    /// log line, so the logger's clock can't make it throw.
    /// </summary>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IAudioBackend.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop(_steps);
    }

    // Teardown returns nothing to check, and writes no log line, so a throwing logger can't stop it part-way.
    private static void Stop(StartSteps steps)
    {
        if ((steps & StartSteps.Subsystem) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Audio);
        }

        if ((steps & StartSteps.DriverHint) != 0)
        {
            // False only when SDL has no such hint any more, because another user stopped SDL: nothing is left to undo.
            _ = Sdl.PInvoke.ResetHint(DriverHint);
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
