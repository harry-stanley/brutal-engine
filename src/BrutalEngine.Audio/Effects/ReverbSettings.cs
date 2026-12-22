using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// The settings of a reverb, which will add the echoes of a room to a bus (docs/design/audio.md section 1, "Mixer setup
/// and effects", and section 3, "The DSP set"). Every field is a number without a unit, from 0 to 1.
/// </summary>
/// <param name="RoomSize">The size of the room, from 0 to 1: the higher it is, the longer the reverb will ring.</param>
/// <param name="Damping">
/// How much the room will absorb high frequencies, from 0 to 1: the higher it is, the duller the reverb will get as it
/// fades.
/// </param>
/// <param name="Wet">
/// The level of the reverb in the output, from 0 to 1: 0 is none, and the effect will scale it by 3, so 1 is a gain
/// of 3.
/// </param>
/// <param name="Dry">
/// The level of the original sound in the output, from 0 to 1: 0 is none, and the effect will scale it by 2, so 1 is a
/// gain of 2.
/// </param>
/// <param name="Width">
/// How far the reverb will spread between left and right, from 0 to 1: 0 is the same on both sides, 1 the full spread.
/// </param>
/// <remarks>
/// <para>
/// A plain value: setting a field checks nothing. The ranges above, edges included, are the ones
/// <see cref="AudioMixerSetup.FromJson"/> checks; the engine takes no mixer setup and plays no effects yet.
/// </para>
/// <para>
/// <c>default(ReverbSettings)</c> is valid but silent: its <see cref="Wet"/> and <see cref="Dry"/> are 0, so neither the
/// reverb nor the original sound will be heard.
/// </para>
/// <para>
/// Equality compares every field. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct ReverbSettings(float RoomSize, float Damping, float Wet, float Dry, float Width)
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
        field = !EffectRange.Contains(RoomSize, 0f, 1f) ? nameof(RoomSize)
            : !EffectRange.Contains(Damping, 0f, 1f) ? nameof(Damping)
            : !EffectRange.Contains(Wet, 0f, 1f) ? nameof(Wet)
            : !EffectRange.Contains(Dry, 0f, 1f) ? nameof(Dry)
            : !EffectRange.Contains(Width, 0f, 1f) ? nameof(Width)
            : null;
        return field is null;
    }
}
