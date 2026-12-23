using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// The settings of a low-pass or high-pass filter: its cutoff and resonance (docs/design/audio.md section 1, "Mixer
/// setup and effects", and section 3, "The DSP set").
/// </summary>
/// <param name="CutoffHz">
/// The cutoff frequency, in Hz, from 10 to 20,000: a low-pass filter keeps what is below it, a high-pass filter what is
/// above it. A filter uses at most 0.45 times the engine's sample rate, however high this is.
/// </param>
/// <param name="Q">
/// The filter's quality factor, a number without a unit, from 0.1 to 10: the higher it is, the more the filter
/// emphasises the frequencies around the cutoff. It is the filter's gain at the cutoff: 0.7071 is -3 dB there, 2 is +6 dB.
/// </param>
/// <remarks>
/// <para>
/// A plain value: setting a field checks nothing. The ranges above, edges included, are the ones
/// <see cref="AudioMixerSetup.FromJson"/> checks.
/// </para>
/// <para>
/// Construct it with both values: <c>default(FilterSettings)</c> isn't valid, because its <see cref="CutoffHz"/> of 0 is
/// out of range.
/// </para>
/// <para>
/// A filter that gets other settings while it plays moves to them within one block of 256 frames, without a click. On its way
/// the cutoff passes everything in between, so with a high <see cref="Q"/> it emphasises those frequencies for a moment.
/// </para>
/// <para>
/// Equality compares both fields. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct FilterSettings(float CutoffHz, float Q)
{
    /// <summary>Checks both fields against their documented ranges, in declaration order.</summary>
    /// <param name="field">
    /// The name of the first field that is out of range, NaN or infinite, or <see langword="null"/> when every field is
    /// in range.
    /// </param>
    /// <returns><see langword="true"/> when every field is in range.</returns>
    /// <remarks>Allocates nothing. Safe to call from any thread.</remarks>
    internal bool TryValidate([NotNullWhen(false)] out string? field)
    {
        field = !EffectRange.Contains(CutoffHz, 10f, 20_000f) ? nameof(CutoffHz)
            : !EffectRange.Contains(Q, 0.1f, 10f) ? nameof(Q)
            : null;
        return field is null;
    }
}
