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
    private readonly LogCategory _log;

    // SDL's message when its audio subsystem didn't start; otherwise null.
    private readonly string? _startError;
    private bool _disposed;

    private SdlAudioSession(StartSteps steps, string? startError, LogCategory log)
    {
        _steps = steps;
        _startError = startError;
        _log = log;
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
                // Recorded before the call: a hint set but not recorded would never be reset, while resetting one SDL
                // refused only logs.
                steps |= StartSteps.DriverHint;
                hintRefused = Sdl.PInvoke.SetHint(DriverHint, driver) == 0;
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
                // Not an error: the environment variable of the same name wins (section 6).
                log.Information($"SDL refused the hint {DriverHint}={options.Driver}: the {DriverHint} environment variable overrides it.");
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

            return new Result<IAudioBackend>(new SdlAudioSession(steps, startError, log));
        }
        catch
        {
            Stop(steps, log);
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

    /// <summary>
    /// Undoes the start's steps on the owner thread, in reverse; later calls there do nothing. A driver hint SDL doesn't
    /// have to reset, because it refused it, is logged at <c>Debug</c> after every SDL call.
    /// </summary>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IAudioBackend.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop(_steps, _log);
    }

    // Teardown returns nothing to check. Every native call comes before the log line, so a log call that throws (the
    // logger's TimeProvider) can't skip one.
    private static void Stop(StartSteps steps, LogCategory log)
    {
        if ((steps & StartSteps.Subsystem) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Audio);
        }

        // SDL_ResetHint returns false when SDL has no such hint: the environment variable refused it when it was set.
        bool hintMissing = (steps & StartSteps.DriverHint) != 0 && Sdl.PInvoke.ResetHint(DriverHint) == 0;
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

        if (hintMissing)
        {
            log.Debug($"SDL had no hint {DriverHint} to reset: the {DriverHint} environment variable overrides it.");
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
