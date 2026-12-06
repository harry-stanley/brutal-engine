using System.Globalization;

namespace BrutalEngine.Graphics;

/// <summary>The GPU time of one labelled pass of a completed frame (docs/design/graphics.md section 11).</summary>
/// <param name="PassIndex">
/// The pass's position among all the frame's render and compute passes, labelled or not, from 0 in recording order.
/// </param>
/// <param name="Label">The pass's label, as its description or <see cref="CommandList.BeginComputePass"/> gave it.</param>
/// <param name="Milliseconds">
/// The time between the pass's start and end timestamps, in milliseconds: the tick difference times the device's
/// <see cref="GraphicsLimits.TimestampPeriodNanoseconds"/>.
/// </param>
/// <remarks>
/// <see cref="GraphicsDevice.TryGetPassTimings"/> writes them. A plain immutable value: safe to copy and to use from any
/// thread. Equality compares every field. No member allocates, except <see cref="ToString"/>.
/// </remarks>
public readonly record struct PassTiming(int PassIndex, DebugLabel Label, double Milliseconds)
{
    /// <summary>
    /// Returns every field in the record's usual form, for example
    /// <c>PassTiming { PassIndex = 0, Label = DebugLabel(1:1), Milliseconds = 0.25 }</c>.
    /// </summary>
    /// <returns>A diagnostic string, formatted with the invariant culture whatever the current culture is. Allocates.</returns>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"PassTiming {{ PassIndex = {PassIndex}, Label = {Label}, Milliseconds = {Milliseconds} }}");
}
