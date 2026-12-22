namespace BrutalEngine.Audio.Internal;

/// <summary>One bus of a checked mixer setup, with its parent found.</summary>
/// <param name="Bus">
/// The bus as the setup gives it, <see cref="AudioBusSetup.Parent"/> included, or a built-in bus with its defaults. Its
/// <see cref="AudioBusSetup.Effects"/> is a read-only copy, so the caller's list doesn't matter any more.
/// </param>
/// <param name="ParentIndex">The index of the bus it feeds in the resolved list, or -1 for <c>master</c>.</param>
/// <remarks>An immutable value, safe to use from any thread.</remarks>
internal readonly record struct ResolvedBus(AudioBusSetup Bus, int ParentIndex);
