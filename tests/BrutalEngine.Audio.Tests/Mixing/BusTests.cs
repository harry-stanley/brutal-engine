using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The buses: their names and handles, and what the voices on them come to at the output. The gains are powers of two, so
/// every expected sample is exact but those of the random row.
/// </summary>
public sealed class BusTests
{
    private static readonly string[] _builtIns = ["master", "music", "sfx", "ui", "voice"];

    [Theory]
    [InlineData("master")]
    [InlineData("music")]
    [InlineData("sfx")]
    [InlineData("ui")]
    [InlineData("voice")]
    [InlineData("steps")]
    [InlineData("a.b_c-9")]
    public void Names_Resolve(string name)
    {
        using EngineRig rig = new(setup: Setup(new() { Name = "steps", Parent = "sfx" }, new() { Name = "a.b_c-9" }));
        AudioEngine engine = rig.Engine;

        AudioBus bus = engine.GetBus(name);

        Assert.False(bus.IsNone);
        Assert.True(engine.TryGetBus(name, out AudioBus found));
        Assert.Equal(bus, found);
        Assert.Equal(name == "master", bus == engine.Master);
        Assert.Equal([name], _builtIns.Append("steps").Append("a.b_c-9").Where(other => engine.GetBus(other) == bus));
    }

    [Theory]
    [InlineData("steps", "steps")]
    [InlineData("Master", "Master")]
    [InlineData("SFX", "SFX")]
    [InlineData("", "")]
    [InlineData("sfx ", "sfx ")]
    [InlineData("\u00E9\n34567890123456789012345678901234567890123456789012345678901234", "\\u00E9\\u000A34567890123456789012345678901234567890123456789012345678901234")]
    [InlineData("\u00E9\n345678901234567890123456789012345678901234567890123456789012345", "\\u00E9\\u000A34567890123456789012345678901234567890123456789012345678901234...")]
    public void Names_Unknown_AreRefused(string name, string quoted)
    {
        using EngineRig rig = new();

        ArgumentException e = Assert.Throws<ArgumentException>(() => rig.Engine.GetBus(name));

        Assert.Equal("name", e.ParamName);
        Assert.StartsWith($"The mixer setup has no bus '{quoted}'.", e.Message, StringComparison.Ordinal);
        Assert.False(rig.Engine.TryGetBus(name, out AudioBus bus));
        Assert.True(bus.IsNone);
    }

    [Fact]
    public void Names_Null_Throws()
    {
        using EngineRig rig = new();

        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => rig.Engine.GetBus(null!)).ParamName);
        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => rig.Engine.TryGetBus(null!, out _)).ParamName);
    }

    [Fact]
    public void Names_DoNotAllocate()
    {
        using EngineRig rig = new();
        int found = Find(10);

        long before = GC.GetAllocatedBytesForCurrentThread();
        found += Find(1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1_010, found);

        int Find(int times)
        {
            int found = 0;
            for (int i = 0; i < times; i++)
            {
                bool all = rig.Engine.TryGetBus("ui", out AudioBus bus) && !rig.Engine.TryGetBus("UI", out _);
                found += all && rig.Engine.GetBus("ui") == bus && rig.Engine.Master != bus ? 1 : 0;
            }

            return found;
        }
    }

    [Theory]
    [InlineData(null, 0.25f)]
    [InlineData("master", 1f)]
    [InlineData("music", 0.5f)]
    [InlineData("sfx", 0.25f)]
    [InlineData("ui", 0.125f)]
    [InlineData("voice", 2f)]
    [InlineData("steps", 4f)]
    [InlineData("quiet", 0f)]
    public void Voice_PlaysOnItsBus(string? name, float gain)
    {
        // Every bus has a volume of its own, so the output tells which one the voice is on.
        using EngineRig rig = new(setup: Setup(
            new() { Name = "steps", Volume = 4f },
            new() { Name = "voice", Volume = 2f },
            new() { Name = "ui", Volume = 0.125f },
            new() { Name = "quiet", Volume = 0f },
            new() { Name = "sfx", Volume = 0.25f },
            new() { Name = "music", Volume = 0.5f }));

        Play(rig, name);

        AssertFrames(400, t => t < 300 ? RampFrame(t, gain) : default, rig.Render(400));
    }

    [Theory]
    [InlineData("leaf side middle top master")]
    [InlineData("master top middle side leaf")]
    [InlineData("side middle master leaf top")]
    [InlineData("middle leaf top side master")]
    public void Buses_AddUpToMaster(string declared)
    {
        // leaf and side feed middle, middle feeds top, and top feeds master. One voice plays on each of the four.
        AudioBusSetup[] buses =
        [
            new() { Name = "leaf", Parent = "middle", Volume = 4f },
            new() { Name = "side", Parent = "middle", Volume = 0.5f },
            new() { Name = "middle", Parent = "top", Volume = 0.25f },
            new() { Name = "top", Volume = 2f },
            new() { Name = "master", Volume = 0.5f },
        ];
        using EngineRig rig = new(setup: Setup([.. declared.Split(' ').Select(name => buses.Single(bus => bus.Name == name))]));

        Play(rig, "leaf", volume: 1f);
        Play(rig, "side", volume: 2f);
        Play(rig, "middle", volume: 0.5f);
        Play(rig, "top", volume: 4f);

        const float Middle = (1f * 4f) + (2f * 0.5f) + 0.5f;
        const float Top = (Middle * 0.25f) + 4f;
        AssertFrames(400, t => t < 300 ? RampFrame(t, Top * 2f * 0.5f) : default, rig.Render(400));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("music")]
    [InlineData("sfx")]
    [InlineData("ui")]
    [InlineData("voice")]
    public void Mute_SilencesTheBusItself(string? name)
    {
        // Each built-in bus is muted in turn: only the voice's own and master silence it.
        foreach (string muted in _builtIns)
        {
            using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = muted, Mute = true }));
            Play(rig, name);
            bool silent = muted == "master" || muted == (name ?? "sfx");
            AssertFrames(400, t => t < 300 && !silent ? RampFrame(t) : default, rig.Render(400));
        }
    }

    // Worked out by hand: a balance only turns the other side down.
    [Theory]
    [InlineData("music", -1f, 1f, 0f)]
    [InlineData("music", -0.5f, 1f, 0.5f)]
    [InlineData("music", 0f, 1f, 1f)]
    [InlineData("music", 0.5f, 0.5f, 1f)]
    [InlineData("music", 1f, 0f, 1f)]
    [InlineData("master", 0.25f, 0.75f, 1f)]
    [InlineData("master", -0.25f, 1f, 0.75f)]
    public void Balance_MatchesTheLaw(string name, float pan, float left, float right)
    {
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = name, Volume = 2f, Pan = pan }));

        Play(rig, "music");

        AssertFrames(400, t => t < 300 ? ((t + 1) * 2f * left, -(t + 1) * 2f * right) : default, rig.Render(400));
    }

    // leaf and side feed middle, middle feeds top, and top and other feed master.
    [Theory]
    [InlineData("", "", "master top middle leaf side other")]
    [InlineData("leaf", "", "master top middle leaf")]
    [InlineData("middle", "", "master top middle leaf side")]
    [InlineData("master", "", "master top middle leaf side other")]
    [InlineData("leaf other", "", "master top middle leaf other")]
    [InlineData("top side", "", "master top middle leaf side")]
    [InlineData("leaf", "top", "master")]
    [InlineData("leaf", "leaf", "master top middle")]
    [InlineData("leaf", "other", "master top middle leaf")]
    [InlineData("", "middle", "master top other")]
    [InlineData("", "side", "master top middle leaf other")]
    [InlineData("", "master", "")]
    public void Solo_FollowsTheTree(string soloed, string muted, string audible)
    {
        // A voice plays on each bus, each at half the volume of the one before, so the output tells which ones are heard.
        string[] names = ["master", "top", "middle", "leaf", "side", "other"];
        string?[] parents = [null, null, "top", "middle", "middle", null];
        AudioBusSetup[] buses = [.. names.Zip(parents, (name, parent) => new AudioBusSetup
        {
            Name = name, Parent = parent, Solo = soloed.Split(' ').Contains(name), Mute = muted.Split(' ').Contains(name),
        })];
        using EngineRig rig = new(setup: Setup([buses[3], buses[1], buses[5], buses[2], buses[0], buses[4]]));

        for (int i = 0; i < names.Length; i++)
        {
            Play(rig, names[i], VolumeOf(i));
        }

        float gain = Enumerable.Range(0, names.Length).Where(i => audible.Split(' ').Contains(names[i])).Sum(VolumeOf);
        AssertFrames(400, t => t < 300 ? RampFrame(t, gain) : default, rig.Render(400));

        static float VolumeOf(int voice) => 4f / (1 << voice);
    }

    [Fact]
    public void Master_Clamps()
    {
        // Volume 4 on a bus at volume 4, which is 16 times the clip. What stays within 1 is untouched.
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "loud", Volume = 4f }), headroom: 1f);
        float[] clip = [1f, -1f, 1f / 16, -1f / 16, 1f / 32, -1f / 32, 17f / 256, -17f / 256];
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, clip)), new AudioPlayOptions { Bus = rig.Engine.GetBus("loud"), Volume = 4f });
        rig.Engine.Update();

        Assert.Equal([1f, -1f, 1f, -1f, 0.5f, -0.5f, 1f, -1f, 0f, 0f], rig.Render(5));
    }

    [Theory]
    [InlineData(false, 0.75f, 0f, 2)]
    [InlineData(true, 0.25f, 0.25f, 0)]
    public void Master_ClampsAndRemovesNonFinite(bool muted, float normal, float atThePeak, int nonFinite)
    {
        // The last frame of the first block is as loud as a float can be, and infinite at volume 4. On the left the two voices
        // on the bus are of opposite signs there, which makes NaN. A muted bus keeps all that to itself.
        const int Peak = BlockFrames - 1;
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "loud", Volume = 4f, Mute = muted }), headroom: 1f);
        rig.NonFiniteSamples = nonFinite;
        foreach ((float left, float right) in ((float, float)[])[(float.MaxValue, float.MaxValue), (-float.MaxValue, 0f)])
        {
            float[] clip = [.. Enumerable.Repeat(1f / 64, 1_024)];
            (clip[Peak * 2], clip[(Peak * 2) + 1]) = (left, right);
            _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, clip)), new AudioPlayOptions { Bus = rig.Engine.GetBus("loud"), Volume = 4f });
        }

        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(512))), new AudioPlayOptions { Volume = 0.25f });
        rig.Engine.Update();

        AssertFrames(512, t => t == Peak ? (atThePeak, atThePeak) : (normal, normal), rig.Render(512));
        Assert.Equal(nonFinite, rig.Engine.Mixer.NonFiniteSamples);
    }

    [Fact]
    public void RandomGraphs_MatchReference()
    {
        // The setups' names, trees and pans, with fewer silent buses. The reference follows each voice from bus to bus.
        long heard = 0;
        long silent = 0;
        long clamped = 0;
        Gen<(int Bus, float Left, float Right)> voice = Gen.Select(Gen.Int[0, 1_000], Gen.Float[-1f, 1f], Gen.Float[-1f, 1f]);
        Gen.Select(MixerSetups.Valid, Gen.Int[0, 11].Array[64], Gen.Bool, voice.Array[1, 12]).Sample(
            (given, dice, solos, voices) =>
            {
                AudioMixerSetup setup = new()
                {
                    Buses = [.. given.Buses.Select((bus, i) => bus with
                    {
                        Volume = dice[i] == 0 ? bus.Volume : 0.5f + (bus.Volume / 4f),
                        Pan = dice[i] < 3 ? bus.Pan : bus.Pan / 4f,
                        Mute = dice[i] == 1,
                        Solo = solos && dice[i] == 2,
                        Effects = [],
                    })],
                };
                AudioBusSetup[] buses = [.. setup.Resolve().Value.Select(bus => bus.Bus)];
                using EngineRig rig = new(setup: setup, headroom: 1f);
                (double left, double right, double size) = (0, 0, 0);
                foreach ((int number, float leftSample, float rightSample) in voices)
                {
                    AudioBusSetup bus = buses[number % buses.Length];
                    AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, [leftSample, rightSample]));
                    _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus(bus.Name) });
                    (double leftGain, double rightGain) = GainsToMaster(buses, bus);
                    (left, right) = (left + (leftSample * leftGain), right + (rightSample * rightGain));
                    size += Math.Abs(leftSample * leftGain) + Math.Abs(rightSample * rightGain);
                    _ = leftGain + rightGain > 0 ? heard++ : silent++;
                }

                rig.Engine.Update();
                float[] samples = rig.Render(2);

                clamped += (Math.Abs(left) > 1 ? 1 : 0) + (Math.Abs(right) > 1 ? 1 : 0);
                Assert.Equal(Math.Clamp(left, -1, 1), samples[0], 1e-9 + (1e-5 * size));
                Assert.Equal(Math.Clamp(right, -1, 1), samples[1], 1e-9 + (1e-5 * size));
                Assert.Equal([0f, 0f], samples[2..]);
            },
            iter: 500,
            threads: 1);

        Assert.True(heard > 500, $"Only {heard} voices were heard.");
        Assert.True(silent > 500, $"Only {silent} voices were silent.");
        Assert.True(clamped > 30, $"Only {clamped} samples were clamped.");
    }

    [Theory]
    [InlineData("a>b b>c c", "a b c music sfx ui voice master")]
    [InlineData("master c b>c a>b", "a b c music sfx ui voice master")]
    [InlineData("x p d>p", "x d p music sfx ui voice master")]
    [InlineData("ui>sfx sfx>music music>voice", "ui sfx music voice master")]
    public void Order_ChildrenFirst(string declared, string expected)
    {
        // Of the buses that could come next, the first of the setup does: x, though d is deeper.
        AudioMixerSetup setup = Setup([.. declared.Split(' ').Select(bus => bus.Split('>')).Select(
            bus => new AudioBusSetup { Name = bus[0], Parent = bus.Length > 1 ? bus[1] : null })]);
        ResolvedBus[] resolved = setup.Resolve().Value;
        using BusGraph graph = Graph(setup);

        Assert.Equal(expected.Split(' '), graph.Order.ToArray().Select(slot => resolved[slot].Bus.Name));
    }

    [Fact]
    public void SixtyFourBuses_InARow_Play()
    {
        using EngineRig rig = new(setup: LongestRow());

        Play(rig, "b58");

        AssertFrames(400, t => t < 300 ? RampFrame(t) : default, rig.Render(400));
    }

    [Fact]
    public void QuietBus_LeavesNothingBehind()
    {
        // The bus has 100 frames of sound in the first block, none in the second, and 100 others in the third.
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "steps", Parent = "ui" }));
        AudioClip clip = Ramp(rig, 100);
        AudioBus steps = rig.Engine.GetBus("steps");
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = steps });
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = steps, StartAt = new AudioTime(640) });
        rig.Engine.Update();

        AssertFrames(1_024, t => t < 100 ? RampFrame(t) : t is >= 640 and < 740 ? RampFrame(t - 640) : default, rig.Render(1_024));
    }

    [Fact]
    public void SilentBus_IsClearedForTheNextBlock()
    {
        // What a silent bus and its child mixed in one block must not be there in the next, although nobody hears either.
        using BusGraph graph = Graph(Setup(new() { Name = "cave", Mute = true }, new() { Name = "drops", Parent = "cave" }));
        graph.Open(0).Fill(float.NaN);
        graph.Open(1).Fill(float.NaN);
        float[] output = new float[BlockFrames * 2];

        graph.MixInto(output);

        Assert.All(output, sample => Assert.Equal(0f, sample));
        Assert.All(graph.Open(0).ToArray(), sample => Assert.Equal(0f, sample));
        Assert.All(graph.Open(1).ToArray(), sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void StolenVoice_FadesOnItsOwnBus()
    {
        // The new voice is on a silent bus. What is heard is the stolen one's fade, at the volume of the bus it was on.
        float[] full = Steal(1f);

        Assert.True(full[0] > 0.9f);
        Assert.Equal(full.Select(sample => sample * 0.5f), Steal(0.5f));

        static float[] Steal(float musicVolume)
        {
            using EngineRig rig = new(maxVoices: 1, setup: Setup(new() { Name = "music", Volume = musicVolume }, new() { Name = "ui", Volume = 0f }));
            AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(1_000)));
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus("ui") });
            rig.Engine.Update();
            Assert.Equal(1, rig.Engine.VoicesStolen);
            return rig.Render(BlockFrames);
        }
    }

    [Theory]
    [InlineData(5u, 1u)]
    [InlineData(uint.MaxValue, 1u)]
    [InlineData(2u, 2u)]
    [InlineData(2u, uint.MaxValue)]
    public void Play_StaleBus_Throws(uint index, uint generation)
    {
        // The engine has five buses, all of generation 1. Its one voice would be stolen.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = rig.Clip();
        AudioClip other = rig.Clip();
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        AudioBus stale = new(new Handle(index, generation));

        StaleHandleException e = Assert.Throws<StaleHandleException>(() => rig.Engine.Play(other, new AudioPlayOptions { Bus = stale }));

        Assert.Equal(stale.Value, e.Handle);
        Assert.True(rig.Engine.IsPlaying(voice));
        Assert.Equal((1, 0, 0), (rig.Engine.StagedCommands, rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(0, EngineRig.VoiceReferences(other));
    }

    [Fact]
    public void Play_ForeignBus_NamesTheSlotOrThrows()
    {
        using EngineRig foreign = new(setup: Setup([.. _builtIns.Append("steps").Select(name => new AudioBusSetup { Name = name })]));
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "ui", Volume = 0f }));
        AudioClip clip = Ramp(rig, 300);

        // Slot 0 is master in the foreign engine, and the silent ui in this one.
        Assert.Equal(foreign.Engine.Master, rig.Engine.GetBus("ui"));
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = foreign.Engine.Master });
        rig.Engine.Update();
        Assert.All(rig.Render(BlockFrames), sample => Assert.Equal(0f, sample));
        AudioPlayOptions options = new() { Bus = foreign.Engine.GetBus("steps") };
        _ = Assert.Throws<StaleHandleException>(() => rig.Engine.Play(clip, options));
    }

    /// <summary>All 64 buses: b58 feeds b57, and so on to b0, which feeds master as the built-in ones do.</summary>
    internal static AudioMixerSetup LongestRow() =>
        Setup([.. Enumerable.Range(0, 59).Select(i => new AudioBusSetup { Name = $"b{i}", Parent = i == 0 ? null : $"b{i - 1}" })]);

    /// <summary>Multiplies the gains of every bus on the way from one to the output, by the rules as the design note has them.</summary>
    private static (double Left, double Right) GainsToMaster(AudioBusSetup[] buses, AudioBusSetup bus)
    {
        (double left, double right) = (1, 1);
        foreach (AudioBusSetup at in Way(bus))
        {
            bool audible = !buses.Any(other => other.Solo) || Way(at).Any(above => above.Solo)
                || buses.Any(other => other.Solo && Way(other).Contains(at));
            double volume = audible && !at.Mute ? at.Volume : 0;
            left *= volume * Math.Min(1, 1 - (double)at.Pan);
            right *= volume * Math.Min(1, 1 + (double)at.Pan);
        }

        return (left, right);

        // The bus itself, the one it feeds, and so on to master.
        List<AudioBusSetup> Way(AudioBusSetup from)
        {
            List<AudioBusSetup> way = [from];
            while (way[^1].Name != "master")
            {
                way.Add(buses.Single(other => other.Name == (way[^1].Parent ?? "master")));
            }

            return way;
        }
    }

    private static BusGraph Graph(AudioMixerSetup setup)
    {
        ResolvedBus[] buses = setup.Resolve().Value;
        return new(buses, new BusTable(setup, buses, null), new HeapAllocator(), (_, _) => null);
    }

    private static AudioMixerSetup Setup(params AudioBusSetup[] buses) => new() { Buses = buses };

    /// <summary>Plays 300 frames of <see cref="Ramp"/> on a bus from the next block on; null for no bus.</summary>
    private static void Play(EngineRig rig, string? bus, float volume = 1f)
    {
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { Bus = bus is null ? default : rig.Engine.GetBus(bus), Volume = volume });
        rig.Engine.Update();
    }
}
