using System;
using System.Collections.Generic;
using BrutalEngine.Runtime.Splash;

namespace BrutalEngine.Runtime;

/// <summary>
/// The engine splash a run shows before gameplay: the BRUTAL logo, then the game's own logos (docs/design/runtime.md
/// section 5). Windowed and <see cref="Platform.HeadlessMode.Offscreen"/> runs show it before
/// <see cref="IGame.Initialize"/>; <see cref="Platform.HeadlessMode.NoSurface"/> runs have no splash.
/// </summary>
/// <remarks>
/// The host validates it with the rest of <see cref="EngineOptions"/>, whether or not <see cref="Enabled"/> is set, and
/// throws <see cref="ArgumentOutOfRangeException"/> for a duration out of range or <see cref="ArgumentException"/> for a
/// <see langword="null"/> <see cref="GameLogos"/> or entry, naming the property. Equality compares
/// <see cref="GameLogos"/> by reference. An immutable record, safe to share between threads. Creating one allocates;
/// reading it doesn't. The host doesn't read these options yet: the splash phase that shows them follows in the next
/// change.
/// </remarks>
public sealed record SplashOptions
{
    /// <summary>
    /// Whether the splash is shown. Default <see langword="true"/>. <see langword="false"/> skips it and makes the host
    /// log a <see cref="Core.Logging.LogLevel.Warning"/> naming BRUTAL LICENSE 2.2, which requires the BRUTAL logo
    /// before gameplay: turning it off is the game developer's decision and responsibility. No command-line option
    /// changes it.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// How long the BRUTAL logo is shown. Default 2 s; at least 2 s. Nothing ends it before 2 s of on-screen time; with a
    /// longer duration, a key press or mouse button ends the rest of it.
    /// </summary>
    /// <remarks>
    /// Windowed runs count only time the logo was on screen, between its own presented frames;
    /// <see cref="Platform.HeadlessMode.Offscreen"/> runs count presented frames instead, 60 per second, rounded up
    /// (120 at the default).
    /// </remarks>
    public TimeSpan BrutalLogoDuration { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The game's logos, shown after the BRUTAL logo in list order. Default empty. No entry may be
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Each is fitted inside the window like the BRUTAL logo, then scaled down further when needed so that it covers no
    /// more pixels than the BRUTAL logo does in the same window. A key press or mouse button ends a game logo at any
    /// time. The list is held by reference and not copied: it must not change once
    /// <see cref="GameHost.Execute(IGame, EngineOptions)"/> has started.
    /// </remarks>
    public IReadOnlyList<SplashLogo> GameLogos { get; init; } = [];

    /// <summary>
    /// How long each game logo is shown, timed like <see cref="BrutalLogoDuration"/>. Default 2 s; more than zero and at
    /// most <see cref="BrutalLogoDuration"/>, so no game logo lasts longer than the BRUTAL logo.
    /// </summary>
    public TimeSpan GameLogoDuration { get; init; } = TimeSpan.FromSeconds(2);
}
