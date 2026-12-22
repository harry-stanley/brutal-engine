using System;
using System.Linq;
using BrutalEngine.Audio.Effects;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioMixerSetupTests
{
    private static readonly string[] _builtIns = ["master", "music", "sfx", "ui", "voice"];

    private static readonly AudioEffectSettings _limiter = AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f));

    private static readonly AudioBusSetup _wind = new() { Name = "wind" };

    [Fact]
    public void Bus_Defaults()
    {
        AudioBusSetup bus = new() { Name = "steps" };

        Assert.Equal("steps", bus.Name);
        Assert.Null(bus.Parent);
        Assert.Equal(1f, bus.Volume);
        Assert.Equal(0f, bus.Pan);
        Assert.False(bus.Mute);
        Assert.False(bus.Solo);
        Assert.Empty(bus.Effects);
        Assert.Empty(new AudioMixerSetup().Buses);
    }

    [Fact]
    public void Default_IsANewObjectEachTime()
    {
        AudioMixerSetup setup = AudioMixerSetup.Default;

        Assert.NotSame(setup, AudioMixerSetup.Default);
        Assert.NotSame(setup.Buses[0], AudioMixerSetup.Default.Buses[0]);
        Assert.Equal(_builtIns, setup.Buses.Select(bus => bus.Name));
    }

    // The compiler's equality, which the docs describe: the lists count by reference, not by what they hold.
    [Fact]
    public void Equality_ComparesTheListsByReference()
    {
        AudioEffectSettings[] effects = [_limiter];
        AudioBusSetup bus = _wind with { Effects = effects };
        AudioBusSetup[] buses = [bus];

        Assert.Equal(_wind with { Effects = effects }, bus);
        Assert.NotEqual(_wind with { Effects = [_limiter] }, bus);
        Assert.Equal(new AudioMixerSetup { Buses = buses }, new AudioMixerSetup { Buses = buses });
        Assert.NotEqual(new AudioMixerSetup { Buses = [bus] }, new AudioMixerSetup { Buses = buses });
    }

    // An effect's getters throw for the wrong kind, so printing a setup must not reach them.
    [Fact]
    public void ToString_WithEffects_Prints()
    {
        Assert.StartsWith("AudioBusSetup { Name = master, ", AudioMixerSetup.Default.Buses[0].ToString(), StringComparison.Ordinal);
        Assert.StartsWith("AudioMixerSetup { Buses = ", AudioMixerSetup.Default.ToString(), StringComparison.Ordinal);
    }
}
