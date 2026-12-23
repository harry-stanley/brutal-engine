using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// The settings of a limiter, which keeps a bus from getting louder than a ceiling (docs/design/audio.md section 1, "Mixer
/// setup and effects", and section 3, "The DSP set"). It delays the bus by 1 ms: everything alike on <c>master</c>, but on
/// another bus only what plays there.
/// </summary>
/// <param name="CeilingDb">
/// The highest level a sample leaves the limiter with, in dBFS, from -12 to 0: 0 is full scale, a sample value of 1. The
/// bus's volume comes after it, so one above 1 takes the bus above the ceiling again.
/// </param>
/// <param name="ReleaseMs">
/// The time constant, in milliseconds, with which the gain recovers after a peak, from 10 to 1,000: after this time 63 % of
/// the way back is done. Before a peak the gain drops at once.
/// </param>
/// <remarks>
/// <para>
/// A plain value: setting a field checks nothing. The ranges above, edges included, are the ones
/// <see cref="AudioMixerSetup.FromJson"/> checks.
/// </para>
/// <para>
/// Construct it with both values: <c>default(LimiterSettings)</c> isn't valid, because its <see cref="ReleaseMs"/> of 0
/// is out of range.
/// </para>
/// <para>
/// A limiter that gets other settings while it plays moves its ceiling to the new one in an even ramp over one block of 256
/// frames, without a click; no sample is above the ceiling of its own frame. The release time applies at once.
/// </para>
/// <para>
/// Equality compares both fields. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct LimiterSettings(float CeilingDb, float ReleaseMs)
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
        field = !EffectRange.Contains(CeilingDb, -12f, 0f) ? nameof(CeilingDb)
            : !EffectRange.Contains(ReleaseMs, 10f, 1_000f) ? nameof(ReleaseMs)
            : null;
        return field is null;
    }
}
