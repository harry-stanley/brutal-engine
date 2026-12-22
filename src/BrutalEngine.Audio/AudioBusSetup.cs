using System.Collections.Generic;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio;

/// <summary>
/// One bus of a mixer setup: its name, the bus it feeds, its volume, pan, mute and solo, and its effects
/// (docs/design/audio.md section 1, "Mixer setup and effects").
/// </summary>
/// <remarks>
/// <para>
/// Setting a property checks nothing. The property docs give the rules a bus of a valid <see cref="AudioMixerSetup"/>
/// keeps.
/// </para>
/// <para>
/// An immutable record. <see cref="Effects"/> is kept as given, not copied: equality is the compiler's record equality,
/// which compares that list by reference, not by its effects.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the list it holds. Creating a bus, with a
/// <see langword="with"/> expression too, allocates the record; no other member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record AudioBusSetup
{
    /// <summary>The bus's name, by which other buses and code refer to it.</summary>
    /// <value>
    /// Required: 1 to 64 characters from <c>a-z</c>, <c>0-9</c>, <c>.</c>, <c>_</c> and <c>-</c>, and unique in the setup.
    /// <c>master</c>, <c>music</c>, <c>sfx</c>, <c>ui</c> and <c>voice</c> are the built-in buses.
    /// </value>
    public required string Name { get; init; }

    /// <summary>The name of the bus this one feeds.</summary>
    /// <value>
    /// <see langword="null"/> by default, meaning <c>master</c>; otherwise the exact name of a bus of the setup or of a
    /// built-in bus. The buses may nest, but not in a cycle. Always <see langword="null"/> for <c>master</c> itself, which
    /// feeds the output.
    /// </value>
    public string? Parent { get; init; }

    /// <summary>The bus's volume, as a linear gain: 0 is silent, 1 leaves the sound as it is.</summary>
    /// <value>1 by default; from 0 to 4 (about +12 dB).</value>
    public float Volume { get; init; } = 1f;

    /// <summary>
    /// The bus's balance: -1 is left, 0 the centre and 1 right. It only turns the other side down, evenly to silence.
    /// </summary>
    /// <value>0 by default, which leaves the sound as it is; from -1 to 1.</value>
    public float Pan { get; init; }

    /// <summary>Whether the bus is muted: nothing of it is heard, nor of the buses below it.</summary>
    /// <value><see langword="false"/> by default.</value>
    public bool Mute { get; init; }

    /// <summary>
    /// Whether the bus is soloed: while any bus is, only the soloed ones, the buses below them and the buses they feed, up to
    /// <c>master</c>, are heard. A muted bus stays muted.
    /// </summary>
    /// <value><see langword="false"/> by default.</value>
    public bool Solo { get; init; }

    /// <summary>The bus's effects, in processing order.</summary>
    /// <value>
    /// Empty by default; at most 4, each with settings in their documented ranges, or for a custom effect a name with the
    /// grammar of <see cref="Name"/>. An effect of kind <see cref="AudioEffectKind.None"/> is an empty slot, which counts
    /// towards the 4.
    /// </value>
    public IReadOnlyList<AudioEffectSettings> Effects { get; init; } = [];
}
