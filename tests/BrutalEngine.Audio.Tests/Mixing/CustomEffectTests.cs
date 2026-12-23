using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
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
    public void WarningThatIsNotWritten_LeaksNothing()
    {
        // The logger lets a sink's OutOfMemoryException through, so Create throws it. The limiter holds native memory as well.
        using Logger logger = new(new LoggerOptions { Sinks = [new FullSink()] });
        TrackingAllocator memory = new(new HeapAllocator(), "engine");
        AudioEngineOptions options = new() { Logger = logger, Allocator = memory, Setup = Music(At(AudioEffectKind.Limiter, 1), _echo) };

        _ = Assert.Throws<InsufficientMemoryException>(() => AudioEngine.Create(null, options));

        memory.ThrowIfLeaks();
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

    [Theory]
    [InlineData("Process", 3f, 1f, 2f, 2)]
    [InlineData("Reset", 1f, 2f, 2f, 0)]
    public void Throwing_IsBypassed(string method, float first, float second, float third, int blocks)
    {
        // The effect doubles music, and ui sounds beside it. When it throws, ui alone is heard for a block, then music as it is.
        List<GameEffect> made = [];
        string? throwsIn = method;
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => Keep(made, new GameEffect("echo", [], throwsIn)));
        using EngineRig rig = new();
        _ = PlayOnMusic(rig, Ones(4_000));
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(4_000))), new AudioPlayOptions { Bus = rig.Engine.GetBus("ui") });
        Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
        rig.Engine.Update();
        foreach (float expected in (float[])[first, second, third])
        {
            AssertFrames(256, _ => (expected, expected), rig.Render(256));
        }

        Assert.Empty(rig.Log);
        rig.Engine.Update();
        rig.Engine.Update();
        Assert.StartsWith(
            $"Error Audio: The custom effect 'echo' in slot 0 of bus 'music' threw, so the slot passes sound through until the next ApplySetup: System.NotSupportedException: echo can't {method}",
            Assert.Single(rig.Log),
            StringComparison.Ordinal);
        Assert.Equal(blocks, Assert.Single(made).Blocks);

        throwsIn = null;
        Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
        rig.Engine.Update();
        AssertFrames(256, _ => (3f, 3f), rig.Render(256));
        rig.Engine.Update();
        Assert.Equal([1, 0], made.Select(effect => effect.Disposals));
        _ = Assert.Single(rig.Log);
    }

    [Theory]
    [InlineData("factory")]
    [InlineData("Prepare")]
    public void CallsThatAreCaught_ChangeNothing(string from)
    {
        // The setup that is being made has decided that "a" goes on with its filter, and where. The calls would take both away.
        Assert.Equal(Play(calls: false), Play(calls: true));

        float[] Play(bool calls)
        {
            string[] names = ["a", "b", "c", "music", "master"];
            using EngineRig rig = new(setup: Buses("a", "b", "c"));
            AudioBus[] handles = [.. names.Select(rig.Engine.GetBus)];
            AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, ResamplerTests.Noise(3_000)));
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = handles[0] });
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = handles[2], Volume = 0.5f });
            rig.Engine.Update();
            _ = rig.Render(256);
            int caught = 0;
            Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () =>
            {
                if (calls && from == "factory")
                {
                    Call();
                }

                return new GameEffect("echo", []) { InPrepare = calls && from == "Prepare" ? Call : null };
            });

            Assert.True(rig.Apply(Buses("echo", "c", "b", "a"), factories).IsSuccess);

            Assert.Equal(calls ? 4 : 0, caught);
            Assert.Equal(handles, names.Select(rig.Engine.GetBus));
            rig.Engine.Update();
            float[] samples = rig.Render(1_024);
            Assert.True(rig.Apply(Buses("c", "a")).IsSuccess);
            rig.Engine.Update();
            samples = [.. samples, .. rig.Render(512)];
            Assert.Empty(rig.Log);
            return samples;

            void Call()
            {
                foreach (Action call in (Action[])[() => rig.Apply(Buses("c")), () => rig.Engine.SetBusEffect(handles[0], 0, default), rig.Engine.Update, rig.Engine.Dispose])
                {
                    _ = Assert.Throws<InvalidOperationException>(call);
                    caught++;
                }
            }
        }

        static AudioMixerSetup Buses(params string[] names) => new()
        {
            Buses = [.. names.Select(name => new AudioBusSetup { Name = name, Effects = name == "a" ? [At(AudioEffectKind.LowPass, 1)] : name == "echo" ? [_echo] : [] })],
        };
    }

    [Theory]
    [InlineData("factory")]
    [InlineData("Prepare")]
    [InlineData("Update")]
    public void Dispose_CanCallTheEngine(string when)
    {
        // The effect is disposed because the factory behind it throws, because its own Prepare does, or because it is replaced.
        int called = 0;
        using EngineRig rig = new();
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => new GameEffect("echo", [], when) { InDispose = Call });
        factories.Add("bad", () => throw new NotSupportedException("The factory can't."));
        if (when == "Update")
        {
            Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
            Assert.True(rig.Apply(Music()).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(256);
            rig.Engine.Update();
        }
        else
        {
            _ = Assert.Throws<NotSupportedException>(() => rig.Apply(Music(_echo, AudioEffectSettings.Custom("bad")), factories));
        }

        Assert.Equal(1, called);
        Assert.Empty(rig.Log);

        void Call()
        {
            rig.Engine.Update();
            Assert.True(rig.Engine.SetBusEffect(rig.Engine.GetBus("ui"), 0, At(AudioEffectKind.Limiter, 1)).IsSuccess);
            called++;
        }
    }

    [Fact]
    public void NoRoomToNoteAnEffect_NoneIsMade()
    {
        // Nothing can take the memory away at the right moment, so the row takes the list away in which the engine notes the
        // object around an effect. An effect that was made before that would never be disposed.
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => Keep(made, new GameEffect("echo", [])));
        using EngineRig rig = new();
        List<CustomBusEffect> noted = Noted(rig.Engine);
        Noted(rig.Engine) = null!;
        _ = Assert.Throws<NullReferenceException>(() => rig.Apply(Music(_echo), factories));
        Noted(rig.Engine) = noted;

        Assert.Empty(made);
        Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
        _ = Assert.Single(made);
    }

    [Fact]
    public void FailureBeforeDispose_IsLogged()
    {
        // No update comes between the exception and the end of the engine.
        EngineRig rig = new();
        using (rig)
        {
            Assert.True(rig.Apply(Music(_echo), Factory("echo", () => new GameEffect("echo", [], "Reset"))).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(256);
            Assert.Empty(rig.Log);
        }

        Assert.Contains("echo can't Reset", Assert.Single(rig.Log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Update")]
    [InlineData("Dispose")]
    [InlineData("Dispose with a waiting swap")]
    public void DisposeThrows_OthersAreDisposed(string when)
    {
        // The effects in slots 0 and 3 throw. The rig checks that the limiter between them and the buses are freed.
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => Keep(made, new GameEffect("echo", [], "Dispose")));
        factories.Add("crush", () => Keep(made, new GameEffect("crush", [])));
        EngineRig rig = new();
        using (rig)
        {
            Assert.True(rig.Apply(Music(_echo, At(AudioEffectKind.Limiter, 1), AudioEffectSettings.Custom("crush"), _echo), factories).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(256);
            Assert.True(when == "Dispose" || rig.Apply(Music()).IsSuccess);
            if (when == "Update")
            {
                rig.Engine.Update();
                _ = rig.Render(256);
                Assert.Equal([0, 0, 0], made.Select(effect => effect.Disposals));
                rig.Engine.Update();
                Assert.Equal([1, 1, 1], made.Select(effect => effect.Disposals));
            }
        }

        Assert.Equal([1, 1, 1], made.Select(effect => effect.Disposals));
        Assert.Equal(
            [
                "Error Audio: The custom effect 'echo' in slot 0 of bus 'music' threw when it was disposed: System.NotSupportedException: echo can't Dispose.",
                "Error Audio: The custom effect 'echo' in slot 3 of bus 'music' threw when it was disposed: System.NotSupportedException: echo can't Dispose.",
            ],
            rig.Log.Select(FirstLine));
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("null")]
    [InlineData("empty")]
    public void UnreadableException_IsLoggedByItsType(string text)
    {
        // The second effect throws in its second block. The update that logs it is also the one that disposes the first effect,
        // which the engine must let go of all the same.
        using EngineRig rig = new();
        WeakReference first = Apply(rig);
        rig.Engine.Update();
        _ = rig.Render(256);
        GameEffect second = new("echo", [], "Process") { Failure = new UnreadableException(text) };
        Assert.True(rig.Apply(Music(default, _echo), Factory("echo", () => second)).IsSuccess);
        rig.Engine.Update();
        _ = rig.Render(512);

        rig.Engine.Update();

        Assert.Equal([$"{Threw(1)}, so the slot passes sound through until the next ApplySetup: {typeof(UnreadableException)}"], rig.Log);
        AssertCollected(first);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Apply(EngineRig rig)
        {
            Bitcrush effect = new();
            Assert.True(rig.Apply(Music(_echo), Factory("echo", () => effect)).IsSuccess);
            return new(effect);
        }
    }

    [Theory]
    [InlineData("Process", "Dispose")]
    [InlineData("Dispose", "Update")]
    [InlineData("Dispose", "Dispose")]
    public void UnreadableException_EverythingIsFreed(string method, string when)
    {
        // An effect of the game and a limiter come behind the one that throws. The rig checks that all native memory is freed.
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = Factory(
            "echo", () => Keep(made, new GameEffect("echo", [], method) { Failure = new UnreadableException("throws") }));
        factories.Add("crush", () => Keep(made, new GameEffect("crush", [])));
        EngineRig rig = new();
        using (rig)
        {
            _ = PlayOnMusic(rig, Ones(4_000));
            Assert.True(rig.Apply(Music(_echo, AudioEffectSettings.Custom("crush"), At(AudioEffectKind.Limiter, 1)), factories).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(512);
            if (when == "Update")
            {
                Assert.True(rig.Apply(Music()).IsSuccess);
                rig.Engine.Update();
                _ = rig.Render(256);
                rig.Engine.Update();
                Assert.Equal([1, 1], made.Select(effect => effect.Disposals));
            }
        }

        Assert.Equal([1, 1], made.Select(effect => effect.Disposals));
        string what = method == "Process" ? ", so the slot passes sound through until the next ApplySetup" : " when it was disposed";
        Assert.Equal([$"{Threw(0)}{what}: {typeof(UnreadableException)}"], rig.Log);
    }

    [Theory]
    [InlineData("Update")]
    [InlineData("ApplySetup")]
    [InlineData("Dispose")]
    public void DisposeAndLogThrow_OthersAreDisposed(string when)
    {
        // The effects in slots 0 and 3 throw when they are disposed, and the log has no room for it. The limiter between them has
        // native memory, and so have the buses.
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = Factory("echo", () => Keep(made, new GameEffect("echo", [], "Dispose")));
        factories.Add("crush", () => Keep(made, new GameEffect("crush", [])));
        factories.Add("bad", () => throw new NotSupportedException("The factory can't."));
        AudioMixerSetup setup = Music(_echo, At(AudioEffectKind.Limiter, 1), AudioEffectSettings.Custom("crush"), _echo);
        using EngineRig rig = new();
        int blocks = rig.EngineMemory.LiveAllocationCount;
        if (when == "ApplySetup")
        {
            rig.LogIsFull = true;
            _ = Assert.Throws<NotSupportedException>(
                () => rig.Apply(new() { Buses = [.. setup.Buses, new() { Name = "ui", Effects = [AudioEffectSettings.Custom("bad")] }] }, factories));
        }
        else
        {
            Assert.True(rig.Apply(setup, factories).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(256);
            if (when == "Update")
            {
                Assert.True(rig.Apply(Music()).IsSuccess);
                rig.Engine.Update();
                _ = rig.Render(256);
            }

            rig.LogIsFull = true;
            _ = Assert.Throws<InsufficientMemoryException>(when == "Update" ? rig.Engine.Update : rig.Engine.Dispose);
        }

        Assert.Equal([1, 1, 1], made.Select(effect => effect.Disposals));
        Assert.Equal(when == "Dispose" ? 0 : blocks, rig.EngineMemory.LiveAllocationCount);
        if (when != "Dispose")
        {
            // All but the lines is done, and the next update with room for them writes them, once.
            Assert.Equal(new AudioTime(when == "Update" ? 512 : 0), rig.Engine.Time);
            rig.LogIsFull = false;
            rig.Engine.Update();
            rig.Engine.Update();
            Assert.Equal(
                [
                    $"{Threw(0)} when it was disposed: System.NotSupportedException: echo can't Dispose.",
                    $"{Threw(3)} when it was disposed: System.NotSupportedException: echo can't Dispose.",
                ],
                rig.Log.Select(FirstLine));
        }
    }

    [Fact]
    public void ThrowsInABlockAndInDispose_LogsBoth()
    {
        // The log has no room when the update first reports the block.
        EngineRig rig = new();
        using (rig)
        {
            Dictionary<string, Func<IAudioEffect>> factories = Factory(
                "echo", () => new GameEffect("echo", [], "Process") { InDispose = () => throw new NotSupportedException("echo can't Dispose.") });
            Assert.True(rig.Apply(Music(_echo), factories).IsSuccess);
            rig.Engine.Update();
            _ = rig.Render(512);
            rig.LogIsFull = true;
            _ = Assert.Throws<InsufficientMemoryException>(rig.Engine.Update);
            rig.LogIsFull = false;
        }

        Assert.Equal(
            [
                $"{Threw(0)}, so the slot passes sound through until the next ApplySetup: System.NotSupportedException: echo can't Process 512.",
                $"{Threw(0)} when it was disposed: System.NotSupportedException: echo can't Dispose.",
            ],
            rig.Log.Select(FirstLine));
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
    }

    [Fact]
    public void Running_DoesNotAllocate()
    {
        using EngineRig rig = new();
        Assert.True(rig.Apply(Music(_echo, _echo), Factory("echo", () => new Bitcrush())).IsSuccess);
        _ = PlayOnMusic(rig, ResamplerTests.Noise(1_000), loops: -1);
        float[] block = new float[Mixer.BlockSamples];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        Run(20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, block.Max());

        void Run(int blocks)
        {
            for (int i = 0; i < blocks; i++)
            {
                rig.Engine.Update();
                rig.RenderInto(block);
            }
        }
    }

    private static Dictionary<string, Func<IAudioEffect>> Factory(string name, Func<IAudioEffect> make) => new() { [name] = make };

    private static string Threw(int slot) => $"Error Audio: The custom effect 'echo' in slot {slot} of bus 'music' threw";

    // No call of the engine shows it: this binds to its private field by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_customEffects")]
    private static extern ref List<CustomBusEffect> Noted(AudioEngine engine);

    private static string FirstLine(string entry) => entry.Split('\n')[0].TrimEnd('\r');

    private static GameEffect Keep(List<GameEffect> made, GameEffect effect)
    {
        made.Add(effect);
        return effect;
    }

    private static void AssertCollected(WeakReference reference)
    {
        for (int i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
    }

    private static float[] RenderElsewhere(EngineRig rig, int frames)
    {
        float[] samples = [];
        Thread audio = new(() => samples = rig.Render(frames));
        audio.Start();
        Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The other thread didn't finish.");
        return samples;
    }

    private sealed class FullSink : ILogSink
    {
        public void Write(scoped in LogEntry entry) => throw new InsufficientMemoryException("The sink has no room left.");

        public void Flush()
        {
        }
    }
}
