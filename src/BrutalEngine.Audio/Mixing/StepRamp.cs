namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// How far a voice moves on in its clip from one output frame to the next, in 32.32 fixed point: the same all the time, or
/// in an even ramp over one block.
/// </summary>
/// <remarks>
/// Behind frame k of the block's N, from 0 on, comes <c>from + (to - from) * (k + 1) / N</c>, with the change cut to a whole
/// unit, so the last frame of the block has exactly the new step. A value; allocates nothing.
/// </remarks>
/// <param name="from">The step the block before ended with.</param>
/// <param name="to">The step this block ends with.</param>
internal readonly struct StepRamp(ulong from, ulong to)
{
    private readonly long _from = (long)from;
    private readonly long _to = (long)to;

    /// <summary>Makes a step that stays the same.</summary>
    /// <param name="step">The step.</param>
    internal StepRamp(ulong step)
        : this(step, step)
    {
    }

    /// <summary>Gets the step the block ends with, which is the one of every block after it.</summary>
    internal ulong Last => (ulong)_to;

    /// <summary>Gets the step behind a frame of the block.</summary>
    /// <param name="blockFrame">The frame's place in the block.</param>
    internal ulong At(int blockFrame) => (ulong)(_from + ((_to - _from) * (blockFrame + 1) / Mixer.BlockFrames));

    /// <summary>Makes a ramp over the same block to another step.</summary>
    /// <param name="step">The step the block ends with.</param>
    internal StepRamp To(ulong step) => new((ulong)_from, step);
}
