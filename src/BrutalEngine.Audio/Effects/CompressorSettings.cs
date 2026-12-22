using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// The settings of a compressor, which will turn a bus down while it is louder than a threshold (docs/design/audio.md
/// section 1, "Mixer setup and effects", and section 3, "The DSP set").
/// </summary>
/// <param name="ThresholdDb">
/// The level above which the compressor will turn the sound down, in dB relative to full scale, from -60 to 0.
/// </param>
/// <param name="Ratio">
/// How strongly the level above the threshold will be reduced, a number without a unit, from 1 to 20: 1 changes nothing,
/// and at 2 a sound 6 dB above the threshold will come out 3 dB above it.
/// </param>
/// <param name="AttackMs">
/// The time constant, in milliseconds, with which the reduction will set in when the sound gets louder, from 0.1 to 100.
/// </param>
/// <param name="ReleaseMs">
/// The time constant, in milliseconds, with which the reduction will fade when the sound gets quieter, from 10 to 2,000.
/// </param>
/// <param name="MakeupDb">
/// The gain that will be added after the reduction, in dB, from 0 to 24: 0 adds none.
/// </param>
/// <remarks>
/// <para>
/// A plain value: setting a field checks nothing. The ranges above, edges included, are the ones
/// <see cref="AudioMixerSetup.FromJson"/> checks; the engine takes no mixer setup and plays no effects yet.
/// </para>
/// <para>
/// Construct it with every value: <c>default(CompressorSettings)</c> isn't valid, because its <see cref="Ratio"/>,
/// <see cref="AttackMs"/> and <see cref="ReleaseMs"/> of 0 are out of range.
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
