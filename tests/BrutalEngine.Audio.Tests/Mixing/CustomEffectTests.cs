using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;
using static BrutalEngine.Audio.Tests.Mixing.SetBusEffectTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Effects that a mixer setup names and a game writes.</summary>
public sealed class CustomEffectTests
{
    private static readonly AudioEffectSettings _echo = AudioEffectSettings.Custom("echo");

    [Fact]
    public void Lifecycle_ThreadsAndOrder()
    {
        // The effect is in slot 1, behind an empty one. The second setup has the same name, and gets a new effect for it.
        List<(string Call, int Thread)> calls = [];
        int made = 0;
        Dictionary<string, Func<IAudioEffect>> factories = new() { ["echo"] = () => new GameEffect($"{++made}", calls) };
        using (EngineRig rig = new(sampleRate: 44_100))
        {
            _ = rig.Engine.Play(Ramp(rig, 2_000), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
            Assert.True(rig.Apply(Music(default, _echo), factories).IsSuccess);
            rig.Engine.Update();
            AssertFrames(512, t => RampFrame(t, 2f), RenderElsewhere(rig, 512));

            Assert.True(rig.Apply(Music(default, _echo), factories).IsSuccess);
            rig.Engine.Update();
            AssertFrames(256, t => RampFrame(512 + t, 2f), RenderElsewhere(rig, 256));
            rig.Engine.Update();
        }

        Assert.Equal(
            [
                "1 Prepare 44100 2 256", "1 Reset", "1 Process 512", "1 Process 512",
                "2 Prepare 44100 2 256", "2 Reset", "2 Process 512", "1 Dispose", "2 Dispose",
            ],
            calls.Select(call => call.Call));
        Assert.All(calls, call => Assert.Equal(
            call.Call.Contains("Prepare", StringComparison.Ordinal) || call.Call.Contains("Dispose", StringComparison.Ordinal),
            call.Thread == Environment.CurrentManagedThreadId));
    }

    [Theory]
    [InlineData("Create")]
    [InlineData("null")]
    [InlineData("other names")]
    public void UnknownName_WarnsAndPassesThrough(string way)
    {
        AudioMixerSetup setup = new()
        {
            Buses =
            [
                new() { Name = "music", Effects = [_echo, default, AudioEffectSettings.Custom("crush")] },
                new() { Name = "ui", Effects = [_echo] },
            ],
        };
        Dictionary<string, Func<IAudioEffect>> factories = new() { ["Echo"] = () => throw new InvalidOperationException("The factory was called.") };
        using EngineRig rig = new(setup: way == "Create" ? setup : null);
        if (way != "Create")
        {
            Assert.Empty(rig.Log);
            Assert.True(rig.Apply(setup, way == "null" ? null : factories).IsSuccess);
        }

        _ = rig.Engine.Play(Ramp(rig, 400), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        rig.Engine.Update();

        AssertFrames(512, t => t < 400 ? RampFrame(t) : default, rig.Render(512));
        Assert.Equal(
            [
                "Warning Audio: Bus 'music' has the custom effect 'echo' in slot 0, but there is no factory for it, so the slot passes sound through.",
                "Warning Audio: Bus 'music' has the custom effect 'crush' in slot 2, but there is no factory for it, so the slot passes sound through.",
                "Warning Audio: Bus 'ui' has the custom effect 'echo' in slot 0, but there is no factory for it, so the slot passes sound through.",
            ],
            rig.Log);
    }

    [Fact]
    public void Bitcrush_RunsInItsSlot()
    {
        // It gets what the filter before it makes of the noise.
        float[] noise = ResamplerTests.Noise(4 * Mixer.BlockSamples);
        AudioEffectSettings low = At(AudioEffectKind.LowPass, 1);
        using BusEffect filter = Make(low);
        using EngineRig rig = new();
        Assert.True(rig.Apply(Music(low, AudioEffectSettings.Custom("game.bitcrush")), Factory("game.bitcrush", () => new Bitcrush())).IsSuccess);
        _ = PlayOnMusic(rig, noise);
        rig.Engine.Update();

        Assert.Equal(BiquadEffectTests.Play(filter, noise).Select(sample => MathF.Round(sample * 16f) / 16f), rig.Render(4 * Mixer.BlockFrames));
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void SwapsBeforeARender_DisposeEachOnce()
    {
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => Keep(made, new GameEffect("echo", [])));
        using EngineRig rig = new();
        for (int block = 0; block < 2; block++)
        {
            for (int swap = 0; swap < (block == 0 ? 1 : 3); swap++)
            {
                Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
            }

            rig.Engine.Update();
            Assert.All(made, effect => Assert.Equal(0, effect.Disposals));
            _ = rig.Render(256);
        }

        rig.Engine.Update();

        Assert.Equal([1, 1, 1, 0], made.Select(effect => effect.Disposals));
        Assert.Equal([1, 0, 0, 1], made.Select(effect => effect.Blocks));
    }

    [Fact]
    public void SetBusEffect_ReplacesIt()
    {
        List<GameEffect> made = [];
        using EngineRig rig = new();
        Assert.True(rig.Apply(Music(_echo), Factory("echo", () => Keep(made, new GameEffect("echo", [])))).IsSuccess);
        AudioBus music = PlayOnMusic(rig, Ones(4_000));
        rig.Engine.Update();
        AssertFrames(256, _ => (2f, 2f), rig.Render(256));

        Assert.True(rig.Engine.SetBusEffect(music, 0, default).IsSuccess);
        rig.Engine.Update();
        AssertFrames(256, _ => (1f, 1f), rig.Render(256));
        rig.Engine.Update();

        Assert.Equal(1, Assert.Single(made).Disposals);
    }

    [Fact]
    public void Factories_AreNotKept()
    {
        // The effect stays for as long as it is in the setup, and nothing of the game's code after that.
        using EngineRig rig = new();
        (WeakReference factories, WeakReference factory, WeakReference effect) = Apply(rig);
        Swap(rig);
        AssertCollected(factories);
        AssertCollected(factory);
        Assert.True(effect.IsAlive);

        Assert.True(rig.Apply(Music()).IsSuccess);
        Swap(rig);
        AssertCollected(effect);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Factories, WeakReference Factory, WeakReference Effect) Apply(EngineRig rig)
        {
            Bitcrush effect = new();
            Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => effect);
            Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
            return (new(factories), new(factories["echo"]), new(effect));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Swap(EngineRig rig)
        {
            rig.Engine.Update();
            _ = rig.Render(256);
            rig.Engine.Update();
        }

        static void AssertCollected(WeakReference reference)
        {
            for (int i = 0; i < 10 && reference.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.False(reference.IsAlive);
        }
    }

    private static Dictionary<string, Func<IAudioEffect>> Factory(string name, Func<IAudioEffect> make) => new() { [name] = make };

    private static GameEffect Keep(List<GameEffect> made, GameEffect effect)
    {
        made.Add(effect);
        return effect;
    }

    private static float[] RenderElsewhere(EngineRig rig, int frames)
    {
        float[] samples = [];
        Thread audio = new(() => samples = rig.Render(frames));
        audio.Start();
        Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return samples;
    }
}
