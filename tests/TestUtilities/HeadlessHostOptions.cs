using System;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;

namespace BrutalEngine.TestUtilities;

/// <summary>Describes a <see cref="HeadlessHost"/>: the engine options its runs start from, its graphics, and its frame time.</summary>
/// <remarks>
/// An immutable record, checked by the <see cref="HeadlessHost"/> constructor, which reads it once: a later <c>with</c>
/// copy has no effect on a host. Equality compares <see cref="Engine"/> by value, <see cref="Graphics"/> by reference and
/// <see cref="FrameTime"/> by value. Safe to share between threads. Creating one allocates; reading it doesn't.
/// </remarks>
public sealed record HeadlessHostOptions
{
    /// <summary>
    /// The options every run starts from. Default: organisation <c>Tests</c>, application <c>Headless</c>, and
    /// <see cref="EngineOptions"/>' other defaults. Must not be <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Each run replaces <see cref="EngineOptions.FrameLimit"/> with its frame count and
    /// <see cref="EngineOptions.Backends"/> with the host's own, whatever they hold here; with <see cref="Graphics"/>
    /// <see langword="null"/> it also replaces <see cref="EngineOptions.Headless"/> with
    /// <see cref="HeadlessMode.NoSurface"/>. Its <see cref="EngineOptions.CommandLine"/> must not hold an entry equal to
    /// <c>--frames</c>, <c>--headless</c> or <c>--no-graphics</c>, which would override those: each run throws
    /// <see cref="ArgumentException"/> first. Everything else, the rest of the command line included, reaches the host as
    /// given.
    /// </remarks>
    public EngineOptions Engine { get; init; } = new() { Organization = "Tests", Application = "Headless" };

    /// <summary>
    /// The graphics backend, for example a <see cref="FakeGraphicsBackend"/>. Default <see langword="null"/>: the runs have
    /// no surface (<see cref="HeadlessMode.NoSurface"/>) and no graphics.
    /// </summary>
    /// <remarks>Not owned: the host never disposes it. One backend per host, so hosts on other threads share nothing.</remarks>
    public IGraphicsBackend? Graphics { get; init; }

    /// <summary>
    /// How far each event pump advances the clock when the run has a surface, standing in for present pacing. Default
    /// 1/60 s. Zero or more; ignored when the run has no surface, whose waits advance the clock instead.
    /// </summary>
    public TimeSpan FrameTime { get; init; } = TimeSpan.FromSeconds(1.0 / 60);
}
