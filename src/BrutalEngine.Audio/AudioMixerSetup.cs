using System.Collections.Generic;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio;

/// <summary>
/// The bus graph of a mixer as data: every bus with its parent, volume, pan, mute, solo and effects
/// (docs/design/audio.md section 1, "Mixer setup and effects").
/// </summary>
/// <remarks>
/// <para>
/// Five buses exist in every setup: <c>master</c>, which every other bus leads to, and <c>music</c>, <c>sfx</c>,
/// <c>ui</c> and <c>voice</c>. A setup lists a built-in bus to set its values. One it leaves out has the defaults of
/// <see cref="AudioBusSetup"/>, with no effects, so <c>new AudioMixerSetup()</c> stands for the five built-in buses
/// without a limiter. Only <see cref="Default"/> puts one on <c>master</c>.
/// </para>
/// <para>
/// Setting a property checks nothing, and the audio engine takes no mixer setup yet. A valid setup follows the rules in
/// the property docs here and on <see cref="AudioBusSetup"/>.
/// </para>
/// <para>
/// An immutable record. <see cref="Buses"/> is kept as given, not copied: equality is the compiler's record equality,
/// which compares that list by reference, not by its buses.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the lists it holds. Creating a setup, with
/// <see cref="Default"/> or a <see langword="with"/> expression too, allocates it; no other public member allocates,
/// except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record AudioMixerSetup
{
    private const string Master = "master";

    /// <summary>
    /// The setup to start from: the five built-in buses with their defaults, and one effect, a limiter on <c>master</c>
    /// with a ceiling of -1 dBFS and a release of 100 ms.
    /// </summary>
    /// <value>A new object each time. Allocates.</value>
    public static AudioMixerSetup Default => new()
    {
        Buses =
        [
            new() { Name = Master, Effects = [AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f))] },
            new() { Name = "music" },
            new() { Name = "sfx" },
            new() { Name = "ui" },
            new() { Name = "voice" },
        ],
    };

    /// <summary>The buses the setup gives values to, in any order.</summary>
    /// <value>
    /// Empty by default. At most 64 buses, counting the built-in ones the list leaves out, so at most 59 besides the
    /// built-in ones; none of them <see langword="null"/>.
    /// </value>
    public IReadOnlyList<AudioBusSetup> Buses { get; init; } = [];
}
