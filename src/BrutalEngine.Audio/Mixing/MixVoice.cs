using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// The mixer's own record of the voice in a slot: all it needs to play the voice's clip, in native memory.
/// </summary>
/// <remarks>Audio thread only. A zeroed record is a slot with no voice. Allocates nothing.</remarks>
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

    /// <summary>The clip's frame that plays next; less than <see cref="FrameCount"/>.</summary>
    internal long Position;

    /// <summary>The output frame the voice starts at.</summary>
    internal long StartAt;

    /// <summary>The gain of the left side: the volume times the pan law.</summary>
    internal float LeftGain;

    /// <summary>The gain of the right side: the volume times the pan law.</summary>
    internal float RightGain;

    /// <summary>Adds the clip's frames from <see cref="Position"/> on to a stretch of the output, without moving on.</summary>
    /// <param name="output">Whole stereo frames, at most as many as the clip has left.</param>
    internal readonly void AddTo(Span<float> output)
    {
        // A mono clip's one sample plays on both sides.
        int right = Channels - 1;
        long sample = Position * Channels;
        for (int i = 0; i + 1 < output.Length; i += 2)
        {
            output[i] += SampleAt(sample) * LeftGain;
            output[i + 1] += SampleAt(sample + right) * RightGain;
            sample += Channels;
        }
    }

    // Sound: the clip holds FrameCount * Channels samples of its format, and AddTo reads no frame past the last one.
    private readonly float SampleAt(long index) => Format == AudioSampleFormat.Int16
        ? ((short*)Samples)[index] * (1f / 32_768f)
        : ((float*)Samples)[index];
}
