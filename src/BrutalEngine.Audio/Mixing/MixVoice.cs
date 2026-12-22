using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The mixer's own record of the voice in a slot: all it needs to play the voice's clip, in native memory.
/// </summary>
/// <remarks>
/// Three gains are multiplied: each side's own (the volume times the pan law), the fade's and the pause's. The ramps of the
/// sides and of the step run over a whole block, whether the voice sounds in it or not; the other two go on only while it
/// plays. Audio thread only. A zeroed record is a slot with no voice. Allocates nothing.
/// </remarks>
internal unsafe struct MixVoice
{
    /// <summary>The voice, whose generation tells it from the slot's other voices; null while the slot has none.</summary>
    internal Handle Voice;

    /// <summary>The place of what it plays in the <see cref="Internal.SourceTable"/>.</summary>
    internal int Source;

    /// <summary>The slot of the bus it feeds, also from a fade slot.</summary>
    internal int Bus;

    /// <summary>The clip's first sample. The source's reference on the clip keeps it alive.</summary>
    internal void* Samples;

    /// <summary>The clip's sample format.</summary>
    internal AudioSampleFormat Format;

    /// <summary>The clip's channels: 1 or 2.</summary>
    internal int Channels;

    /// <summary>The number of the clip's samples, on all of its channels.</summary>
    internal int SampleCount;

    /// <summary>The clip's frames per second.</summary>
    internal int SampleRate;

    /// <summary>The place in the clip that plays next.</summary>
    internal ClipCursor Cursor;

    /// <summary>How far the place moves on behind each output frame, its ramp counted from the block's first one.</summary>
    internal StepRamp Step;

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

    /// <summary>
    /// Whether another voice has taken the slot: this one fades out in a fade slot and reports nothing, because the slot's
    /// completion word is the other one's.
    /// </summary>
    internal bool IsStolen;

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

    /// <summary>The gain of the fade-in, then of the fade-out, its frames counted from the one that plays next.</summary>
    internal GainRamp Fade;

    /// <summary>The gain of pausing and resuming, its frames counted from the one that plays next.</summary>
    internal GainRamp Pause;

    /// <summary>Gets whether the voice makes a sound that has to fade out: it has started, and no pause has silenced it.</summary>
    internal readonly bool IsHeard => HasStarted && Pause.Current > 0f;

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

    /// <summary>Gets how many output frames can play in a row before a pause has silenced the voice.</summary>
    internal readonly int FramesInARow => IsPaused ? Pause.FramesLeft : int.MaxValue;

    /// <summary>Takes a gain to another value: with a ramp, or at once while nothing of the voice has been heard.</summary>
    /// <param name="ramp">The gain, one of this voice's.</param>
    /// <param name="gain">The value.</param>
    /// <param name="frames">The ramp's length.</param>
    internal readonly void Change(ref GainRamp ramp, float gain, int frames) => ramp = HasStarted ? ramp.To(gain, frames) : new(gain);

    /// <summary>Takes the voice to another speed: with a ramp over the block, or at once while nothing has been heard.</summary>
    /// <param name="step">The step the block ends with.</param>
    internal void ChangeStep(ulong step) => Step = HasStarted ? Step.To(step) : new StepRamp(step);

    /// <summary>Starts the fade-out of the last stop, from the gain the fade has reached.</summary>
    /// <returns><see langword="false"/> when the voice makes no sound, so there is nothing to fade.</returns>
    internal bool FadeOut()
    {
        IsStopping = true;
        Fade = Fade.To(0f, StopFrames);
        return IsHeard;
    }

    /// <summary>Plays the clip from the voice's place on, adds it to a stretch of its bus and moves the voice on.</summary>
    /// <param name="output">Whole stereo frames of its bus, at most <see cref="FramesInARow"/>. What comes behind the clip's end stays as it is.</param>
    /// <param name="samples">Room for as many samples, which the voice's own are worked out in.</param>
    /// <param name="blockFrame">The place of the first frame in the block.</param>
    internal void AddTo(Span<float> output, Span<float> samples, int blockFrame)
    {
        // Sound: the clip holds SampleCount samples of its format, for as long as the voice's source isn't done.
        int frames = Format == AudioSampleFormat.Int16
            ? Resampler.Fill(samples, new ReadOnlySpan<short>(Samples, SampleCount), Channels, ref Cursor, Step, blockFrame)
            : Resampler.Fill(samples, new ReadOnlySpan<float>(Samples, SampleCount), Channels, ref Cursor, Step, blockFrame);
        bool ramps = Left.FramesLeft > 0 || Right.FramesLeft > 0 || Fade.FramesLeft > 0 || Pause.FramesLeft > 0;
        (float leftGain, float rightGain) = GainsAt(blockFrame, 0);
        for (int i = 0; i < frames; i++)
        {
            if (ramps)
            {
                (leftGain, rightGain) = GainsAt(blockFrame, i);
            }

            output[i * 2] += samples[i * 2] * leftGain;
            output[(i * 2) + 1] += samples[(i * 2) + 1] * rightGain;
        }

        Fade.Advance(frames);
        Pause.Advance(frames);
    }

    /// <summary>Moves on by the output frames a voice is late, before its first one, at the speed it starts with.</summary>
    /// <param name="frames">The frames, 0 or more.</param>
    internal void Skip(long frames)
    {
        Fade.Advance(frames);
        Cursor.Advance((UInt128)frames * Step.Last);
    }

    private readonly (float Left, float Right) GainsAt(int blockFrame, int ahead)
    {
        float gain = Fade.At(ahead) * Pause.At(ahead);
        return (Left.At(blockFrame + ahead) * gain, Right.At(blockFrame + ahead) * gain);
    }
}
