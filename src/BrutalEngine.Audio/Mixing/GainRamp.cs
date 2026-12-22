using System;

namespace BrutalEngine.Audio.Mixing;

/// <summary>A gain that goes in a straight line from one value to another over some frames, and then stays there.</summary>
/// <remarks>
/// Frame k of N, from 0 on, has <c>from + (to - from) * ((k + 1) / N)</c>: the first frame has already left the old value,
/// and the last one has exactly the new. Each gain is worked out from its frame's own number, so no error builds up over a
/// long ramp. A value; allocates nothing.
/// </remarks>
/// <param name="gain">The gain it stays at.</param>
internal struct GainRamp(float gain)
{
    private readonly float _to = gain;
    private float _from;
    private int _frames;
    private int _done;

    /// <summary>Gets the frames left until the gain stays the same; 0 when it does already.</summary>
    internal readonly int FramesLeft => _frames - _done;

    /// <summary>Gets the gain the last frame had.</summary>
    internal readonly float Current => At(-1);

    /// <summary>Gets the gain of a frame still to come.</summary>
    /// <param name="ahead">How many frames come before it; at most a block's.</param>
    internal readonly float At(int ahead)
    {
        int frame = _done + ahead + 1;
        return frame < _frames ? _from + ((_to - _from) * (frame / (float)_frames)) : _to;
    }

    /// <summary>Makes a ramp from the current gain to another one.</summary>
    /// <param name="gain">The gain it ends at.</param>
    /// <param name="frames">Its length; 0 for at once.</param>
    internal readonly GainRamp To(float gain, int frames) => new(gain) { _from = Current, _frames = frames };

    /// <summary>Moves on by any number of frames.</summary>
    /// <param name="frames">The frames, 0 or more.</param>
    internal void Advance(long frames) => _done += (int)Math.Min(frames, FramesLeft);
}
