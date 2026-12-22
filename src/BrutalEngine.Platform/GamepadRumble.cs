using System;
using System.Globalization;

namespace BrutalEngine.Platform;

/// <summary>How strongly a gamepad's two motors rumble, and for how long.</summary>
/// <param name="LowFrequency">The strength of the low-frequency (heavy) motor, from 0 (off) to 1 (full).</param>
/// <param name="HighFrequency">The strength of the high-frequency (light) motor, from 0 (off) to 1 (full).</param>
/// <param name="Duration">
/// How long it lasts, rounded up to whole milliseconds; zero stops a rumble. A duration longer than 65.535 seconds is
/// cut to that, the longest SDL runs one for: rumble again to go on.
/// </param>
/// <remarks>
/// <para>
/// A plain value: the constructor stores every field as given, and <see cref="IPlatform.RumbleGamepad"/> checks them.
/// <c>default(GamepadRumble)</c> stops a rumble.
/// </para>
/// <para>
/// Equality compares every field; the strengths compare as <see cref="float.Equals(float)"/> does. Immutable and safe
/// to use from any thread. No member allocates, except <c>ToString</c>, which formats with the invariant culture.
/// </para>
/// </remarks>
public readonly record struct GamepadRumble(float LowFrequency, float HighFrequency, TimeSpan Duration)
{
    /// <summary>
    /// Returns every field in the record's usual form, for example
    /// <c>GamepadRumble { LowFrequency = 0.25, HighFrequency = 0.5, Duration = 00:00:01.5000000 }</c>.
    /// </summary>
    /// <returns>A diagnostic string, formatted with the invariant culture whatever the current culture is. Allocates.</returns>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"GamepadRumble {{ LowFrequency = {LowFrequency}, HighFrequency = {HighFrequency}, Duration = {Duration} }}");
}
