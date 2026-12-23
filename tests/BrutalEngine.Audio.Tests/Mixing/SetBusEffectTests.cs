using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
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

    [Theory]
    [InlineData("custom", "Unsupported: SetBusEffect can't make a Custom effect")]
    [InlineData("reverb", "Unsupported: SetBusEffect can't make a Reverb effect")]
    [InlineData("no bus", "StaleHandleException")]
    [InlineData("stale bus", "StaleHandleException")]
    [InlineData("slot -1", "ArgumentOutOfRangeException: slot ('-1')")]
    [InlineData("slot 4", "ArgumentOutOfRangeException: slot ('4')")]
    [InlineData("bad low-pass", "ArgumentOutOfRangeException: The LowPass effect's CutoffHz isn't valid. (Parameter 'settings')")]
    [InlineData("bad high-pass", "ArgumentOutOfRangeException: The HighPass effect's Q isn't valid.")]
    [InlineData("bad compressor", "ArgumentOutOfRangeException: The Compressor effect's MakeupDb isn't valid.")]
    [InlineData("bad limiter", "ArgumentOutOfRangeException: The Limiter effect's CeilingDb isn't valid.")]
    [InlineData("bad reverb", "ArgumentOutOfRangeException: The Reverb effect's Damping isn't valid.")]
    [InlineData("bad custom", "ArgumentOutOfRangeException: The Custom effect's CustomName isn't valid.")]
    [InlineData("no bus, slot 4", "StaleHandleException")]
    [InlineData("slot 4, bad limiter", "ArgumentOutOfRangeException: slot ('4')")]
    public void Refused_ChangesNothing(string call, string refusal)
    {
        float[] noise = ResamplerTests.Noise(8 * Mixer.BlockSamples);
        using BusEffect alone = Make(At(AudioEffectKind.LowPass, 1));
        using EngineRig rig = new(setup: Music(At(AudioEffectKind.LowPass, 1)));
        AudioMixerSetup given = rig.Engine.Setup;
        AudioBus music = PlayOnMusic(rig, noise);
        rig.Engine.Update();
        Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, 0, 2)), rig.Render(2 * Mixer.BlockFrames));
        AudioBus bus = call.StartsWith("no bus", StringComparison.Ordinal) ? default
            : call == "stale bus" ? new AudioBus(new Handle(music.Value.Index, music.Value.Generation + 1)) : music;
        int slot = call.Contains("slot 4", StringComparison.Ordinal) ? 4 : call == "slot -1" ? -1 : 0;
        AudioEffectSettings settings = call.Split(", ")[^1] switch
        {
            "custom" => AudioEffectSettings.Custom("echo"),
            "reverb" => AudioEffectSettings.Reverb(new(0.5f, 0.5f, 0.33f, 0.5f, 1f)),
            "bad low-pass" => AudioEffectSettings.LowPass(new(float.NaN, 1f)),
            "bad high-pass" => AudioEffectSettings.HighPass(new(900f, 0f)),
            "bad compressor" => AudioEffectSettings.Compressor(new(-18f, 4f, 10f, 100f, 25f)),
            "bad limiter" => AudioEffectSettings.Limiter(new(1f, 100f)),
            "bad reverb" => AudioEffectSettings.Reverb(new(0.5f, 2f, 0.33f, 0.5f, 1f)),
            "bad custom" => AudioEffectSettings.Custom("Echo"),
            _ => At(AudioEffectKind.HighPass, 1),
        };

        Result result = default;
        Exception? thrown = Record.Exception(() => result = rig.Engine.SetBusEffect(bus, slot, settings));

        Assert.StartsWith(refusal, thrown is null ? $"{result.Error.Kind}: {result.Error.Message}" : $"{thrown.GetType().Name}: {thrown.Message}", StringComparison.Ordinal);
        Assert.Equal(0, rig.Engine.StagedCommands);
        Assert.Same(given, rig.Engine.Setup);
        AssertOldEffectGoesOn(rig, alone, noise);
    }

    [Theory]
    [InlineData(0, 0, AudioEffectKind.Limiter)]
    [InlineData(256, 0, AudioEffectKind.Limiter)]
    [InlineData(256, 1, AudioEffectKind.Limiter)]
    [InlineData(256, 0, AudioEffectKind.LowPass)]
    public void OutOfMemory_KeepsTheOldEffect(int queued, int failAfter, AudioEffectKind kind)
    {
        // With 256 calls the queue is full, so the next one has to make room before it makes an effect.
        float[] noise = ResamplerTests.Noise(8 * Mixer.BlockSamples);
        AudioEffectSettings held = At(AudioEffectKind.LowPass, 1);
        using BusEffect alone = Make(held);
        using EngineRig rig = new(setup: Music(held));
        AudioBus music = PlayOnMusic(rig, noise);
        rig.Engine.Update();
        Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, 0, 2)), rig.Render(2 * Mixer.BlockFrames));
        for (int i = 0; i < queued; i++)
        {
            Assert.True(rig.Engine.SetBusEffect(music, 0, held).IsSuccess);
        }

        AudioMixerSetup given = rig.Engine.Setup;
        int blocks = rig.EngineMemory.LiveAllocationCount;
        rig.Allocator.FailAfter = failAfter;
        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Engine.SetBusEffect(music, 0, At(kind, 5)));

        Assert.Equal(blocks, rig.EngineMemory.LiveAllocationCount);
        Assert.Equal(queued, rig.Engine.StagedCommands);
        Assert.Same(given, rig.Engine.Setup);
        AssertOldEffectGoesOn(rig, alone, noise);
    }

    [Fact]
    public void EffectCantBeConfigured_IsDisposed()
    {
        using KeepingAllocator memory = new(reuse: false);
        using EngineRig rig = new(effects: _ => new TestEffect(allocator: memory) { ReadsAFilter = true });

        _ = Assert.Throws<InvalidOperationException>(() => rig.Engine.SetBusEffect(rig.Engine.Master, 0, At(AudioEffectKind.Limiter, 1)));

        _ = Assert.Single(memory.FreeingThreads);
        Assert.Equal(0, memory.Live);
        Assert.Equal(0, rig.Engine.StagedCommands);
    }

    [Theory]
    [InlineData("", "given")]
    [InlineData("music 0 LowPass 1", "given")]
    [InlineData("cave 3 None 0", "given")]
    [InlineData("music 0 LowPass 2", "music[LowPass,HighPass] cave[] master[]")]
    [InlineData("music 3 Limiter 1", "music[LowPass,HighPass,None,Limiter] cave[] master[]")]
    [InlineData("music 0 None 0", "music[None,HighPass] cave[] master[]")]
    [InlineData("music 1 None 0", "music[LowPass] cave[] master[]")]
    [InlineData("music 0 None 0, music 1 None 0", "music[] cave[] master[]")]
    [InlineData("cave 1 Compressor 1", "music[LowPass,HighPass] cave[None,Compressor] master[]")]
    [InlineData("ui 0 LowPass 1", "music[LowPass,HighPass] cave[] master[] ui[LowPass]")]
    [InlineData("voice 0 LowPass 1, ui 1 Limiter 1", "music[LowPass,HighPass] cave[] master[] ui[None,Limiter] voice[LowPass]")]
    [InlineData("ui 0 LowPass 1, ui 0 None 0", "music[LowPass,HighPass] cave[] master[] ui[]")]
    public void Setup_ReflectsChanges(string changes, string expected)
    {
        // The rig lists master behind these two, so the setup leaves three built-in buses out. The last read doesn't depend on whether others came between the changes.
        AudioBusSetup[] buses =
        [
            new() { Name = "music", Volume = 0.5f, Effects = [At(AudioEffectKind.LowPass, 1), At(AudioEffectKind.HighPass, 1)] },
            new() { Name = "cave", Parent = "music", Pan = 0.25f },
        ];
        foreach (bool reads in (bool[])[false, true])
        {
            using EngineRig rig = new(setup: new() { Buses = buses }, headroom: 1f);
            AudioMixerSetup given = rig.Engine.Setup;
            Assert.Same(rig.Engine.Options.Setup, given);
            Dictionary<(string Bus, int Slot), AudioEffectSettings> last = [];
            foreach (string change in changes.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = change.Split(' ');
                int slot = int.Parse(parts[1], CultureInfo.InvariantCulture);
                AudioEffectKind kind = Enum.Parse<AudioEffectKind>(parts[2]);
                AudioEffectSettings settings = kind == AudioEffectKind.None ? default : At(kind, int.Parse(parts[3], CultureInfo.InvariantCulture));
                last[(parts[0], slot)] = settings;
                Assert.True(rig.Engine.SetBusEffect(rig.Engine.GetBus(parts[0]), slot, settings).IsSuccess);
                Assert.True(!reads || rig.Engine.Setup.Resolve().IsSuccess);
            }

            AudioMixerSetup setup = rig.Engine.Setup;
            long before = GC.GetAllocatedBytesForCurrentThread();
            AudioMixerSetup again = rig.Engine.Setup;
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Same(setup, again);
            Assert.Equal(expected == "given", ReferenceEquals(given, setup));
            if (expected == "given")
            {
                continue;
            }

            Assert.True(setup.Resolve().IsSuccess);
            Assert.Equal(expected, string.Join(' ', setup.Buses.Select(bus => $"{bus.Name}[{string.Join(',', bus.Effects.Select(effect => effect.Kind))}]")));
            Assert.All(last, change => Assert.Equal(change.Value, setup.Buses.Single(bus => bus.Name == change.Key.Bus).Effects.ElementAtOrDefault(change.Key.Slot)));

            // Nothing but the effects of a changed bus is new.
            for (int i = 0; i < given.Buses.Count; i++)
            {
                AudioBusSetup bus = setup.Buses[i];
                Assert.Equal(!last.Keys.Any(key => key.Bus == bus.Name), ReferenceEquals(given.Buses[i], bus));
                Assert.Equal(given.Buses[i], bus with { Effects = given.Buses[i].Effects });
            }

            // Neither the list of buses nor the effects of a changed one can be written.
            _ = Assert.Throws<NotSupportedException>(() => ((IList<AudioBusSetup>)setup.Buses)[0] = buses[1]);
            foreach (AudioBusSetup bus in setup.Buses.Where(bus => bus.Effects.Count > 0 && last.Keys.Any(key => key.Bus == bus.Name)))
            {
                _ = Assert.Throws<NotSupportedException>(() => ((IList<AudioEffectSettings>)bus.Effects)[0] = default);
            }
        }
    }

    [Theory]
    [InlineData("Create")]
    [InlineData("ApplySetup")]
    public void Setup_KeepsWhatTheEngineDoesNotRun(string given)
    {
        AudioEffectSettings[] effects = [AudioEffectSettings.Reverb(new(0.5f, 0.5f, 0.3f, 0.5f, 1f)), AudioEffectSettings.Custom("echo")];
        using EngineRig rig = new(setup: given == "Create" ? Music(effects) : null);
        Assert.True(given == "Create" || rig.Apply(Music(effects)).IsSuccess);

        Assert.True(rig.Engine.SetBusEffect(rig.Engine.GetBus("music"), 2, At(AudioEffectKind.LowPass, 1)).IsSuccess);

        Assert.Equal([.. effects, At(AudioEffectKind.LowPass, 1)], rig.Engine.Setup.Buses[0].Effects);
    }

    [Fact]
    public void Setup_64Buses_ChangesOnlyTheRightOnes()
    {
        // 59 buses and the five built-in ones. What the caller does to its list afterwards doesn't show once an effect changes.
        List<AudioBusSetup> buses = [.. Enumerable.Range(0, 59).Select(i => new AudioBusSetup { Name = $"b{i}" })];
        AudioBusSetup[] given = [.. buses];
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using var engine = AudioEngine.Create(null, new() { Logger = logger, Setup = new() { Buses = buses } });
        buses.Clear();
        foreach (string name in (string[])["b40", "voice"])
        {
            Assert.True(engine.SetBusEffect(engine.GetBus(name), 0, At(AudioEffectKind.LowPass, 1)).IsSuccess);
        }

        IReadOnlyList<AudioBusSetup> now = engine.Setup.Buses;

        Assert.Equal([40, 59], Enumerable.Range(0, now.Count).Where(i => i >= given.Length || !ReferenceEquals(given[i], now[i])));
        Assert.Equal(["b40", "voice"], now.Where(bus => bus.Effects.Count > 0).Select(bus => bus.Name));
    }

    [Fact]
    public void FailedChange_IsNotDone()
    {
        // The command names a slot that no bus has, so the exchange throws. The new effect is still in its place then, where an
        // update would dispose it if the change counted as done.
        List<TestEffect> made = [];
        using (EngineRig rig = new(effects: Maker(made)))
        {
            Assert.True(rig.Engine.SetBusEffect(rig.Engine.Master, 0, At(AudioEffectKind.LowPass, 1)).IsSuccess);
            rig.Engine.Update();
            AudioCommand command = Assert.Single(rig.TakeCommands());
            command.Parameters[AudioCommand.EffectSlotWord] = 4;
            rig.Queue(in command);
            rig.Engine.Update();

            _ = Assert.Throws<IndexOutOfRangeException>(() => rig.Render(Mixer.BlockFrames));

            rig.Engine.Update();
            Assert.Equal(0, Assert.Single(made).Disposals);
        }

        Assert.Equal(1, made[0].Disposals);
    }

    [Fact]
    public void FullTable_IsUnavailable()
    {
        // The mixer's queue takes 256 commands at once, so half of the changes stay with the engine for a second update.
        List<TestEffect> made = [];
        using EngineRig rig = new(commandCapacity: 256, effects: Maker(made));
        Change(512);
        AssertFull();

        // Settings of the kind that is held need no place, nor does clearing an empty slot. Neither an update nor a block alone
        // makes room.
        Assert.True(rig.Engine.SetBusEffect(rig.Engine.Master, 0, made[^1].Settings).IsSuccess);
        Assert.True(rig.Engine.SetBusEffect(rig.Engine.Master, 1, default).IsSuccess);
        rig.Engine.Update();
        AssertFull();
        _ = rig.Render(Mixer.BlockFrames);
        AssertFull();
        rig.Engine.Update();

        // The first change replaced nothing.
        Assert.Equal(255, made.Count(effect => effect.Disposals == 1));
        Change(256);
        AssertFull();
        for (int i = 0; i < 3; i++)
        {
            _ = rig.Render(Mixer.BlockFrames);
            rig.Engine.Update();
        }

        Assert.All(made[..^1], effect => Assert.Equal(1, effect.Disposals));
        Assert.Equal((0, 1), (made[^1].Disposals, made[^1].Blocks));

        void Change(int count)
        {
            for (int i = 0; i < count; i++)
            {
                Assert.True(rig.Engine.SetBusEffect(rig.Engine.Master, 0, Next()).IsSuccess);
            }
        }

        void AssertFull()
        {
            int before = made.Count;
            Result result = rig.Engine.SetBusEffect(rig.Engine.Master, 0, Next());
            Assert.Equal((ErrorKind.Unavailable, "512 effect changes are waiting for the mixer"), (result.Error.Kind, result.Error.Message));
            Assert.Equal(before, made.Count);
        }

        AudioEffectSettings Next() => At(made.Count % 2 == 0 ? AudioEffectKind.LowPass : AudioEffectKind.HighPass, 1);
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

    [Fact]
    public void Sweep_DoesNotAllocate()
    {
        // Every kind the engine runs is changed in every round, and an empty slot is cleared. This thread also renders, so it
        // counts what the mixer's side allocates too.
        const int Rounds = 1_000;
        AudioEffectKind[] kinds = [AudioEffectKind.LowPass, AudioEffectKind.HighPass, AudioEffectKind.Compressor, AudioEffectKind.Limiter];
        using EngineRig rig = new(setup: Music([.. kinds.Select(kind => At(kind, 0))]));
        AudioBus music = PlayOnMusic(rig, ResamplerTests.Noise(1_000), loops: -1);
        float[] block = new float[Mixer.BlockSamples];
        int blocks = rig.EngineMemory.LiveAllocationCount;

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int changed = Run(20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        changed += Run(Rounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(5 * (Rounds + 20), changed);
        Assert.Equal(blocks, rig.EngineMemory.TotalAllocationCount);
        Assert.NotEqual(0f, block.Max());

        int Run(int rounds)
        {
            int changed = 0;
            for (int round = 0; round < rounds; round++)
            {
                for (int slot = 0; slot < kinds.Length; slot++)
                {
                    changed += rig.Engine.SetBusEffect(music, slot, At(kinds[slot], round % 16)).IsSuccess ? 1 : 0;
                }

                changed += rig.Engine.SetBusEffect(rig.Engine.Master, 0, default).IsSuccess ? 1 : 0;
                rig.Engine.Update();
                rig.RenderInto(block);
            }

            return changed;
        }
    }

    [Fact]
    public void TwoThreads_DisposeEachOnce()
    {
        // The other thread renders and never waits, until this one has had 20,000 effects made, or 3 seconds have passed on a
        // busy machine. Only 512 changes can wait, so with 1,000 effects many were replaced while both threads ran. While all
        // places are taken, this thread looks for free ones again and again, and so comes in the middle of the mixer's changes.
        // An effect that runs after its disposal makes NaN, and so does a limiter whose memory is freed: the rig finds them in
        // the output.
        const int Enough = 20_000;
        const int Least = 1_000;
        List<TestEffect> made = [];
        using KeepingAllocator memory = new(reuse: false);
        using (EngineRig rig = new(effects: Real(made, memory)))
        {
            AudioBus[] buses = [PlayOnMusic(rig, ResamplerTests.Noise(1_000), loops: -1), rig.Engine.Master];
            Exception? failure = null;
            bool done = false;
            Thread audio = new(() =>
            {
                try
                {
                    float[] block = new float[Mixer.BlockSamples];
                    while (!Volatile.Read(ref done))
                    {
                        rig.RenderInto(block);
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            audio.Start();
            try
            {
                Random random = new(850);
                int refused = 0;
                var watch = Stopwatch.StartNew();
                while (made.Count < Enough && watch.Elapsed < TimeSpan.FromSeconds(3) && audio.IsAlive)
                {
                    int kind = random.Next(5);
                    AudioEffectSettings settings = kind == 0 ? default : At(Kinds[kind - 1], random.Next(16));
                    Result result = rig.Engine.SetBusEffect(buses[random.Next(2)], random.Next(4), settings);
                    if (result.TryGetError(out EngineError error))
                    {
                        Assert.Equal(ErrorKind.Unavailable, error.Kind);
                        refused++;
                        rig.Engine.Update();
                        if (refused % 64 == 0)
                        {
                            _ = Thread.Yield();
                        }
                    }
                    else if (random.Next(4) == 0)
                    {
                        rig.Engine.Update();
                    }
                }
            }
            finally
            {
                Volatile.Write(ref done, true);
                Assert.True(audio.Join(TimeSpan.FromSeconds(60)), "The other thread didn't finish.");
            }

            Assert.Null(failure);
            Assert.True(made.Count >= Least, $"Only {made.Count} effects were made.");
        }

        Assert.All(made, effect => Assert.Equal(1, effect.Disposals));
        Assert.Equal(0, memory.Live);
        Assert.Equal([Environment.CurrentManagedThreadId], memory.FreeingThreads);
    }

    /// <summary>Every kind the engine runs.</summary>
    internal static AudioEffectKind[] Kinds { get; } =
        [AudioEffectKind.LowPass, AudioEffectKind.HighPass, AudioEffectKind.Compressor, AudioEffectKind.Limiter];

    /// <summary>Sixteen different settings of each kind, no setting the same in two of them.</summary>
    internal static AudioEffectSettings At(AudioEffectKind kind, int step) => kind switch
    {
        AudioEffectKind.LowPass => AudioEffectSettings.LowPass(new(300f + (400f * step), 0.5f + (0.1f * step))),
        AudioEffectKind.HighPass => AudioEffectSettings.HighPass(new(100f + (50f * step), 2f - (0.1f * step))),
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(new(-40f + step, 2f + step, 1f + step, 20f + (10f * step), step)),
        _ => AudioEffectSettings.Limiter(new(-12f + (0.5f * step), 20f + (10f * step))),
    };

    internal static AudioMixerSetup Music(params AudioEffectSettings[] slots) => new() { Buses = [new() { Name = "music", Effects = slots }] };

    internal static BusEffect Make(AudioEffectSettings settings)
    {
        BusEffect effect = BusEffect.Create(settings, 48_000, new HeapAllocator())!;
        effect.Configure(settings);
        return effect;
    }

    /// <summary>Has the engine make effects that only count, or add a value too, and keeps them in a list.</summary>
    internal static Func<AudioEffectSettings, BusEffect?> Maker(List<TestEffect> made, INativeAllocator? memory = null, float add = 0f) => settings =>
    {
        if (settings.Kind == AudioEffectKind.None)
        {
            return null;
        }

        made.Add(add == 0f ? new TestEffect(allocator: memory) : TestEffect.Add(add));
        return made[^1];
    };

    /// <summary>Has the engine make its own effects, each in one that counts, and keeps those in a list.</summary>
    internal static Func<AudioEffectSettings, BusEffect?> Real(List<TestEffect> made, INativeAllocator memory) => settings =>
    {
        if (settings.Kind == AudioEffectKind.None)
        {
            return null;
        }

        made.Add(new TestEffect { Inner = BusEffect.Create(settings, 48_000, memory) });
        return made[^1];
    };

    internal static AudioBus PlayOnMusic(EngineRig rig, float[] samples, int loops = 0)
    {
        AudioBus music = rig.Engine.GetBus("music");
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, samples)), new AudioPlayOptions { Bus = music, Loops = loops });
        return music;
    }

    internal static float[] BlocksOf(float[] samples, int first, int count) =>
        samples[(first * Mixer.BlockSamples)..((first + count) * Mixer.BlockSamples)];

    /// <summary>
    /// After the first two blocks: the filter in slot 0 of music goes on, and new settings of its kind still find it there.
    /// </summary>
    internal static void AssertOldEffectGoesOn(EngineRig rig, BusEffect alone, float[] noise)
    {
        rig.Engine.Update();
        Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, 2, 2)), rig.Render(2 * Mixer.BlockFrames));
        Assert.True(rig.Engine.SetBusEffect(rig.Engine.GetBus("music"), 0, At(AudioEffectKind.LowPass, 2)).IsSuccess);
        rig.Engine.Update();
        alone.Configure(At(AudioEffectKind.LowPass, 2));
        Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, 4, 2)), rig.Render(2 * Mixer.BlockFrames));
    }
}
