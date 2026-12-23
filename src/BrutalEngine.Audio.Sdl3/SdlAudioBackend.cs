using System;
using Brutal.SdlApi.Mixer;
using BrutalEngine.Audio.Backend;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// Creates the SDL 3 audio backend, which starts SDL_mixer and SDL's audio subsystem and stops them when it is disposed
/// (docs/design/audio.md section 6).
/// </summary>
/// <remarks>
/// The backend opens no playback device and decodes nothing: <see cref="IAudioBackend.OpenDevice"/> returns
/// <see cref="ErrorKind.Unavailable"/>, <see cref="IAudioBackend.GetPlaybackDevices"/> lists nothing and
/// <see cref="IAudioBackend.Codecs"/> is <see cref="AudioCodecs.None"/>. Its <see cref="IAudioBackend.Name"/> is
/// <c>sdl3</c>.
/// </remarks>
public static class SdlAudioBackend
{
    /// <summary>
    /// Creates a backend on the calling thread, which becomes its owner thread: starts SDL_mixer, asks for
    /// <see cref="SdlAudioBackendOptions.Driver"/> and starts SDL's audio subsystem.
    /// </summary>
    /// <param name="options">The backend's settings; checked before any SDL call.</param>
    /// <returns>
    /// The backend, which the caller owns and disposes on the owner thread, after the engine that borrows it; or
    /// <see cref="ErrorKind.Native"/> with SDL's message when SDL_mixer doesn't start, with nothing left started.
    /// </returns>
    /// <remarks>
    /// <para>
    /// An audio subsystem that doesn't start (a driver that doesn't exist, say) is not a failure: the backend is created,
    /// SDL's message is logged once at <c>Warning</c>, and every <see cref="IAudioBackend.OpenDevice"/> returns it as
    /// <see cref="ErrorKind.Unavailable"/>. When it does start, the driver in use is logged at <c>Information</c>.
    /// </para>
    /// <para>
    /// SDL is process-wide and counts its users. The backend works whether the rest of SDL, a window's video for example,
    /// starts before it, after it or never, and <see cref="IDisposable.Dispose"/> undoes only what this call did: it
    /// releases the audio subsystem, resets the driver hint if it set one and releases SDL_mixer, then stops SDL when no
    /// subsystem is left running. It writes no log line of its own, so a throwing logger can't stop it part-way.
    /// </para>
    /// <para>
    /// Neither this call nor <see cref="IDisposable.Dispose"/> may overlap another thread that uses SDL's audio or
    /// SDL_mixer in any way, decoding included, or that starts or stops any part of SDL. SDL doesn't guard against it:
    /// starting or stopping its audio subsystem beside a thread that uses its audio or SDL_mixer corrupts memory inside
    /// SDL.
    /// </para>
    /// <para>
    /// Every member of the backend but <see cref="IAudioBackend.CreateDecoder"/>, <see cref="IDisposable.Dispose"/> included,
    /// throws <see cref="WrongThreadException"/> on a thread other than the owner, and all but
    /// <see cref="IDisposable.Dispose"/> throw <see cref="ObjectDisposedException"/> once it is disposed. Allocates.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="SdlAudioBackendOptions.Logger"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="SdlAudioBackendOptions.Driver"/> is empty or white space.
    /// </exception>
    /// <exception cref="ObjectDisposedException"><see cref="SdlAudioBackendOptions.Logger"/> is disposed.</exception>
    /// <exception cref="Exception">
    /// Whatever the logger's clock throws while a message is logged, propagated after the steps done are undone.
    /// </exception>
    public static Result<IAudioBackend> Create(SdlAudioBackendOptions options) => CreateCore(options, SdlMixer.PInvoke.Init, new HeapAllocator());

    // The tests' seam: initMixer stands in for MIX_Init, the first native call, and allocator for the device's memory.
    internal static Result<IAudioBackend> CreateCore(SdlAudioBackendOptions options, Func<byte> initMixer, INativeAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return SdlAudioSession.Start(options, initMixer, allocator);
    }
}
