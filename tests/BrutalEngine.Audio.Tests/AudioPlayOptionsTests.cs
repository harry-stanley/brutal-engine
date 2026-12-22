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

        // The defaults are playable as they are.
        options.Validate();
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

    [Theory]
    [InlineData("Volume", 0f, 4f, "from 0 to 4.")]
    [InlineData("Pitch", 0.25f, 4f, "from 0.25 to 4.")]
    [InlineData("Pan", -1f, 1f, "from -1 to 1.")]
    [InlineData("FadeInSeconds", 0f, 60f, "from 0 to 60.")]
    public void Ranges_EdgesPass_OutsideFail(string option, float min, float max, string range)
    {
        foreach (float inside in (float[])[min, MathF.BitIncrement(min), 1f, MathF.BitDecrement(max), max])
        {
            Set(new AudioPlayOptions(), option, inside).Validate();
        }

        foreach (float outside in (float[])[MathF.BitDecrement(min), MathF.BitIncrement(max), -100f, 100f, float.MinValue, float.MaxValue])
        {
            AssertRejected(option, outside, $"AudioPlayOptions.{option} must be {range}");
        }
    }

    [Theory]
    [InlineData("Volume", float.NaN)]
    [InlineData("Volume", float.PositiveInfinity)]
    [InlineData("Volume", float.NegativeInfinity)]
    [InlineData("Pitch", float.NaN)]
    [InlineData("Pitch", float.PositiveInfinity)]
    [InlineData("Pitch", float.NegativeInfinity)]
    [InlineData("Pan", float.NaN)]
    [InlineData("Pan", float.PositiveInfinity)]
    [InlineData("Pan", float.NegativeInfinity)]
    [InlineData("FadeInSeconds", float.NaN)]
    [InlineData("FadeInSeconds", float.PositiveInfinity)]
    [InlineData("FadeInSeconds", float.NegativeInfinity)]
    public void Ranges_NonFinite_Fail(string option, float value)
    {
        AssertRejected(option, value, $"AudioPlayOptions.{option} must be from ");
    }

    [Fact]
    public void LoopsAndFrames_Limits()
    {
        foreach (int loops in (int[])[-1, 0, 1, int.MaxValue])
        {
            (new AudioPlayOptions() with { Loops = loops }).Validate();
        }

        // 2^32 - 2 is -2 in its low 32 bits, so a check that narrows the frame rejects it.
        foreach (long frame in (long[])[-1, 0, 1, uint.MaxValue - 1L, long.MaxValue])
        {
            (new AudioPlayOptions() with { LoopStartFrame = frame }).Validate();
        }

        foreach (long frame in (long[])[0, 1, uint.MaxValue - 1L, long.MaxValue])
        {
            (new AudioPlayOptions() with { StartFrame = frame }).Validate();
        }

        AssertRejected("Loops", -2, "AudioPlayOptions.Loops must be -1 ");
        AssertRejected("Loops", int.MinValue, "AudioPlayOptions.Loops must be -1 ");
        AssertRejected("LoopStartFrame", -2L, "AudioPlayOptions.LoopStartFrame must be -1 ");
        AssertRejected("LoopStartFrame", long.MinValue, "AudioPlayOptions.LoopStartFrame must be -1 ");
        AssertRejected("StartFrame", -1L, "AudioPlayOptions.StartFrame must be 0 or more.");
        AssertRejected("StartFrame", long.MinValue, "AudioPlayOptions.StartFrame must be 0 or more.");
    }

    [Fact]
    public void Default_FailsNamingPitch()
    {
        AudioPlayOptions options = default;
        Assert.NotEqual(new AudioPlayOptions(), options);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        Assert.Equal("options", e.ParamName);
        Assert.Equal(0f, e.ActualValue);
        Assert.Contains("AudioPlayOptions.Pitch must be from 0.25 to 4.", e.Message, StringComparison.Ordinal);
        Assert.Contains("start from new AudioPlayOptions()", e.Message, StringComparison.Ordinal);

        // Pitch is the only thing wrong with it: the other zeros are in range.
        (options with { Pitch = 1f }).Validate();
    }

    [Theory]
    [InlineData(0.2f)]
    [InlineData(-1f)]
    [InlineData(5f)]
    [InlineData(float.NaN)]
    public void Pitch_OutOfRangeButNotZero_MessageDoesNotMentionDefault(float pitch)
    {
        AudioPlayOptions options = new() { Pitch = pitch };

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        Assert.DoesNotContain("new AudioPlayOptions()", e.Message, StringComparison.Ordinal);
    }

    // Each row breaks two options that are checked one after the other; the message names the first.
    [Theory]
    [InlineData("Volume", "Pitch")]
    [InlineData("Pitch", "Pan")]
    [InlineData("Pan", "Loops")]
    [InlineData("Loops", "LoopStartFrame")]
    [InlineData("LoopStartFrame", "StartFrame")]
    [InlineData("StartFrame", "FadeInSeconds")]
    public void Validate_TwoBrokenOptions_NamesTheFirstChecked(string first, string second)
    {
        AudioPlayOptions options = Set(Set(new AudioPlayOptions(), first, Broken(first)), second, Broken(second));

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        Assert.Contains($"AudioPlayOptions.{first} must be ", e.Message, StringComparison.Ordinal);

        // The casts keep each value its option's type: without them the switch converts every arm to float.
        static object Broken(string option) => option switch
        {
            "Loops" => (object)-2,
            "LoopStartFrame" or "StartFrame" => (object)-2L,
            _ => 100f,
        };
    }

    [Fact]
    public void Validate_OptionsWithoutARange_AnyValuePasses()
    {
        (new AudioPlayOptions() with { Priority = byte.MinValue }).Validate();
        (new AudioPlayOptions() with { Priority = byte.MaxValue }).Validate();
        (new AudioPlayOptions() with { StartAt = new AudioTime(long.MinValue) }).Validate();
        (new AudioPlayOptions() with { StartAt = new AudioTime(long.MaxValue) }).Validate();
        (new AudioPlayOptions() with { Bus = new AudioBus(new Handle(uint.MaxValue, uint.MaxValue)) }).Validate();
        (new AudioPlayOptions() with { Scope = new AudioScope(new Handle(uint.MaxValue, uint.MaxValue)) }).Validate();
        (new AudioPlayOptions() with { StartPaused = true }).Validate();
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
            options.Validate();

            checksum += (long)options.Bus.Value.RawValue + (long)options.Scope.Value.RawValue;
            checksum += (long)(options.Volume + options.Pitch + options.Pan + options.FadeInSeconds);
            checksum += options.Priority + options.Loops + options.LoopStartFrame + options.StartFrame + options.StartAt.Frame;
            checksum += (options.StartPaused ? 1 : 2) + (options.Equals(other) ? 1 : 2);
            checksum += options == other || options != other ? options.GetHashCode() : 0;
        }

        return checksum;
    }

    /// <summary>Sets one option on the defaults and asserts that <c>Validate</c> refuses it, naming it and its value.</summary>
    private static void AssertRejected(string option, object value, string expectedMessage)
    {
        AudioPlayOptions options = Set(new AudioPlayOptions(), option, value);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);

        Assert.Equal("options", e.ParamName);
        Assert.Equal(value, e.ActualValue);
        Assert.Contains(expectedMessage, e.Message, StringComparison.Ordinal);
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
