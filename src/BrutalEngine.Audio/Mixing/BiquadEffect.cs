using System;
using System.Runtime.Intrinsics;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A low-pass or high-pass filter of second order, with the response of the ones in Robert Bristow-Johnson's Audio EQ
/// Cookbook (docs/design/audio.md section 3, "The DSP set"). At the cutoff its gain is Q itself.
/// </summary>
/// <remarks>
/// <para>
/// It is a state-variable filter with trapezoidal integrators (Vadim Zavalishin, "The Art of VA Filter Design"). Each channel
/// has two state values, one for each integrator, which mean the same whatever the settings are. In a direct form they don't,
/// and a cutoff that jumps from 20,000 to 200 Hz can make a burst of 21 times full scale.
/// </para>
/// <para>
/// The state and the coefficients are <see cref="double"/>: at a low cutoff a <see cref="float"/> filter is off by a
/// thousandth of full scale. The output is rounded to <see cref="float"/> last, so nothing of that rounding comes back into
/// the filter.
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

    private bool _isLowPass;
    private SettingRamp _g;
    private SettingRamp _k;

    // The left channel's value, then the right one's.
    private Vector128<double> _state1;
    private Vector128<double> _state2;

    public override void Dispose()
    {
        // Nothing to free: the state lives in the fields.
    }

    /// <summary>Computes a filter's coefficients, which are the same for a low-pass and a high-pass one.</summary>
    /// <param name="cutoffHz">The cutoff, in Hz; one above 0.45 times the sample rate counts as that.</param>
    /// <param name="q">The quality factor.</param>
    /// <param name="sampleRate">The sample rate, in Hz.</param>
    /// <returns>The factor of both integrators, and the damping.</returns>
    internal static (double G, double K) Coefficients(double cutoffHz, double q, int sampleRate) =>
        (Math.Tan(Math.PI * Math.Min(cutoffHz, 0.45 * sampleRate) / sampleRate), 1 / q);

    /// <summary>
    /// Takes the settings of a filter. What it remembers of past sound stays, and the next block moves to them in an even ramp of
    /// the coefficients.
    /// </summary>
    /// <param name="settings">Checked settings of a low-pass or high-pass filter.</param>
    internal override void Configure(in AudioEffectSettings settings)
    {
        FilterSettings filter = settings.Filter;
        _isLowPass = settings.Kind == AudioEffectKind.LowPass;
        (double g, double k) = Coefficients(filter.CutoffHz, filter.Q, sampleRate);
        _g.Set(g);
        _k.Set(k);
    }

    internal override void Process(Span<float> block)
    {
        bool isMoving = _g.IsMoving || _k.IsMoving;
        (double g, double k, double a) = (0, 0, 0);
        (Vector128<double> state1, Vector128<double> state2) = (_state1, _state2);
        for (int i = 0; i < block.Length; i += 2)
        {
            if (i == 0 || isMoving)
            {
                (g, k) = (_g.At(i / 2), _k.At(i / 2));
                a = 1 / (1 + (g * (g + k)));
            }

            var x = Vector128.Create((double)block[i], block[i + 1]);
            Vector128<double> band = (state1 + ((x - state2) * g)) * a;
            Vector128<double> low = state2 + (band * g);
            state1 = band + band - state1;
            state2 = low + low - state2;
            Vector128<double> y = _isLowPass ? low : x - (band * k) - low;
            block[i] = (float)y[0];
            block[i + 1] = (float)y[1];
        }

        _state1 = Settle(state1);
        _state2 = Settle(state2);
        _g.EndBlock();
        _k.EndBlock();
    }

    internal override void Reset()
    {
        (_state1, _state2) = (Vector128<double>.Zero, Vector128<double>.Zero);
        _g.Reset();
        _k.Reset();
    }

    // Keeps a value whose magnitude is in range and makes any other one 0. NaN is in no range.
    private static Vector128<double> Settle(Vector128<double> state)
    {
        var size = Vector128.Abs(state);
        return state
            & Vector128.GreaterThanOrEqual(size, Vector128.Create(SmallestState))
            & Vector128.LessThanOrEqual(size, Vector128.Create(double.MaxValue));
    }
}
