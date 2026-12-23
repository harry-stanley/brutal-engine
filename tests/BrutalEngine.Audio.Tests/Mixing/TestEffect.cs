using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// An effect whose processing a test gives. A setup names it as a custom effect, and <see cref="Named"/> makes the engine's
/// slots from those names. With an allocator it holds a native block, so a leak check sees whether it was disposed. One that
/// runs after its disposal makes NaN.
/// </summary>
internal sealed unsafe class TestEffect(TestEffect.Processor? process = null, INativeAllocator? allocator = null) : BusEffect
{
    // Sound: only ever passed back to the allocator it came from, once.
    private void* _memory = allocator is null ? null : allocator.Allocate(64, 64);

    /// <summary>Changes a block in place.</summary>
    public delegate void Processor(Span<float> block);

    /// <summary>The settings it was configured with.</summary>
    public AudioEffectSettings Settings { get; private set; }

    /// <summary>Whether it takes its settings for a filter's, which throws for any other kind.</summary>
    public bool ReadsAFilter { get; set; }

    /// <summary>An effect of the engine's own that does what this one is asked to do.</summary>
    public BusEffect? Inner { get; init; }

    /// <summary>The blocks it has processed.</summary>
    public int Blocks { get; private set; }

    /// <summary>How often it was disposed.</summary>
    public int Disposals { get; private set; }

    /// <summary>Makes the effect that stands behind each custom name, and none for any other kind.</summary>
    public static Func<AudioEffectSettings, BusEffect?> Named(IReadOnlyDictionary<string, TestEffect> effects) =>
        settings => settings.Kind == AudioEffectKind.Custom ? effects[settings.CustomName] : null;

    /// <summary>Multiplies every sample.</summary>
    public static TestEffect Times(float factor) => new(block =>
    {
        foreach (ref float sample in block)
        {
            sample *= factor;
        }
    });

    /// <summary>Adds a value to every sample.</summary>
    public static TestEffect Add(float value) => new(block =>
    {
        foreach (ref float sample in block)
        {
            sample += value;
        }
    });

    /// <summary>Plays the block before instead of each block, and silence instead of the first.</summary>
    public static TestEffect Late()
    {
        float[] before = new float[Mixer.BlockSamples];
        return new(block =>
        {
            for (int i = 0; i < block.Length; i++)
            {
                (before[i], block[i]) = (block[i], before[i]);
            }
        });
    }

    public override void Dispose()
    {
        Disposals++;
        Inner?.Dispose();
        if (_memory is not null)
        {
            allocator!.Free(_memory);
            _memory = null;
        }
    }

    internal override void Configure(in AudioEffectSettings settings)
    {
        Settings = settings;
        _ = ReadsAFilter ? settings.Filter : default;
        Inner?.Configure(in settings);
    }

    internal override void Process(Span<float> block)
    {
        Blocks++;
        if (Disposals > 0)
        {
            block.Fill(float.NaN);
            return;
        }

        process?.Invoke(block);
        Inner?.Process(block);
    }

    internal override void Reset() => Inner?.Reset();
}
