using System;

namespace BrutalEngine.World;

/// <summary>
/// How long one system or sync point took in a schedule's last run, for the debug overlay's per-system CPU panel
/// (docs/design/world.md, section 7, "Timings"). <see cref="Schedule.GetTimings"/> returns them.
/// </summary>
/// <param name="Name">The system's or sync point's name, from its <see cref="SystemOptions.Name"/>.</param>
/// <param name="Elapsed">
/// The time measured with <see cref="WorldOptions.Clock"/>: a system's <see cref="ISystem.Run"/>, or a sync point's
/// playback.
/// </param>
/// <remarks>An immutable value: safe from any thread. <c>default(SystemTiming)</c> has a <see langword="null"/> name.</remarks>
public readonly record struct SystemTiming(string Name, TimeSpan Elapsed);
