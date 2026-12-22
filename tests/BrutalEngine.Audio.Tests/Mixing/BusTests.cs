using System;
using System.Linq;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The buses: their names and handles.</summary>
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

    private static AudioMixerSetup Setup(params AudioBusSetup[] buses) => new() { Buses = buses };
}
