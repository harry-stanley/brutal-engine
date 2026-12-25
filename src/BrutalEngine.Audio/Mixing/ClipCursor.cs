using System;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// A voice's place in its clip, exact to 2^-32 of a frame, with the repeats still to come (docs/design/audio.md section 3,
/// "Resampling").
/// </summary>
/// <remarks>
/// Places are 32.32 fixed point: the frame in the upper half, the fraction towards the next one in the lower. No clip has
/// 2^31 frames, so there is room for a step behind the last one. A value; allocates nothing.
/// </remarks>
/// <param name="frameCount">The clip's length in frames, from 1 to 2^31 - 1.</param>
/// <param name="startFrame">The frame the first pass starts from; less than <paramref name="frameCount"/>.</param>
/// <param name="loopStartFrame">The frame a repeat starts from; less than <paramref name="frameCount"/>.</param>
/// <param name="loops">The repeats behind the first pass; -1 for without end.</param>
internal struct ClipCursor(long frameCount, long startFrame, long loopStartFrame, int loops)
{
    private readonly long _frameCount = frameCount;
    private readonly long _loopStartFrame = loopStartFrame;
    private int _loopsLeft = loops;
    private bool _repeats;

    /// <summary>Gets the place that plays next, in 32.32 fixed point; the clip's length once the last pass is over.</summary>
    internal ulong Position { get; private set; } = (ulong)startFrame * Resampler.One;

    /// <summary>Gets whether the last pass is over, so nothing is left to play.</summary>
    internal readonly bool HasEnded => Position == End;

    /// <summary>Gets the frame at or right before the place.</summary>
    internal readonly long Frame => (long)(Position / Resampler.One);

    /// <summary>Gets how far the place is behind <see cref="Frame"/>, in units of 2^-32 of a frame.</summary>
    internal readonly uint Fraction => (uint)Position;

    /// <summary>
    /// Gets the frames heard around <see cref="Frame"/>: the one before it and the two behind it, over the joints of the
    /// loop. -1 is silence: before the clip's first frame, and behind the last pass.
    /// </summary>
    internal readonly (long Before, long Next, long AfterNext) Neighbours =>
        (_repeats && Frame == _loopStartFrame ? _frameCount - 1 : Frame - 1, FrameAhead(1), FrameAhead(2));

    private readonly ulong End => (ulong)_frameCount * Resampler.One;

    /// <summary>
    /// Moves on by any distance, from the clip's end to the loop start for as long as repeats are left. Behind the end of
    /// the last pass it stays there.
    /// </summary>
    /// <param name="distance">The distance in 32.32 fixed point; past 2^64 for a voice that is very late.</param>
    internal void Advance(UInt128 distance)
    {
        ulong left = End - Position;
        if (distance < left)
        {
            Position += (ulong)distance;
            return;
        }

        // The whole repeats that lie behind, and how far into the one after them.
        ulong loopStart = (ulong)_loopStartFrame * Resampler.One;
        (UInt128 repeats, UInt128 into) = UInt128.DivRem(distance - left, End - loopStart);
        if (_loopsLeft >= 0)
        {
            if (repeats >= (uint)_loopsLeft)
            {
                _loopsLeft = 0;
                Position = End;
                return;
            }

            _loopsLeft -= (int)repeats + 1;
        }

        _repeats = true;
        Position = loopStart + (ulong)into;
    }

    /// <summary>
    /// Gets the same place in a stretch of frames that starts at a frame of this one and isn't repeated: a stream is played in
    /// such stretches.
    /// </summary>
    /// <param name="start">The frame the stretch starts at, not behind <see cref="Frame"/>.</param>
    /// <param name="frameCount">Its length, 0 or more. A place behind its end becomes the end.</param>
    internal readonly ClipCursor In(int start, int frameCount) =>
        new(frameCount, 0, 0, 0) { Position = Math.Min(Position - ((ulong)start * Resampler.One), (ulong)frameCount * Resampler.One) };

    private readonly long FrameAhead(int frames)
    {
        long past = Frame + frames - _frameCount;
        if (past < 0)
        {
            return Frame + frames;
        }

        // A loop can be shorter than the way ahead, so this may be more than one repeat on.
        (long repeats, long into) = Math.DivRem(past, _frameCount - _loopStartFrame);
        return _loopsLeft < 0 || repeats < _loopsLeft ? _loopStartFrame + into : -1;
    }
}
