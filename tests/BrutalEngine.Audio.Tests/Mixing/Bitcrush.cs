using System;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The example of a game's own effect in docs/design/audio.md, "Levels of control".</summary>
internal sealed class Bitcrush : IAudioEffect
{
    private readonly float _step = 1f / 16f;

    public void Prepare(AudioFormat format, int maxBlockFrames)
    {
    }

    public void Process(Span<float> block)
    {
        for (int i = 0; i < block.Length; i++)
        {
            block[i] = MathF.Round(block[i] / _step) * _step;
        }
    }

    public void Reset()
    {
    }

    public void Dispose()
    {
    }
}
