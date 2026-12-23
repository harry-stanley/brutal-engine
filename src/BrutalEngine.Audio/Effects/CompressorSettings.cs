using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// The settings of a compressor, which turns a bus down while it is louder than a threshold (docs/design/audio.md
/// section 1, "Mixer setup and effects", and section 3, "The DSP set").
/// </summary>
/// <param name="ThresholdDb">
/// The level above which the compressor turns the sound down, in dB relative to full scale, from -60 to 0. The louder side
/// of the bus counts, for both.
/// </param>
/// <param name="Ratio">
/// How strongly the level above the threshold is reduced, a number without a unit, from 1 to 20: 1 changes nothing, and at
/// 2 a sound 6 dB above the threshold comes out 3 dB above it.
/// </param>
/// <param name="AttackMs">
/// The time constant, in milliseconds, with which the reduction sets in when the sound gets louder, from 0.1 to 100: after
/// this time 63 % of it is in. A much shorter peak passes nearly unreduced.
/// </param>
/// <param name="ReleaseMs">
/// The time constant, in milliseconds, with which the reduction fades when the sound gets quieter, from 10 to 2,000: after
/// this time 63 % of it is gone.
/// </param>
/// <param name="MakeupDb">
/// The gain added after the reduction, in dB, from 0 to 24: 0 adds none. It applies to a sound below the threshold too.
/// </param>
/// <remarks>
/// <para>
/// A plain value: setting a field checks nothing. The ranges above, edges included, are the ones
/// <see cref="AudioMixerSetup.FromJson"/> checks.
/// </para>
/// <para>
/// Construct it with every value: <c>default(CompressorSettings)</c> isn't valid, because its <see cref="Ratio"/>,
/// <see cref="AttackMs"/> and <see cref="ReleaseMs"/> of 0 are out of range.
/// </para>
/// <para>
/// A compressor that gets other settings while it plays moves its make-up gain to the new one in an even ramp of its dB over
/// one block of 256 frames, without a click. The others apply at once, and the reduction follows them with the attack and
/// the release.
/// </para>
/// <para>
/// Equality compares every field. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct CompressorSettings(float ThresholdDb, float Ratio, float AttackMs, float ReleaseMs, float MakeupDb)
{
    /// <summary>Checks every field against its documented range, in declaration order.</summary>
    /// <param name="field">
    /// The name of the first field that is out of range, NaN or infinite, or <see langword="null"/> when every field is
    /// in range.
    /// </param>
    /// <returns><see langword="true"/> when every field is in range.</returns>
    /// <remarks>Allocates nothing. Safe to call from any thread.</remarks>
    internal bool TryValidate([NotNullWhen(false)] out string? field)
    {
        field = !EffectRange.Contains(ThresholdDb, -60f, 0f) ? nameof(ThresholdDb)
            : !EffectRange.Contains(Ratio, 1f, 20f) ? nameof(Ratio)
            : !EffectRange.Contains(AttackMs, 0.1f, 100f) ? nameof(AttackMs)
            : !EffectRange.Contains(ReleaseMs, 10f, 2_000f) ? nameof(ReleaseMs)
            : !EffectRange.Contains(MakeupDb, 0f, 24f) ? nameof(MakeupDb)
            : null;
        return field is null;
    }
}
