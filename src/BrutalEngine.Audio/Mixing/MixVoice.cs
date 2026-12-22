using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The mixer's own record of the voice in a slot: all it needs to play the voice's clip, in native memory.
/// </summary>
/// <remarks>
/// Three gains are multiplied: each side's own (the volume times the pan law), the fade's and the pause's. The sides' ramps
/// run over a whole block, whether the voice sounds in it or not; the other two move with the clip. Audio thread only. A
/// zeroed record is a slot with no voice. Allocates nothing.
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

    /// <summary>
    /// The output frame the voice was asked to start at, which has passed for a late voice. When it passes while the voice is
    /// paused, it moves to the resume.
    /// </summary>
    internal long StartAt;

    /// <summary>Whether the voice's first frame has been played.</summary>
    internal bool HasStarted;

    /// <summary>Whether the voice was last asked to pause, or to start paused, rather than to play on.</summary>
    internal bool IsPaused;

    /// <summary>The frame of the last stop taken; a frame no voice reaches when there was none.</summary>
    internal long StopAt;

    /// <summary>The length of that stop's fade-out.</summary>
    internal int StopFrames;

    /// <summary>Why that stop ends the voice.</summary>
    internal AudioFinishReason StopReason;

    /// <summary>Whether a stop's frame has come: the voice fades out, and finishes for the stop's reason however it ends.</summary>
    internal bool IsStopping;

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

    /// <summary>The gain of the fade-in, then of the fade-out, its frames counted from <see cref="Position"/>.</summary>
    internal GainRamp Fade;

    /// <summary>The gain of pausing and resuming, its frames counted from <see cref="Position"/>.</summary>
    internal GainRamp Pause;

    /// <summary>Gets whether the voice is paused and silent: its clip doesn't move until it's resumed.</summary>
    internal readonly bool IsHeld => IsPaused && Pause.FramesLeft == 0;

    /// <summary>Gets whether a fade-out has silenced the voice, or a pause during one.</summary>
    internal readonly bool HasFadedOut => IsStopping && (Fade.FramesLeft == 0 || IsHeld);

    /// <summary>Gets the state to tell the owner thread.</summary>
    internal readonly AudioVoiceState State =>
        IsStopping ? AudioVoiceState.Stopping
        : IsHeld ? AudioVoiceState.Paused
        : HasStarted ? AudioVoiceState.Playing
        : AudioVoiceState.Pending;

    /// <summary>Gets how many frames can play in a row: up to the clip's end, or to the end of a pause's ramp.</summary>
    internal readonly long FramesInARow =>
        IsPaused ? Math.Min(FrameCount - Position, Pause.FramesLeft) : FrameCount - Position;

    /// <summary>Takes a gain to another value: with a ramp, or at once while nothing of the voice has been heard.</summary>
    /// <param name="ramp">The gain, one of this voice's.</param>
    /// <param name="gain">The value.</param>
    /// <param name="frames">The ramp's length.</param>
    internal readonly void Change(ref GainRamp ramp, float gain, int frames) => ramp = HasStarted ? ramp.To(gain, frames) : new(gain);

    /// <summary>Starts the fade-out of the last stop, from the gain the fade has reached.</summary>
    /// <returns><see langword="false"/> when the voice makes no sound, so there is nothing to fade.</returns>
    internal bool FadeOut()
    {
        IsStopping = true;
        Fade = Fade.To(0f, StopFrames);
        return HasStarted && Pause.Current > 0f;
    }

    /// <summary>Adds the clip's frames from <see cref="Position"/> on to a stretch of the output, without moving on.</summary>
    /// <param name="output">Whole stereo frames, at most <see cref="FramesInARow"/>.</param>
    /// <param name="blockFrame">The place of its first frame in the block.</param>
    internal readonly void AddTo(Span<float> output, int blockFrame)
    {
        // A mono clip's one sample plays on both sides.
        int right = Channels - 1;
        long sample = Position * Channels;
        bool ramps = Left.FramesLeft > 0 || Right.FramesLeft > 0 || Fade.FramesLeft > 0 || Pause.FramesLeft > 0;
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
    /// fade and the pause's ramp with it.
    /// </summary>
    /// <param name="frames">The frames, 0 or more.</param>
    /// <returns><see langword="false"/> when that goes past the voice's last frame: the voice has ended.</returns>
    internal bool Advance(long frames)
    {
        Fade.Advance(frames);
        Pause.Advance(frames);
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
        float gain = Fade.At(ahead) * Pause.At(ahead);
        return (Left.At(blockFrame + ahead) * gain, Right.At(blockFrame + ahead) * gain);
    }

    // Sound: the clip holds FrameCount * Channels samples of its format, and AddTo reads no frame past the last one.
    private readonly float SampleAt(long index) => Format == AudioSampleFormat.Int16
        ? ((short*)Samples)[index] * (1f / 32_768f)
        : ((float*)Samples)[index];
}
