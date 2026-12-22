using System;
using System.Runtime.Intrinsics;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A low-pass or high-pass filter of second order, from Robert Bristow-Johnson's Audio EQ Cookbook (docs/design/audio.md
/// section 3, "The DSP set"). At the cutoff its gain is Q itself.
/// </summary>
/// <remarks>
/// <para>
/// Each channel has two state values, in transposed direct form II. They and the coefficients are <see cref="double"/>: at a
/// low cutoff a <see cref="float"/> filter is off by a thousandth of full scale. The output is rounded to
/// <see cref="float"/> last, so nothing of that rounding comes back into the filter.
/// </para>
/// <para>
/// After each block a state value too small to matter becomes 0, so a filter on silence comes to rest. So does one that is NaN
/// or infinite, which would stay in the filter for good.
/// </para>
/// <para>It holds no native memory. Threading: see <see cref="BusEffect"/>.</para>
/// </remarks>
/// <param name="sampleRate">The mixer's sample rate, in Hz.</param>
internal sealed class BiquadEffect(int sampleRate) : BusEffect
{
    // The smallest magnitude a state value keeps from one block to the next: 600 dB below full scale.
    private const double SmallestState = 1e-30;

    private (double B0, double B1, double A1, double A2) _coefficients;

    // The left channel's value, then the right one's.
    private Vector128<double> _state1;
    private Vector128<double> _state2;

    public override void Dispose()
    {
        // Nothing to free: the state lives in the fields.
    }

    /// <summary>Computes a filter's coefficients, divided by <c>a0</c>. <c>b2</c> is the same as <c>b0</c>.</summary>
    /// <param name="kind"><see cref="AudioEffectKind.LowPass"/> or <see cref="AudioEffectKind.HighPass"/>.</param>
    /// <param name="cutoffHz">The cutoff, in Hz; one above 0.45 times the sample rate counts as that.</param>
    /// <param name="q">The quality factor.</param>
    /// <param name="sampleRate">The sample rate, in Hz.</param>
    /// <returns>The coefficients.</returns>
    internal static (double B0, double B1, double A1, double A2) Coefficients(AudioEffectKind kind, double cutoffHz, double q, int sampleRate)
    {
        double w = Math.Tau * Math.Min(cutoffHz, 0.45 * sampleRate) / sampleRate;
        double cos = Math.Cos(w);
        double alpha = Math.Sin(w) / (2 * q);
        double a0 = 1 + alpha;
        bool lowPass = kind == AudioEffectKind.LowPass;
        double b0 = (lowPass ? 1 - cos : 1 + cos) / 2 / a0;
        return (b0, lowPass ? 2 * b0 : -2 * b0, -2 * cos / a0, (1 - alpha) / a0);
    }

    /// <summary>
    /// Takes the settings of a filter. What it remembers of past sound stays, so a small change makes no click. A large one
    /// can: a low-pass filter on a steady 1 swings from -0.92 to 3.12 when its cutoff jumps from 1,000 to 20,000 Hz.
    /// </summary>
    /// <param name="settings">Checked settings of a low-pass or high-pass filter.</param>
    internal override void Configure(in AudioEffectSettings settings)
    {
        FilterSettings filter = settings.Filter;
        _coefficients = Coefficients(settings.Kind, filter.CutoffHz, filter.Q, sampleRate);
    }

    internal override void Process(Span<float> block)
    {
        (double b0, double b1, double a1, double a2) = _coefficients;
        (Vector128<double> state1, Vector128<double> state2) = (_state1, _state2);
        for (int i = 0; i < block.Length; i += 2)
        {
            var x = Vector128.Create((double)block[i], block[i + 1]);
            Vector128<double> y = (x * b0) + state1;
            state1 = (x * b1) + state2 - (y * a1);
            state2 = (x * b0) - (y * a2);
            block[i] = (float)y[0];
            block[i + 1] = (float)y[1];
        }

        _state1 = Settle(state1);
        _state2 = Settle(state2);
    }

    internal override void Reset() => (_state1, _state2) = (Vector128<double>.Zero, Vector128<double>.Zero);

    // Keeps a value whose magnitude is in range and makes any other one 0. NaN is in no range.
    private static Vector128<double> Settle(Vector128<double> state)
    {
        var size = Vector128.Abs(state);
        return state
            & Vector128.GreaterThanOrEqual(size, Vector128.Create(SmallestState))
            & Vector128.LessThanOrEqual(size, Vector128.Create(double.MaxValue));
    }
}
