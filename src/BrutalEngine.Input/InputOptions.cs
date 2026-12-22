using System;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>The settings of an <see cref="InputService"/>: the map it starts with and the window it reads.</summary>
/// <remarks>
/// An immutable record, safe to use from any thread. Setting a property checks nothing: the constructor of
/// <see cref="InputService"/> checks the options it is given.
/// </remarks>
public sealed record InputOptions
{
    /// <summary>The input map the service starts with. Not copied: a map is immutable, and services can share one.</summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required InputMap Map { get; init; }

    /// <summary>
    /// The input window: key and button presses, motion and wheel amounts count only from this window, or from an event
    /// that names no window, and only while this window has the focus.
    /// </summary>
    /// <value>Default, <c>default(WindowId)</c>, makes every window the input window.</value>
    public WindowId Window { get; init; }

    /// <summary>Throws if an option is missing; returns normally otherwise. Safe to call from any thread.</summary>
    /// <exception cref="ArgumentNullException"><see cref="Map"/> is <see langword="null"/>. The message names it.</exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Map is null)
        {
            throw new ArgumentNullException(Parameter, "InputOptions.Map must not be null.");
        }
    }
}
