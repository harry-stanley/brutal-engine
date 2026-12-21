using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioPlayOptionsTests
{
    private const int Iterations = 1_000;

    // Every option with the default the design note gives it and a valid value that differs from the default.
    private static readonly (string Option, object Default, object Changed)[] _options =
    [
        ("Bus", default(AudioBus), new AudioBus(new Handle(3, 1))),
        ("Scope", default(AudioScope), new AudioScope(new Handle(5, 2))),
        ("Volume", 1f, 0.5f),
        ("Pitch", 1f, 2f),
        ("Pan", 0f, -0.75f),
        ("Priority", (byte)128, (byte)200),
        ("Loops", 0, 3),
        ("LoopStartFrame", -1L, 480L),
        ("StartFrame", 0L, 960L),
        ("StartAt", default(AudioTime), new AudioTime(48_000)),
        ("FadeInSeconds", 0f, 1.5f),
        ("StartPaused", false, true),
    ];

    /// <summary>The name of every option; each row runs once per option.</summary>
    public static TheoryData<string> OptionNames
    {
        get
        {
            TheoryData<string> names = [];
            foreach ((string option, _, _) in _options)
            {
                names.Add(option);
            }

            return names;
        }
    }

    [Fact]
    public void Defaults_MatchTheNote()
    {
        AudioPlayOptions options = new();

        Assert.Equal(1f, options.Volume);
        Assert.Equal(1f, options.Pitch);
        Assert.Equal(128, options.Priority);
        Assert.Equal(-1, options.LoopStartFrame);
        Assert.True(options.Bus.IsNone);
        Assert.True(options.Scope.IsNone);
        Assert.Equal(0f, options.Pan);
        Assert.Equal(0, options.Loops);
        Assert.Equal(0, options.StartFrame);
        Assert.Equal(AudioTime.Immediate, options.StartAt);
        Assert.Equal(0f, options.FadeInSeconds);
        Assert.False(options.StartPaused);
    }

    [Theory]
    [MemberData(nameof(OptionNames))]
    public void With_KeepsOthers(string option)
    {
        AudioPlayOptions start = new();
        object value = Array.Find(_options, o => o.Option == option).Changed;

        AudioPlayOptions changed = Set(start, option, value);

        foreach ((string name, object expected, _) in _options)
        {
            Assert.Equal(name == option ? value : expected, Get(changed, name));
        }

        // The one changed property is enough to make the options unequal.
        Assert.NotEqual(start, changed);
        Assert.Equal(changed, Set(start, option, value));
    }

    [Theory]
    [MemberData(nameof(OptionNames))]
    public void With_FromOptionsAllSet_KeepsOthers(string option)
    {
        AudioPlayOptions start = AllChanged();
        object value = Array.Find(_options, o => o.Option == option).Default;

        AudioPlayOptions changed = Set(start, option, value);

        foreach ((string name, _, object expected) in _options)
        {
            Assert.Equal(name == option ? value : expected, Get(changed, name));
        }
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work (the default equality comparers) isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Calls every member except <c>ToString</c> and <c>Equals(object)</c>, folding each result into a checksum so none
    /// is dropped.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            AudioPlayOptions options = new()
            {
                Bus = new AudioBus(new Handle((uint)i, 1)),
                Scope = new AudioScope(new Handle((uint)i, 2)),
                Volume = 0.5f,
                Pitch = 2f,
                Pan = -0.5f,
                Priority = (byte)i,
                Loops = i,
                LoopStartFrame = i,
                StartFrame = i,
                StartAt = new AudioTime(i),
                FadeInSeconds = 1f,
                StartPaused = true,
            };
            AudioPlayOptions other = options with { StartPaused = false };

            checksum += (long)options.Bus.Value.RawValue + (long)options.Scope.Value.RawValue;
            checksum += (long)(options.Volume + options.Pitch + options.Pan + options.FadeInSeconds);
            checksum += options.Priority + options.Loops + options.LoopStartFrame + options.StartFrame + options.StartAt.Frame;
            checksum += (options.StartPaused ? 1 : 2) + (options.Equals(other) ? 1 : 2);
            checksum += options == other || options != other ? options.GetHashCode() : 0;
        }

        return checksum;
    }

    private static AudioPlayOptions AllChanged()
    {
        AudioPlayOptions options = new();
        foreach ((string option, _, object changed) in _options)
        {
            options = Set(options, option, changed);
        }

        return options;
    }

    private static object Get(AudioPlayOptions options, string option) => option switch
    {
        "Bus" => options.Bus,
        "Scope" => options.Scope,
        "Volume" => options.Volume,
        "Pitch" => options.Pitch,
        "Pan" => options.Pan,
        "Priority" => options.Priority,
        "Loops" => options.Loops,
        "LoopStartFrame" => options.LoopStartFrame,
        "StartFrame" => options.StartFrame,
        "StartAt" => options.StartAt,
        "FadeInSeconds" => options.FadeInSeconds,
        "StartPaused" => options.StartPaused,
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, "No such option."),
    };

    private static AudioPlayOptions Set(AudioPlayOptions options, string option, object value) => option switch
    {
        "Bus" => options with { Bus = (AudioBus)value },
        "Scope" => options with { Scope = (AudioScope)value },
        "Volume" => options with { Volume = (float)value },
        "Pitch" => options with { Pitch = (float)value },
        "Pan" => options with { Pan = (float)value },
        "Priority" => options with { Priority = (byte)value },
        "Loops" => options with { Loops = (int)value },
        "LoopStartFrame" => options with { LoopStartFrame = (long)value },
        "StartFrame" => options with { StartFrame = (long)value },
        "StartAt" => options with { StartAt = (AudioTime)value },
        "FadeInSeconds" => options with { FadeInSeconds = (float)value },
        "StartPaused" => options with { StartPaused = (bool)value },
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, "No such option."),
    };
}
