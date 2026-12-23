using System;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A limiter: no sample of a bus leaves it above a ceiling (docs/design/audio.md section 3, "The DSP set"). It delays the bus
/// by 1 ms, so that it can turn down what comes before a peak along with the peak.
/// </summary>
/// <remarks>
/// <para>
/// The window is the frames in the delay line and the new one. The gain is the same for both sides. It drops at once to what
/// the loudest frame of the window needs, and goes back up with the release time once that frame has left. A bus that stays
/// below the ceiling comes out bit for bit, only later.
/// </para>
/// <para>
/// The loudest frame is found with a queue of falling peaks: a new frame removes the quieter ones at the end, because they
/// leave the window before it and can't be its loudest any more. So the first one is always the loudest, and a frame costs
/// about one step however long the window is.
/// </para>
/// <para>
/// A sample that is NaN or infinite turns nothing down and stays one: the mixer's last step makes it 0 and counts it.
/// </para>
/// <para>
/// Memory: one 64-byte aligned block from the allocator, for the delay line and the queue; only the constructor allocates.
/// Threading: see <see cref="BusEffect"/>.
/// </para>
/// </remarks>
internal sealed unsafe class LimiterEffect : BusEffect
{
    private const nuint BlockAlignment = 64;

    private readonly INativeAllocator _allocator;
    private readonly int _sampleRate;
    private readonly int _delay;
    private float* _memory;

    // The highest magnitude that leaves, and what is left of the distance to the wanted gain after one frame.
    private SettingRamp _ceiling;
    private double _release;

    // A double: a float would stop on its way back to 1, where a frame changes it by less than it can hold. With a release of
    // 1 s at 192,000 Hz it stops at 0.994, and a quiet bus never comes out unchanged again.
    private double _gain;

    // The place in the delay line of its oldest frame, where the next one goes; and the first of the peaks and their number.
    private int _oldest;
    private int _first;
    private int _count;

    /// <summary>Makes a limiter without settings, as if silence had come before.</summary>
    /// <param name="sampleRate">The mixer's sample rate, in Hz.</param>
    /// <param name="allocator">Where the memory comes from; it must outlive the limiter.</param>
    /// <exception cref="OutOfMemoryException">The allocator failed.</exception>
    internal LimiterEffect(int sampleRate, INativeAllocator allocator)
    {
        _allocator = allocator;
        _sampleRate = sampleRate;
        _delay = (sampleRate + 500) / 1_000;

        // Sound: the size is two samples for each frame of the delay line and a peak for each frame of the window, which has one
        // more, and Allocate never returns null. Reset writes all of it.
        _memory = (float*)allocator.Allocate((nuint)(((_delay * 2) + _delay + 1) * sizeof(float)), BlockAlignment);
        Reset();
    }

    // Sound, both: _memory is live until Dispose, after which no member is used, and holds the delay line's stereo frames,
    // then one peak for each frame of the window.
    private Span<float> Line => new(_memory, _delay * 2);

    private Span<float> Peaks => new(_memory + (_delay * 2), _delay + 1);

    public override void Dispose()
    {
        // Sound: the memory came from this allocator; Free ignores the null left by an earlier Dispose.
        _allocator.Free(_memory);
        _memory = null;
    }

    /// <summary>
    /// Takes the settings of a limiter. The sound in the delay line stays, and the gain goes on from where it is. The next block
    /// moves to the new ceiling in an even ramp; none of its samples is above the ceiling of its own frame.
    /// </summary>
    /// <param name="settings">Checked settings of a limiter.</param>
    internal override void Configure(in AudioEffectSettings settings)
    {
        LimiterSettings limiter = settings.LimiterParameters;
        _ceiling.Set((float)Math.Pow(10, limiter.CeilingDb / 20.0));
        _release = Dynamics.Smoothing(limiter.ReleaseMs, _sampleRate);
    }

    internal override void Process(Span<float> block)
    {
        Span<float> line = Line;
        Span<float> peaks = Peaks;
        for (int i = 0; i < block.Length; i += 2)
        {
            float ceiling = (float)_ceiling.At(i / 2);
            Enter(peaks, Dynamics.Peak(block[i], block[i + 1]));

            // In a silent window the quotient is infinite, which asks for a gain of 1.
            double wanted = Math.Min(1, ceiling / (double)peaks[_first]);
            _gain = wanted < _gain ? wanted : wanted + ((_gain - wanted) * _release);

            Span<float> place = line.Slice(_oldest * 2, 2);
            (float left, float right) = (place[0], place[1]);
            (place[0], place[1]) = (block[i], block[i + 1]);
            _oldest = _oldest + 1 == _delay ? 0 : _oldest + 1;
            (block[i], block[i + 1]) = (Limit(left, ceiling), Limit(right, ceiling));

            Leave(peaks, Dynamics.Peak(left, right));
        }

        _ceiling.EndBlock();
    }

    internal override void Reset()
    {
        // The window is silent: as many peaks of 0 as the delay line has frames.
        Line.Clear();
        Peaks.Clear();
        (_gain, _oldest, _first, _count) = (1, 0, 0, _delay);
        _ceiling.Reset();
    }

    // Adds the peak of a new frame, behind those that are at least as high. A window's worth of peaks always fits.
    private void Enter(Span<float> peaks, float peak)
    {
        while (_count > 0 && peaks[(_first + _count - 1) % peaks.Length] < peak)
        {
            _count--;
        }

        peaks[(_first + _count) % peaks.Length] = peak;
        _count++;
    }

    // The oldest frame leaves the window. Its peak is the first one, unless a higher one behind it has removed it.
    private void Leave(ReadOnlySpan<float> peaks, float peak)
    {
        if (peaks[_first] == peak)
        {
            _first = (_first + 1) % peaks.Length;
            _count--;
        }
    }

    // The gain alone keeps the sample at the ceiling, because it is a double: as a float it could end one step above it. The
    // clamp is there so that the promise doesn't rest on how the numbers round.
    private float Limit(float sample, float ceiling) =>
        float.IsFinite(sample) ? Math.Clamp((float)(sample * _gain), -ceiling, ceiling) : sample;
}
