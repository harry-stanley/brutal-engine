namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A setting of an effect that acts on the sound directly: a new value is reached in a straight line over the next block, so
/// that it makes no click (docs/design/audio.md section 3, "The DSP set").
/// </summary>
/// <remarks>
/// <para>
/// The first frame of the block has already left the old value, and the last one has exactly the new. Before the first block
/// there is no sound that could click, so a value applies at once. Of several values between two blocks the last one counts.
/// </para>
/// <para>
/// A voice's ramps are other types: a <see cref="GainRamp"/> is a <see cref="float"/> and of any length, and a new one can
/// start in the middle of another. A value; allocates nothing.
/// </para>
/// </remarks>
internal struct SettingRamp
{
    private double _from;
    private double _to;
    private bool _hasPlayed;

    /// <summary>Gets whether the frames of the next block have different values.</summary>
    internal readonly bool IsMoving => _from != _to;

    /// <summary>Sets the value that the next block ends with.</summary>
    /// <param name="value">The value, finite.</param>
    internal void Set(double value)
    {
        _to = value;
        _from = _hasPlayed ? _from : value;
    }

    /// <summary>Gets the value for a frame of the next block.</summary>
    /// <param name="frame">The frame, from 0 to <see cref="Mixer.BlockFrames"/> - 1.</param>
    internal readonly double At(int frame) =>
        frame == Mixer.BlockFrames - 1 ? _to : _from + ((_to - _from) * ((frame + 1) / (double)Mixer.BlockFrames));

    /// <summary>Notes that a block has been played, which always completes the ramp.</summary>
    internal void EndBlock() => (_from, _hasPlayed) = (_to, true);

    /// <summary>Forgets that anything has been played: the last value, and any before the next block, apply at once.</summary>
    internal void Reset() => (_from, _hasPlayed) = (_to, false);
}
