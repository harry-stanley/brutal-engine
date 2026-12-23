using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core.Memory;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Effects that are set, changed and cleared on a bus while the engine runs, and what becomes of the replaced ones.</summary>
public sealed class SetBusEffectTests
{
    [Fact]
    public void Change_AppliesAtTheNextBlock()
    {
        // The effect comes while a part of a block is still to be played, which stays as it was mixed.
        var twice = TestEffect.Times(2f);
        using EngineRig rig = new(effects: settings => settings.Kind == AudioEffectKind.LowPass ? twice : null);
        AudioBus music = rig.Engine.GetBus("music");
        _ = rig.Engine.Play(Ramp(rig, 2_000), new AudioPlayOptions { Bus = music });
        rig.Engine.Update();
        AssertFrames(100, t => RampFrame(t), rig.Render(100));

        Assert.True(rig.Engine.SetBusEffect(music, 2, At(AudioEffectKind.LowPass, 1)).IsSuccess);

        AssertFrames(256, t => RampFrame(100 + t), rig.Render(256));
        rig.Engine.Update();
        AssertFrames(512, t => RampFrame(356 + t, t < 156 ? 1f : 2f), rig.Render(512));
        Assert.Equal(At(AudioEffectKind.LowPass, 1), twice.Settings);
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    public void SameKind_KeepsState(AudioEffectKind kind)
    {
        // Every setting changes before every block. The setup made the effect, in the second slot of the bus.
        float[] noise = ResamplerTests.Noise(16 * Mixer.BlockSamples);
        using BusEffect alone = Make(At(kind, 0));
        using EngineRig rig = new(setup: Music(default, At(kind, 0)));
        AudioBus music = PlayOnMusic(rig, noise);
        for (int block = 0; block < 16; block++)
        {
            Assert.True(rig.Engine.SetBusEffect(music, 1, At(kind, block)).IsSuccess);
            rig.Engine.Update();
            alone.Configure(At(kind, block));

            Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, block, 1)), rig.Render(Mixer.BlockFrames));
        }
    }

    [Fact]
    public void OtherKind_StartsFresh()
    {
        // A low-pass filter gives way to a high-pass one, comes back, and is cleared. The filter behind it goes on through all.
        float[] noise = ResamplerTests.Noise(16 * Mixer.BlockSamples);
        AudioEffectSettings low = At(AudioEffectKind.LowPass, 1);
        AudioEffectSettings second = At(AudioEffectKind.LowPass, 9);
        using BusEffect kept = Make(second);
        using EngineRig rig = new(setup: Music(low, second));
        AudioBus music = PlayOnMusic(rig, noise);
        AudioEffectSettings[] phases = [low, At(AudioEffectKind.HighPass, 1), low, default];
        for (int phase = 0; phase < phases.Length; phase++)
        {
            Assert.True(phase == 0 || rig.Engine.SetBusEffect(music, 0, phases[phase]).IsSuccess);
            rig.Engine.Update();
            float[] expected = BlocksOf(noise, 4 * phase, 4);
            if (phases[phase].Kind != AudioEffectKind.None)
            {
                using BusEffect fresh = Make(phases[phase]);
                expected = BiquadEffectTests.Play(fresh, expected);
            }

            Assert.Equal(BiquadEffectTests.Play(kept, expected), rig.Render(4 * Mixer.BlockFrames));
        }
    }

    [Fact]
    public void DefaultLimiter_IsInSlot0OfMaster()
    {
        // The limiter delays by 48 frames, and nothing does once it is cleared.
        using EngineRig rig = new(setup: AudioMixerSetup.Default);
        float[] quiet = [.. ResamplerTests.Noise(8 * Mixer.BlockSamples).Select(sample => sample / 2f)];
        AudioBus music = PlayOnMusic(rig, quiet);
        Assert.NotEqual(music, rig.Engine.Master);
        rig.Engine.Update();
        Assert.Equal([.. new float[96], .. quiet[..416]], rig.Render(Mixer.BlockFrames));

        Assert.True(rig.Engine.SetBusEffect(rig.Engine.Master, 0, default).IsSuccess);

        rig.Engine.Update();
        Assert.Equal(BlocksOf(quiet, 1, 1), rig.Render(Mixer.BlockFrames));
    }

    [Fact]
    public void Replaced_IsDisposedOnTheOwner()
    {
        // Only an update after the block that took the change disposes the effect, on this thread; a play that finds every
        // voice in use collects the voices, but no effect.
        List<TestEffect> made = [];
        using KeepingAllocator memory = new(reuse: false);
        using (EngineRig rig = new(maxVoices: 1, setup: Music(At(AudioEffectKind.LowPass, 1)), effects: Maker(made, memory)))
        {
            AudioBus music = PlayOnMusic(rig, Ones(4_000));
            Assert.True(rig.Engine.SetBusEffect(music, 0, At(AudioEffectKind.HighPass, 1)).IsSuccess);
            rig.Engine.Update();
            Assert.Equal([0, 0], made.Select(effect => effect.Disposals));

            Thread audio = new(() => rig.Engine.Mixer.Render(new float[Mixer.BlockSamples]));
            audio.Start();
            Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
            _ = PlayOnMusic(rig, Ones(4_000));
            Assert.Equal([0, 0], made.Select(effect => effect.Disposals));
            Assert.Equal(2, memory.Live);

            rig.Engine.Update();
            Assert.Equal([1, 0], made.Select(effect => effect.Disposals));
            _ = rig.Render(Mixer.BlockFrames);
            rig.Engine.Update();
            Assert.Equal([1, 0], made.Select(effect => effect.Disposals));
            Assert.Equal([0, 2], made.Select(effect => effect.Blocks));
        }

        Assert.Equal([1, 1], made.Select(effect => effect.Disposals));
        Assert.Equal(0, memory.Live);
        Assert.Equal([Environment.CurrentManagedThreadId], memory.FreeingThreads);
    }

    [Fact]
    public void SeveralChanges_LastWins()
    {
        // The last call gives the effect the one before asked for other settings, though the mixer has seen neither.
        List<TestEffect> made = [];
        using EngineRig rig = new(setup: Music(At(AudioEffectKind.LowPass, 1)), effects: Maker(made));
        AudioBus music = rig.Engine.GetBus("music");
        AudioEffectSettings last = At(AudioEffectKind.Compressor, 7);
        foreach (AudioEffectSettings settings in (AudioEffectSettings[])[
            At(AudioEffectKind.HighPass, 1), At(AudioEffectKind.LowPass, 2), At(AudioEffectKind.Compressor, 3), last])
        {
            Assert.True(rig.Engine.SetBusEffect(music, 0, settings).IsSuccess);
        }

        rig.Engine.Update();
        _ = rig.Render(Mixer.BlockFrames);
        rig.Engine.Update();

        Assert.Equal([0, 0, 0, 1], made.Select(effect => effect.Blocks));
        Assert.Equal([1, 1, 1, 0], made.Select(effect => effect.Disposals));
        Assert.Equal(last, made[3].Settings);
    }

    [Fact]
    public void FirstAndLastEffect_StartAndEndTheBus()
    {
        // The sound of the bus is over. Each effect adds 1 to the silence, so the output tells how many run.
        List<TestEffect> made = [];
        using EngineRig rig = new(effects: Maker(made, add: 1f));
        AudioBus music = PlayOnMusic(rig, Ones(300));
        rig.Engine.Update();
        _ = rig.Render(2 * Mixer.BlockFrames);
        Assert.False(rig.BusOf(music).HasEffects);

        AssertRunning(3, At(AudioEffectKind.LowPass, 1), 1);
        AssertRunning(1, At(AudioEffectKind.HighPass, 1), 2);
        AssertRunning(3, default, 1);
        AssertRunning(1, default, 0);
        Assert.Equal([8, 8], made.Select(effect => effect.Blocks));

        void AssertRunning(int slot, AudioEffectSettings settings, int running)
        {
            Assert.True(rig.Engine.SetBusEffect(music, slot, settings).IsSuccess);
            rig.Engine.Update();
            Assert.All(rig.Render(4 * Mixer.BlockFrames), sample => Assert.Equal(running, sample));
            Assert.Equal(running > 0, rig.BusOf(music).HasEffects);
        }
    }

    /// <summary>Sixteen different settings of each kind, no setting the same in two of them.</summary>
    private static AudioEffectSettings At(AudioEffectKind kind, int step) => kind switch
    {
        AudioEffectKind.LowPass => AudioEffectSettings.LowPass(new(300f + (400f * step), 0.5f + (0.1f * step))),
        AudioEffectKind.HighPass => AudioEffectSettings.HighPass(new(100f + (50f * step), 2f - (0.1f * step))),
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(new(-40f + step, 2f + step, 1f + step, 20f + (10f * step), step)),
        _ => AudioEffectSettings.Limiter(new(-12f + (0.5f * step), 20f + (10f * step))),
    };

    private static AudioMixerSetup Music(params AudioEffectSettings[] slots) => new() { Buses = [new() { Name = "music", Effects = slots }] };

    private static BusEffect Make(AudioEffectSettings settings)
    {
        BusEffect effect = BusEffect.Create(settings, 48_000, new HeapAllocator())!;
        effect.Configure(settings);
        return effect;
    }

    /// <summary>Has the engine make effects that only count, or add a value too, and keeps them in a list.</summary>
    private static Func<AudioEffectSettings, BusEffect?> Maker(List<TestEffect> made, INativeAllocator? memory = null, float add = 0f) => settings =>
    {
        if (settings.Kind == AudioEffectKind.None)
        {
            return null;
        }

        made.Add(add == 0f ? new TestEffect(allocator: memory) : TestEffect.Add(add));
        return made[^1];
    };

    private static AudioBus PlayOnMusic(EngineRig rig, float[] samples, int loops = 0)
    {
        AudioBus music = rig.Engine.GetBus("music");
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, samples)), new AudioPlayOptions { Bus = music, Loops = loops });
        return music;
    }

    private static float[] BlocksOf(float[] samples, int first, int count) =>
        samples[(first * Mixer.BlockSamples)..((first + count) * Mixer.BlockSamples)];
}
