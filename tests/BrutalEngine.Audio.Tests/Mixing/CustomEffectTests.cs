using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Effects that a mixer setup names and a game writes.</summary>
public sealed class CustomEffectTests
{
    [Theory]
    [InlineData("Create")]
    [InlineData("null")]
    [InlineData("factory")]
    public void UnknownName_WarnsAndPassesThrough(string way)
    {
        // The engine doesn't run custom effects yet, so it doesn't even call a factory that it is given.
        AudioMixerSetup setup = new()
        {
            Buses =
            [
                new() { Name = "music", Effects = [AudioEffectSettings.Custom("echo"), default, AudioEffectSettings.Custom("crush")] },
                new() { Name = "ui", Effects = [AudioEffectSettings.Custom("echo")] },
            ],
        };
        Dictionary<string, Func<IAudioEffect>> factories = new() { ["echo"] = () => throw new InvalidOperationException("The factory was called.") };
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
                "Warning Audio: Bus 'music' has the custom effect 'echo' in slot 0, which the engine can't make, so the slot passes sound through.",
                "Warning Audio: Bus 'music' has the custom effect 'crush' in slot 2, which the engine can't make, so the slot passes sound through.",
                "Warning Audio: Bus 'ui' has the custom effect 'echo' in slot 0, which the engine can't make, so the slot passes sound through.",
            ],
            rig.Log);
    }
}
