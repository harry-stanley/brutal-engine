using System;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A compressor: it turns a bus down while the bus is louder than a threshold, by a share of what is above it
/// (docs/design/audio.md section 3, "The DSP set").
/// </summary>
/// <remarks>
/// <para>
/// The reduction is in dB, the same for both sides, and follows the louder one: it grows with the attack time and shrinks
/// with the release time. It applies to the frame it was worked out from, without a delay, so a sudden peak passes before the
/// attack has set in.
/// </para>
/// <para>
/// The reduction is a <see cref="double"/>. A <see cref="float"/> would stop on its way, where one frame changes it by less
/// than it can hold: with a release of 2 s at 192,000 Hz, on the way from 40 to 13.5 dB, it stops 0.18 dB too high. After
/// each block a reduction too small to matter becomes 0.
/// </para>
/// <para>
/// A sample that is NaN or infinite turns nothing down and stays one: the mixer's last step makes it 0 and counts it.
/// </para>
/// <para>It holds no native memory. Threading: see <see cref="BusEffect"/>.</para>
/// </remarks>
/// <param name="sampleRate">The mixer's sample rate, in Hz.</param>
internal sealed class CompressorEffect(int sampleRate) : BusEffect
{
    // The smallest reduction that is kept from one block to the next, in dB.
    private const double SmallestReduction = 1e-30;

    private double _thresholdDb;
    private SettingRamp _makeupDb;

    // The reduction for each dB above the threshold.
    private double _slope;

    // What is left of the distance to the wanted reduction after one frame.
    private double _attack;
    private double _release;

    /// <summary>Gets how much the last block's end was turned down, in dB, without the make-up gain. For tests.</summary>
    internal double Reduction { get; private set; }

    public override void Dispose()
    {
        // Nothing to free: the state lives in the fields.
    }

    /// <summary>
    /// Takes the settings of a compressor. The reduction goes on from where it is and follows the new ones with the attack and the
    /// release; the next block moves to the new make-up gain in an even ramp of its dB.
    /// </summary>
    /// <param name="settings">Checked settings of a compressor.</param>
    internal override void Configure(in AudioEffectSettings settings)
    {
        CompressorSettings compressor = settings.CompressorParameters;
        _thresholdDb = compressor.ThresholdDb;
        _makeupDb.Set(compressor.MakeupDb);
        _slope = 1 - (1 / (double)compressor.Ratio);
        _attack = Dynamics.Smoothing(compressor.AttackMs, sampleRate);
        _release = Dynamics.Smoothing(compressor.ReleaseMs, sampleRate);
    }

    internal override void Process(Span<float> block)
    {
        double reduction = Reduction;
        for (int i = 0; i < block.Length; i += 2)
        {
            // Silence is minus infinity dB, which is below every threshold.
            double above = (20 * Math.Log10(Dynamics.Peak(block[i], block[i + 1]))) - _thresholdDb;
            double wanted = above > 0 ? above * _slope : 0;
            reduction = wanted + ((reduction - wanted) * (wanted > reduction ? _attack : _release));
            double gain = Math.Pow(10, (_makeupDb.At(i / 2) - reduction) / 20);
            block[i] = (float)(block[i] * gain);
            block[i + 1] = (float)(block[i + 1] * gain);
        }

        Reduction = reduction >= SmallestReduction ? reduction : 0;
        _makeupDb.EndBlock();
    }

    internal override void Reset()
    {
        Reduction = 0;
        _makeupDb.Reset();
    }
}
