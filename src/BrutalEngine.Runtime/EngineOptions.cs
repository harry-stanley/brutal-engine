using System.Collections.Generic;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform;
using BrutalEngine.World;

namespace BrutalEngine.Runtime;

/// <summary>
/// Describes one run of a game: its identity, the arguments the engine reads, how it runs (headless, frame limit,
/// directories), and the settings of the window, graphics, frame loop and world (docs/design/runtime.md section 1).
/// </summary>
/// <remarks>
/// <para>
/// The record only describes the run; it doesn't check its values. The host validates them when it is configured,
/// before anything starts, and throws <see cref="System.ArgumentException"/> (or
/// <see cref="System.ArgumentOutOfRangeException"/> for a range) naming the property that breaks its rule: a name
/// that doesn't match its pattern, a directory or loader path that isn't fully qualified
/// (<see cref="System.IO.Path.IsPathFullyQualified(string)"/>), a <see cref="FrameLimit"/> below 1, a
/// <see cref="GraphicsSettings.FramesInFlight"/> outside 1 to 3, a <see cref="GraphicsSettings.PresentMode"/> that
/// isn't a defined <see cref="BrutalEngine.Graphics.PresentMode"/> member, a <see cref="GraphicsSettings.OptionalFeatures"/>
/// flag that isn't a <see cref="BrutalEngine.Graphics.GraphicsFeatures"/> member, a <see cref="LoggingOptions.MinimumLevel"/> that
/// isn't a defined level, a <see cref="LoggingOptions.MemoryTailEntries"/> below 1 or
/// <see cref="LoggingOptions.MemoryTailBytes"/> below 64, a <see langword="null"/> <see cref="CommandLine"/> or
/// <see cref="LoggingOptions.AdditionalSinks"/> entry, a <see langword="null"/> nested settings object,
/// <see cref="Loop"/> settings that <see cref="FixedStepClock"/> rejects, <see cref="Splash"/> settings that break
/// <see cref="SplashOptions"/>' rules, or a <see cref="CrashReportOptions.MaxReports"/> outside 1 to 1000.
/// </para>
/// <para>
/// Equality compares every property with its own type's equality: the nested settings records by value,
/// <see cref="CommandLine"/> and <see cref="Allocator"/> by reference. An immutable record: the host copies what it
/// needs when it is configured, so a later <c>with</c> copy has no effect on a running host. Safe to share between
/// threads. Creating one allocates; reading it doesn't.
/// </para>
/// </remarks>
public sealed record EngineOptions
{
    /// <summary>
    /// The organisation (developer or publisher) that makes the game. Required, with the rule of
    /// <see cref="PlatformOptions.Organization"/>: 1 to 64 characters, each an ASCII letter or digit, a space,
    /// <c>.</c>, <c>_</c> or <c>-</c>.
    /// </summary>
    public required string Organization { get; init; }

    /// <summary>
    /// The game's name. Required, with the same rule as <see cref="Organization"/>. It is also the default window
    /// title.
    /// </summary>
    public required string Application { get; init; }

    /// <summary>
    /// The game's version, as crash reports and logs show it. Default <see langword="null"/>: the entry assembly's
    /// informational version.
    /// </summary>
    public string? ApplicationVersion { get; init; }

    /// <summary>
    /// The arguments the engine parses (the engine's command-line options). Default empty. No entry may be
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// A game that has its own options removes them first and passes the rest. The list is held by reference, not
    /// copied, until the host is configured.
    /// </remarks>
    public IReadOnlyList<string> CommandLine { get; init; } = [];

    /// <summary>The headless mode to run in. Default <see cref="HeadlessMode.None"/>: a real window on the desktop.</summary>
    public HeadlessMode Headless { get; init; }

    /// <summary>
    /// The number of frames after which the host exits, from 1. Default <see langword="null"/>: run until the game or
    /// the user asks to exit.
    /// </summary>
    public int? FrameLimit { get; init; }

    /// <summary>
    /// A fully qualified directory for per-user data (saves, settings, logs, crash reports), which replaces the OS's
    /// per-user directory. Default <see langword="null"/>: the OS directory named after <see cref="Organization"/> and
    /// <see cref="Application"/>.
    /// </summary>
    public string? UserDataDirectory { get; init; }

    /// <summary>
    /// The fully qualified root of <c>res://</c>, the game's content. Default <see langword="null"/>: the platform's
    /// base directory (<see cref="IPlatform.BaseDirectory"/>).
    /// </summary>
    public string? ContentDirectory { get; init; }

    /// <summary>
    /// The main window's settings. Default: <see cref="WindowOptions"/>' own defaults, except that the host uses
    /// <see cref="Application"/> as the title when the title is left at its default.
    /// </summary>
    public WindowOptions Window { get; init; } = new();

    /// <summary>The graphics device's settings. Default: <see cref="GraphicsSettings"/>' own defaults.</summary>
    public GraphicsSettings Graphics { get; init; } = new();

    /// <summary>
    /// The frame loop's fixed-step clock settings. Default: <see cref="FrameLoopOptions"/>' own defaults. Validated by
    /// <see cref="FixedStepClock"/>'s rules.
    /// </summary>
    public FrameLoopOptions Loop { get; init; } = new();

    /// <summary>
    /// The world's settings. Default: <see cref="WorldOptions"/>' own defaults. The host replaces
    /// <see cref="WorldOptions.Allocator"/> with the engine allocator and <see cref="WorldOptions.Clock"/> with the
    /// platform's clock.
    /// </summary>
    public WorldOptions World { get; init; } = new();

    /// <summary>
    /// The host logger's level and sinks. Default: <see cref="LoggingOptions"/>' own defaults (console, log file and
    /// memory tail, at <see cref="Core.Logging.LogLevel.Information"/>). The command line's <c>--log-level</c> wins over
    /// <see cref="LoggingOptions.MinimumLevel"/>.
    /// </summary>
    public LoggingOptions Logging { get; init; } = new();

    /// <summary>
    /// Whether the host checks for leaked native memory and GPU objects at shutdown. Default <see langword="null"/>:
    /// on in development builds only (<see cref="RuntimeFeatures.IsDevelopmentBuild"/>).
    /// </summary>
    public bool? LeakCheck { get; init; }

    /// <summary>
    /// Whether the host installs the debug overlay (frame timings and the log over the game). Default
    /// <see langword="true"/>. It takes effect only in development builds (<see cref="RuntimeFeatures.IsDevelopmentBuild"/>)
    /// with a window and a graphics device, so never under <see cref="HeadlessMode.NoSurface"/>; a release build contains
    /// no overlay code.
    /// </summary>
    public bool DebugOverlay { get; init; } = true;

    /// <summary>
    /// The engine allocator, for the world and the graphics device. Default <see langword="null"/>: a heap allocator.
    /// </summary>
    /// <remarks>
    /// Not owned: the host never disposes it, and the caller keeps it alive until the run ends. When the leak check is
    /// on, the host wraps it in a tracking allocator.
    /// </remarks>
    public INativeAllocator? Allocator { get; init; }

    /// <summary>The platform and graphics backends, and the fatal-error box. Default: the SDL 3 and Vulkan backends.</summary>
    public HostBackends Backends { get; init; } = new();

    /// <summary>
    /// The engine splash shown before gameplay. Default: <see cref="SplashOptions"/>' own defaults, the BRUTAL logo for
    /// 2 s and no game logos. Not used under <see cref="HeadlessMode.NoSurface"/>, which has no splash.
    /// </summary>
    public SplashOptions Splash { get; init; } = new();

    /// <summary>
    /// The crash reports the run writes. Default: <see cref="CrashReportOptions"/>' own defaults, up to 10 reports kept
    /// and a message box on a crash.
    /// </summary>
    public CrashReportOptions CrashReports { get; init; } = new();
}
