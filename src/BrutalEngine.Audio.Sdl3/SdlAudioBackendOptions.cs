using System;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The settings of the SDL 3 audio backend: its logger and the SDL audio driver to ask for (docs/design/audio.md
/// section 6).
/// </summary>
/// <remarks>
/// An immutable record, safe to share between threads. Setting a property checks nothing:
/// <see cref="SdlAudioBackend.Create"/> checks the options, and a value that breaks its rule makes it throw before it
/// calls SDL.
/// </remarks>
public sealed record SdlAudioBackendOptions
{
    /// <summary>
    /// The logger the backend writes its messages to, in the <c>Audio</c> category. Borrowed: it must outlive the
    /// backend.
    /// </summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required Logger Logger { get; init; }

    /// <summary>
    /// The SDL audio driver to ask for, for example <c>dummy</c>, which plays nothing. The <c>SDL_AUDIO_DRIVER</c>
    /// environment variable, or SDL 2's <c>SDL_AUDIODRIVER</c>, wins over it when it is set, and so does another SDL
    /// user's override of SDL's <c>SDL_AUDIO_DRIVER</c> hint.
    /// </summary>
    /// <value>
    /// <see langword="null"/> by default, meaning SDL's choice; otherwise must not be empty or white space.
    /// </value>
    public string? Driver { get; init; }

    /// <summary>
    /// Throws if an option breaks its rule, <see cref="Logger"/> first and then <see cref="Driver"/>; returns normally
    /// otherwise.
    /// </summary>
    /// <exception cref="ArgumentNullException"><see cref="Logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="Driver"/> is empty or white space.</exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "SdlAudioBackendOptions.Logger must not be null.");
        }

        if (Driver is not null && string.IsNullOrWhiteSpace(Driver))
        {
            throw new ArgumentException("SdlAudioBackendOptions.Driver must not be empty or white space; use null for SDL's choice.", Parameter);
        }
    }
}
