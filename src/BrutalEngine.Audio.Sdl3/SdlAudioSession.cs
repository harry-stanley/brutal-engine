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
    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly StartSteps _steps;

    // SDL's message when its audio subsystem didn't start; otherwise null.
    private readonly string? _startError;
    private bool _disposed;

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
        Subsystem = 2,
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
        Result audio = SdlAudioCheck.Check(Sdl.PInvoke.InitSubSystem(SdlInitFlags.Audio), "SDL_InitSubSystem");
        string? startError = audio.TryGetError(out EngineError error) ? error.Message : null;
        if (startError is null)
        {
            steps |= StartSteps.Subsystem;
            log.Information($"SDL's audio subsystem is running on the '{Sdl.PInvoke.GetCurrentAudioDriver()}' driver.");
        }
        else
        {
            log.Warning($"SDL's audio subsystem didn't start, so no playback device can be opened: {startError}");
        }

        return new Result<IAudioBackend>(new SdlAudioSession(steps, startError));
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
    /// Undoes the start's steps on the owner thread, in reverse; later calls there do nothing.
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

    // Teardown returns nothing to check.
    private static void Stop(StartSteps steps)
    {
        if ((steps & StartSteps.Subsystem) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Audio);
        }

        if ((steps & StartSteps.Mixer) != 0)
        {
            // BRUTAL's wrapper: MIX_Quit, then it frees its callback handles.
            SdlMixer.Quit();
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
