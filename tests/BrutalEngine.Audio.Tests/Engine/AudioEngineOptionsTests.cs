using System;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

public sealed class AudioEngineOptionsTests : IDisposable
{
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly TrackingAllocator _tracking = new(new HeapAllocator(), nameof(AudioEngineOptionsTests));

    public void Dispose()
    {
        _tracking.ThrowIfLeaks();
        _logger.Dispose();
    }

    [Fact]
    public void Defaults_MatchNote()
    {
        AudioEngineOptions options = new() { Logger = _logger };

        Assert.Same(_logger, options.Logger);
        Assert.Null(options.Allocator);
        Assert.Same(TimeProvider.System, options.TimeProvider);
        Assert.Equal(["master", "music", "sfx", "ui", "voice"], options.Setup.Buses.Select(bus => bus.Name));
        Assert.Equal([AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f))], options.Setup.Buses[0].Effects);
        Assert.Equal(64, options.MaxVoices);
        Assert.Equal(8, options.MaxStreams);
        Assert.Equal(32, options.MaxScopes);
        Assert.Null(options.SampleRate);
        Assert.Null(options.DeviceName);
        Assert.Null(options.DeviceBufferFrames);
        Assert.Equal(4096, options.CommandCapacity);
    }

    [Theory]
    [InlineData("MaxVoices", 0)]
    [InlineData("MaxVoices", 1025)]
    [InlineData("MaxVoices", int.MinValue)]
    [InlineData("MaxStreams", 0)]
    [InlineData("MaxStreams", 65)]
    [InlineData("MaxStreams", int.MinValue)]
    [InlineData("MaxScopes", 0)]
    [InlineData("MaxScopes", 257)]
    [InlineData("MaxScopes", int.MinValue)]
    [InlineData("SampleRate", 22_049)]
    [InlineData("SampleRate", 192_001)]
    [InlineData("SampleRate", int.MinValue)]
    [InlineData("DeviceBufferFrames", 63)]
    [InlineData("DeviceBufferFrames", 8193)]
    [InlineData("DeviceBufferFrames", int.MinValue)]
    [InlineData("CommandCapacity", 255)]
    [InlineData("CommandCapacity", 65_537)]
    [InlineData("CommandCapacity", 128)]
    [InlineData("CommandCapacity", 131_072)]
    [InlineData("CommandCapacity", 4095)]
    [InlineData("CommandCapacity", 4097)]
    [InlineData("CommandCapacity", int.MinValue)]
    public void Ranges_Rejected(string option, int value)
    {
        // MaxVoices is at its maximum, so a MaxStreams row fails its own range check, not the MaxVoices one.
        AudioEngineOptions options = With(Options() with { MaxVoices = option == "MaxVoices" ? 64 : 1024 }, option, value);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => AudioEngine.Create(null, options));

        Assert.Equal("options", e.ParamName);
        Assert.Equal(value, e.ActualValue);
        Assert.Contains($"AudioEngineOptions.{option} must be from ", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(8, 9)]
    [InlineData(63, 64)]
    public void Ranges_MaxStreamsAboveMaxVoices_Rejected(int maxVoices, int maxStreams)
    {
        AudioEngineOptions options = Options() with { MaxVoices = maxVoices, MaxStreams = maxStreams };

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => AudioEngine.Create(null, options));

        Assert.Equal("options", e.ParamName);
        Assert.Equal(maxStreams, e.ActualValue);
        Assert.Contains(
            $"AudioEngineOptions.MaxStreams must be at most MaxVoices ({maxVoices}).", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Theory]
    [InlineData("MaxVoices", 1)]
    [InlineData("MaxVoices", 1024)]
    [InlineData("MaxStreams", 1)]
    [InlineData("MaxStreams", 64)]
    [InlineData("MaxScopes", 1)]
    [InlineData("MaxScopes", 256)]
    [InlineData("SampleRate", 22_050)]
    [InlineData("SampleRate", 192_000)]
    [InlineData("SampleRate", null)]
    [InlineData("DeviceBufferFrames", 64)]
    [InlineData("DeviceBufferFrames", 8192)]
    [InlineData("DeviceBufferFrames", null)]
    [InlineData("CommandCapacity", 256)]
    [InlineData("CommandCapacity", 65_536)]
    public void Ranges_Edges_Accepted(string option, int? value)
    {
        // MaxVoices 1 needs MaxStreams 1, which also accepts MaxStreams equal to MaxVoices; MaxStreams 64 runs with
        // MaxVoices 64, the same edge at the top.
        AudioEngineOptions options = With(Options(), option, value);
        if (option == "MaxVoices" && value == 1)
        {
            options = options with { MaxStreams = 1 };
        }

        using (var engine = AudioEngine.Create(null, options))
        {
            Assert.Same(options, engine.Options);
        }

        _tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData("Logger")]
    [InlineData("TimeProvider")]
    [InlineData("Setup")]
    public void Create_NullOption_Throws(string option)
    {
        AudioEngineOptions options = option switch
        {
            "Logger" => Options() with { Logger = null! },
            "TimeProvider" => Options() with { TimeProvider = null! },
            _ => Options() with { Setup = null! },
        };

        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => AudioEngine.Create(null, options));

        Assert.Equal("options", e.ParamName);
        Assert.Contains($"AudioEngineOptions.{option} must not be null.", e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    [Fact]
    public void Create_NullOptions_Throws()
    {
        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => AudioEngine.Create(null, null!));

        Assert.Equal("options", e.ParamName);
    }

    [Theory]
    [InlineData("null list", "mixer setup: Buses is null")]
    [InlineData("volume", "mixer setup: bus 1 'cave': Volume is 5, expected 0 to 4")]
    [InlineData("effect", "mixer setup: bus 1 'cave': effect 0 (Limiter): CeilingDb isn't valid")]
    [InlineData("parent", "mixer setup: bus 1 'cave': its parent 'nowhere' isn't a bus of the setup")]
    [InlineData("cycle", "mixer setup: bus 0 'hall': its parents form a cycle: hall -> cave -> hall")]
    [InlineData("count", "mixer setup: 65 buses with the built-in ones, expected at most 64")]
    public void Setup_Invalid_Throws(string broken, string expectedMessage)
    {
        AudioBusSetup hall = new() { Name = "hall" };
        AudioBusSetup cave = new() { Name = "cave", Parent = "hall" };
        AudioBusSetup[]? buses = broken switch
        {
            "null list" => null,
            "volume" => [hall, cave with { Volume = 5f }],
            "effect" => [hall, cave with { Effects = [AudioEffectSettings.Limiter(new(CeilingDb: 1f, ReleaseMs: 100f))] }],
            "parent" => [hall, cave with { Parent = "nowhere" }],
            "cycle" => [hall with { Parent = "cave" }, cave],
            _ => [.. Enumerable.Range(0, 60).Select(i => new AudioBusSetup { Name = $"b{i}" })],
        };

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => AudioEngine.Create(null, Options() with { Setup = new AudioMixerSetup { Buses = buses! } }));

        Assert.Equal("options", e.ParamName);
        Assert.StartsWith(expectedMessage, e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    // Each row breaks two options that are checked one after the other; the message names the first.
    [Theory]
    [InlineData("Logger", "AudioEngineOptions.Logger must not be null.")]
    [InlineData("TimeProvider", "AudioEngineOptions.TimeProvider must not be null.")]
    [InlineData("Setup", "AudioEngineOptions.Setup must not be null.")]
    [InlineData("MaxVoices", "AudioEngineOptions.MaxVoices must be from ")]
    [InlineData("MaxStreams", "AudioEngineOptions.MaxStreams must be from ")]
    [InlineData("MaxStreamsAboveMaxVoices", "AudioEngineOptions.MaxStreams must be at most MaxVoices (63).")]
    [InlineData("MaxScopes", "AudioEngineOptions.MaxScopes must be from ")]
    [InlineData("SampleRate", "AudioEngineOptions.SampleRate must be from ")]
    [InlineData("DeviceBufferFrames", "AudioEngineOptions.DeviceBufferFrames must be from ")]
    [InlineData("CommandCapacity", "AudioEngineOptions.CommandCapacity must be from ")]
    public void Create_TwoBrokenOptions_NamesTheFirstChecked(string first, string expectedMessage)
    {
        AudioEngineOptions options = first switch
        {
            "Logger" => Options() with { Logger = null!, TimeProvider = null! },
            "TimeProvider" => Options() with { TimeProvider = null!, Setup = null! },
            "Setup" => Options() with { Setup = null!, MaxVoices = 0 },
            "MaxVoices" => Options() with { MaxVoices = 0, MaxStreams = 0 },

            // Out of its own range and above MaxVoices: the range check comes first.
            "MaxStreams" => Options() with { MaxStreams = 65 },
            "MaxStreamsAboveMaxVoices" => Options() with { MaxVoices = 63, MaxStreams = 64, MaxScopes = 0 },
            "MaxScopes" => Options() with { MaxScopes = 0, SampleRate = 1 },
            "SampleRate" => Options() with { SampleRate = 1, DeviceBufferFrames = 1 },
            "DeviceBufferFrames" => Options() with { DeviceBufferFrames = 1, CommandCapacity = 3 },
            "CommandCapacity" => Options() with { CommandCapacity = 3, Setup = new AudioMixerSetup { Buses = null! } },
            _ => throw new ArgumentOutOfRangeException(nameof(first), first, "No such case."),
        };

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => AudioEngine.Create(null, options));

        Assert.Contains(expectedMessage, e.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tracking.TotalAllocationCount);
    }

    private static AudioEngineOptions With(AudioEngineOptions options, string option, int? value) => option switch
    {
        "MaxVoices" => options with { MaxVoices = value!.Value },
        "MaxStreams" => options with { MaxStreams = value!.Value },
        "MaxScopes" => options with { MaxScopes = value!.Value },
        "SampleRate" => options with { SampleRate = value },
        "DeviceBufferFrames" => options with { DeviceBufferFrames = value },
        "CommandCapacity" => options with { CommandCapacity = value!.Value },
        _ => throw new ArgumentOutOfRangeException(nameof(option), option, "No such option."),
    };

    private AudioEngineOptions Options() => new() { Logger = _logger, Allocator = _tracking };
}
