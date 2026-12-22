using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The mixer's own record of the voice in a slot: all it needs to play the voice's clip, in native memory.
/// </summary>
/// <remarks>
/// Two gains are multiplied: each side's own (the volume times the pan law) and the fade's. The sides' ramps run over a
/// whole block, whether the voice sounds in all of it or not; the fade moves with the clip. Audio thread only. A zeroed
/// record is a slot with no voice. Allocates nothing.
/// </remarks>
internal unsafe struct MixVoice
{
    /// <summary>The voice, whose generation tells it from the slot's other voices; null while the slot has none.</summary>
    internal Handle Voice;

    /// <summary>The clip's first sample. The voice's reference on the clip keeps it alive.</summary>
    internal void* Samples;

    /// <summary>The clip's sample format.</summary>
    internal AudioSampleFormat Format;

    /// <summary>The clip's channels: 1 or 2.</summary>
    internal int Channels;

    /// <summary>The clip's length in frames.</summary>
    internal long FrameCount;

    /// <summary>The clip's frame a repeat starts from; less than <see cref="FrameCount"/>.</summary>
    internal long LoopStartFrame;

    /// <summary>The repeats still to come; -1 for until stopped.</summary>
    internal int LoopsLeft;

    /// <summary>The clip's frame that plays next; less than <see cref="FrameCount"/>.</summary>
    internal long Position;

    /// <summary>The output frame the voice starts at.</summary>
    internal long StartAt;

    /// <summary>Whether the voice's first frame has been played.</summary>
    internal bool HasStarted;

    /// <summary>The state the owner thread was last told.</summary>
    internal AudioVoiceState Reported;

    /// <summary>The volume last asked for.</summary>
    internal float Volume;

    /// <summary>The pan last asked for.</summary>
    internal float Pan;

    /// <summary>The gain of the left side, its frames counted from the block's first one.</summary>
    internal GainRamp Left;

    /// <summary>The gain of the right side, its frames counted from the block's first one.</summary>
    internal GainRamp Right;

    /// <summary>The gain of the fade-in, its frames counted from <see cref="Position"/>.</summary>
    internal GainRamp Fade;

    /// <summary>Gets the state to tell the owner thread.</summary>
    internal readonly AudioVoiceState State => HasStarted ? AudioVoiceState.Playing : AudioVoiceState.Pending;

    /// <summary>Takes a gain to another value: with a ramp, or at once while nothing of the voice has been heard.</summary>
    /// <param name="ramp">The gain, one of this voice's.</param>
    /// <param name="gain">The value.</param>
    /// <param name="frames">The ramp's length.</param>
    internal readonly void Change(ref GainRamp ramp, float gain, int frames) => ramp = HasStarted ? ramp.To(gain, frames) : new(gain);

    /// <summary>Adds the clip's frames from <see cref="Position"/> on to a stretch of the output, without moving on.</summary>
    /// <param name="output">Whole stereo frames, at most as many as the clip has left.</param>
    /// <param name="blockFrame">The place of its first frame in the block.</param>
    internal readonly void AddTo(Span<float> output, int blockFrame)
    {
        // A mono clip's one sample plays on both sides.
        int right = Channels - 1;
        long sample = Position * Channels;
        bool ramps = Left.FramesLeft > 0 || Right.FramesLeft > 0 || Fade.FramesLeft > 0;
        (float leftGain, float rightGain) = GainsAt(blockFrame, 0);
        for (int i = 0; i + 1 < output.Length; i += 2)
        {
            if (ramps)
            {
                (leftGain, rightGain) = GainsAt(blockFrame, i / 2);
            }

            output[i] += SampleAt(sample) * leftGain;
            output[i + 1] += SampleAt(sample + right) * rightGain;
            sample += Channels;
        }
    }

    /// <summary>
    /// Moves the clip on by any number of frames, from its end to the loop start for as long as repeats are left, and the
    /// fade with it.
    /// </summary>
    /// <param name="frames">The frames, 0 or more.</param>
    /// <returns><see langword="false"/> when that goes past the voice's last frame: the voice has ended.</returns>
    internal bool Advance(long frames)
    {
        Fade.Advance(frames);
        long left = FrameCount - Position;
        if (frames < left)
        {
            Position += frames;
            return true;
        }

        // The whole repeats that lie behind, and how far into the one after them.
        (long repeats, long into) = Math.DivRem(frames - left, FrameCount - LoopStartFrame);
        if (LoopsLeft >= 0)
        {
            if (repeats >= LoopsLeft)
            {
                return false;
            }

            LoopsLeft -= (int)repeats + 1;
        }

        Position = LoopStartFrame + into;
        return true;
    }

    private readonly (float Left, float Right) GainsAt(int blockFrame, int ahead)
    {
        float gain = Fade.At(ahead);
        return (Left.At(blockFrame + ahead) * gain, Right.At(blockFrame + ahead) * gain);
    }

    // Sound: the clip holds FrameCount * Channels samples of its format, and AddTo reads no frame past the last one.
    private readonly float SampleAt(long index) => Format == AudioSampleFormat.Int16
        ? ((short*)Samples)[index] * (1f / 32_768f)
        : ((float*)Samples)[index];
}
