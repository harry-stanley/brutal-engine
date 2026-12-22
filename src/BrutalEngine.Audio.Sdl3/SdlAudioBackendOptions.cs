using System;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Sdl3;

/// <summary>
/// The settings of the SDL 3 audio backend: its logger (docs/design/audio.md section 6).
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
    /// Throws if an option breaks its rule; returns normally otherwise.
    /// </summary>
    /// <exception cref="ArgumentNullException"><see cref="Logger"/> is <see langword="null"/>.</exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "SdlAudioBackendOptions.Logger must not be null.");
        }
    }
}
