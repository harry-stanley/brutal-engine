using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Internal;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Options;

public sealed class OptionsValidatorTests
{
    private static EngineOptions Base { get; } = new() { Organization = "Acme", Application = "Rocket" };

    /// <summary>Where a row's value breaks its rule: everywhere, or only on one OS (and passes on the other).</summary>
    private enum InvalidOn
    {
        AllOperatingSystems,
        WindowsOnly,
        UnixOnly,
    }

    [Theory]
    [MemberData(nameof(InvalidCaseNames))]
    public void Invalid_Throws(string caseName)
    {
        InvalidCase row = InvalidCases().Single(c => c.Name == caseName);
        bool invalidHere = row.On switch
        {
            InvalidOn.WindowsOnly => OperatingSystem.IsWindows(),
            InvalidOn.UnixOnly => !OperatingSystem.IsWindows(),
            _ => true,
        };

        if (!invalidHere)
        {
            // An OS-specific path row: on the other OS the same value is fully qualified, so it must pass. Both OSes
            // run every row.
            OptionsValidator.Validate(row.Options);
            return;
        }

        var exception = (ArgumentException)Assert.Throws(row.Exception, () => OptionsValidator.Validate(row.Options));
        Assert.Contains(row.Property, exception.Message, StringComparison.Ordinal);
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [MemberData(nameof(ValidCaseNames))]
    public void Valid_Passes(string caseName)
    {
        EngineOptions options = ValidCases().Single(c => c.Name == caseName).Options;

        OptionsValidator.Validate(options);
    }

    [Fact]
    public void NullOptions_ThrowsArgumentNull()
    {
        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => OptionsValidator.Validate(null!));
        Assert.Equal("options", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void NullCommandLineEntry_MessageNamesItsIndex(int index)
    {
        string?[] arguments = ["--frames", "3", "--headless"];
        arguments[index] = null;

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => OptionsValidator.Validate(Base with { CommandLine = arguments! }));
        Assert.Contains($"EngineOptions.CommandLine[{index}]", exception.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string> InvalidCaseNames() => [.. InvalidCases().Select(c => c.Name)];

    public static TheoryData<string> ValidCaseNames() => [.. ValidCases().Select(c => c.Name)];

    private static IEnumerable<InvalidCase> InvalidCases()
    {
        Type argument = typeof(ArgumentException);
        Type range = typeof(ArgumentOutOfRangeException);

        // Names: [A-Za-z0-9 ._-]{1,64}, as PlatformOptions. Null, empty and whitespace other than a space are
        // separate rows; a space is one of the allowed characters (see Valid_Passes).
        (string Name, string? Value)[] badNames =
        [
            ("null", null), ("empty", ""), ("tab", "\t"), ("newline", "\n"), ("65 characters", new string('a', 65)),
            ("slash", "a/b"), ("colon", "a:b"), ("non-ASCII letter", "Caf\u00e9"), ("non-ASCII digit", "\u0661"),
        ];
        foreach ((string label, string? value) in badNames)
        {
            yield return new($"Organization {label}", Base with { Organization = value! }, argument, "EngineOptions.Organization");
            yield return new($"Application {label}", Base with { Application = value! }, argument, "EngineOptions.Application");
        }

        yield return new("CommandLine null", Base with { CommandLine = null! }, argument, "EngineOptions.CommandLine");
        yield return new("CommandLine null first entry", Base with { CommandLine = [null!, "--headless"] }, argument, "EngineOptions.CommandLine[0]");
        yield return new("CommandLine null middle entry", Base with { CommandLine = ["--frames", null!, "3"] }, argument, "EngineOptions.CommandLine[1]");
        yield return new("CommandLine null last entry", Base with { CommandLine = ["--headless", null!] }, argument, "EngineOptions.CommandLine[1]");

        foreach (int frames in (int[])[0, -1, int.MinValue])
        {
            yield return new($"FrameLimit {frames}", Base with { FrameLimit = frames }, range, "EngineOptions.FrameLimit");
        }

        // Path.IsPathFullyQualified: "\x" (rooted at the current drive) and "C:x" (relative to C:'s current
        // directory) are rooted but not fully qualified on Windows, and relative on Unix, so they fail on both.
        // "C:\x" is fully qualified only on Windows and "/srv/x" only on Unix: each row passes on the other OS.
        (string Label, string Value, InvalidOn On)[] badPaths =
        [
            ("empty", "", InvalidOn.AllOperatingSystems),
            ("relative", "data", InvalidOn.AllOperatingSystems),
            ("relative with a separator", "data/saves", InvalidOn.AllOperatingSystems),
            ("dot-relative", "./data", InvalidOn.AllOperatingSystems),
            ("parent-relative", "../data", InvalidOn.AllOperatingSystems),
            ("current-drive rooted", @"\data", InvalidOn.AllOperatingSystems),
            ("drive-relative", "C:data", InvalidOn.AllOperatingSystems),
            ("Windows drive path", @"C:\data", InvalidOn.UnixOnly),
            ("Unix absolute path", "/srv/data", InvalidOn.WindowsOnly),
        ];
        foreach ((string label, string value, InvalidOn on) in badPaths)
        {
            yield return new($"UserDataDirectory {label}", Base with { UserDataDirectory = value }, argument, "EngineOptions.UserDataDirectory", on);
            yield return new($"ContentDirectory {label}", Base with { ContentDirectory = value }, argument, "EngineOptions.ContentDirectory", on);
            yield return new(
                $"VulkanLoaderPath {label}",
                Base with { Graphics = new GraphicsSettings { VulkanLoaderPath = value } },
                argument,
                "EngineOptions.Graphics.VulkanLoaderPath",
                on);
        }

        foreach (int frames in (int[])[0, 4, -1, int.MinValue, int.MaxValue])
        {
            yield return new(
                $"FramesInFlight {frames}", Base with { Graphics = new GraphicsSettings { FramesInFlight = frames } }, range, "EngineOptions.Graphics.FramesInFlight");
        }

        // GraphicsFeatures is a long: the first bit past the last member, a high bit beside a member, and the sign bit.
        foreach (long flags in (long[])[1L << 4, (1L << 40) | (long)GraphicsFeatures.SamplerAnisotropy, long.MinValue])
        {
            yield return new(
                $"OptionalFeatures {flags}",
                Base with { Graphics = new GraphicsSettings { OptionalFeatures = (GraphicsFeatures)flags } },
                range,
                "EngineOptions.Graphics.OptionalFeatures");
        }

        // PresentMode is an int: the first value past the last member, a negative value, and both extremes.
        foreach (int mode in (int[])[4, -1, int.MinValue, int.MaxValue])
        {
            yield return new(
                $"PresentMode {mode}", Base with { Graphics = new GraphicsSettings { PresentMode = (PresentMode)mode } }, range, "EngineOptions.Graphics.PresentMode");
        }

        yield return new("Window null", Base with { Window = null! }, argument, "EngineOptions.Window");
        yield return new("Graphics null", Base with { Graphics = null! }, argument, "EngineOptions.Graphics");
        yield return new("Loop null", Base with { Loop = null! }, argument, "EngineOptions.Loop");
        yield return new("World null", Base with { World = null! }, argument, "EngineOptions.World");
        yield return new("Backends null", Base with { Backends = null! }, argument, "EngineOptions.Backends");
        yield return new("Logging null", Base with { Logging = null! }, argument, "EngineOptions.Logging");

        // LoggingOptions: a defined level (LogLevel is a byte: 7 is past None), a memory tail of at least 1 entry and
        // 64 bytes, and a sink list with no null entry.
        foreach (int level in (int[])[7, 255])
        {
            yield return new(
                $"Logging level {level}", Base with { Logging = new LoggingOptions { MinimumLevel = (LogLevel)level } }, range, "EngineOptions.Logging.MinimumLevel");
        }

        foreach (int entries in (int[])[0, -1, int.MinValue])
        {
            yield return new(
                $"Logging tail entries {entries}",
                Base with { Logging = new LoggingOptions { MemoryTailEntries = entries } },
                range,
                "EngineOptions.Logging.MemoryTailEntries");
        }

        foreach (int bytes in (int[])[63, 0, -1, int.MinValue])
        {
            yield return new(
                $"Logging tail bytes {bytes}", Base with { Logging = new LoggingOptions { MemoryTailBytes = bytes } }, range, "EngineOptions.Logging.MemoryTailBytes");
        }

        ILogSink sink = new MemoryLogSink(1, 64);
        yield return new("Logging sinks null", Base with { Logging = new LoggingOptions { AdditionalSinks = null! } }, argument, "EngineOptions.Logging.AdditionalSinks");
        yield return new(
            "Logging sinks null first entry", Base with { Logging = new LoggingOptions { AdditionalSinks = [null!, sink] } }, argument, "EngineOptions.Logging.AdditionalSinks[0]");
        yield return new(
            "Logging sinks null last entry", Base with { Logging = new LoggingOptions { AdditionalSinks = [sink, null!] } }, argument, "EngineOptions.Logging.AdditionalSinks[1]");

        // The clock's rules (FixedStepClock's constructor), whose messages name the FrameLoopOptions property.
        yield return new("Loop rate 0", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 0 } }, range, "FrameLoopOptions.FixedUpdateRate");
        yield return new("Loop rate -1", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = -1 } }, range, "FrameLoopOptions.FixedUpdateRate");
        yield return new(
            "Loop rate 1001", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 1001, MaxFrameDelta = TimeSpan.FromSeconds(1) } }, range, "FrameLoopOptions.FixedUpdateRate");
        yield return new(
            "Loop max delta over 1 s",
            Base with { Loop = new FrameLoopOptions { MaxFrameDelta = TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1) } },
            range,
            "FrameLoopOptions.MaxFrameDelta");
        yield return new("Loop max delta zero", Base with { Loop = new FrameLoopOptions { MaxFrameDelta = TimeSpan.Zero } }, range, "FrameLoopOptions.MaxFrameDelta");
        yield return new(
            "Loop max delta negative", Base with { Loop = new FrameLoopOptions { MaxFrameDelta = TimeSpan.FromMilliseconds(-1) } }, range, "FrameLoopOptions.MaxFrameDelta");

        // One 60 Hz step is 166,666.67 ticks of 100 ns: 166,666 ticks are short of a step (166,667 pass, below).
        yield return new(
            "Loop max delta just under one step",
            Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 60, MaxFrameDelta = TimeSpan.FromTicks(166_666) } },
            range,
            "FrameLoopOptions.MaxFrameDelta");
    }

    private static IEnumerable<ValidCase> ValidCases()
    {
        yield return new("defaults", Base);
        yield return new("64-character names", Base with { Organization = new string('O', 64), Application = new string('9', 64) });
        yield return new("1-character names", Base with { Organization = "a", Application = "Z" });
        yield return new("every allowed character", Base with { Organization = "AZaz09 ._-", Application = "Rocket League-2_v1.0" });
        yield return new("a space-only name", Base with { Organization = " ", Application = "  " });
        yield return new("empty command line", Base with { CommandLine = [] });
        yield return new("command line with an empty argument", Base with { CommandLine = ["--frames", "3", ""] });
        yield return new("FrameLimit 1", Base with { FrameLimit = 1 });
        yield return new("FrameLimit int.MaxValue", Base with { FrameLimit = int.MaxValue });

        string temp = Path.GetTempPath();
        string nested = Path.Combine(temp, "BrutalEngine", "data");
        yield return new("temporary directories", Base with { UserDataDirectory = temp, ContentDirectory = nested });
        yield return new(
            "loader path in the temporary directory", Base with { Graphics = new GraphicsSettings { VulkanLoaderPath = Path.Combine(temp, "libvulkan.so.1") } });
        if (OperatingSystem.IsWindows())
        {
            yield return new("UNC directories", Base with { UserDataDirectory = @"\\server\share\saves", ContentDirectory = @"\\?\C:\Games\Rocket" });
        }

        foreach (int frames in (int[])[1, 2, 3])
        {
            yield return new($"FramesInFlight {frames}", Base with { Graphics = new GraphicsSettings { FramesInFlight = frames } });
        }

        // The last member alone, and every member together, read from the enum at test time: a member added to
        // GraphicsFeatures but not to the validator's mask (which mirrors GraphicsDeviceOptions') fails here.
        yield return new("OptionalFeatures last member", Base with { Graphics = new GraphicsSettings { OptionalFeatures = GraphicsFeatures.TextureCompressionAstc } });
        GraphicsFeatures every = Enum.GetValues<GraphicsFeatures>().Aggregate(GraphicsFeatures.None, (all, feature) => all | feature);
        yield return new("OptionalFeatures every member", Base with { Graphics = new GraphicsSettings { OptionalFeatures = every } });

        // Every member, read from the enum at test time: a member added to PresentMode but not to the validator's
        // range fails here.
        foreach (PresentMode mode in Enum.GetValues<PresentMode>())
        {
            yield return new($"PresentMode {mode}", Base with { Graphics = new GraphicsSettings { PresentMode = mode } });
        }

        foreach (LogLevel level in Enum.GetValues<LogLevel>())
        {
            yield return new($"Logging level {level}", Base with { Logging = new LoggingOptions { MinimumLevel = level } });
        }

        yield return new("Logging smallest tail", Base with { Logging = new LoggingOptions { MemoryTailEntries = 1, MemoryTailBytes = 64 } });
        yield return new(
            "Logging everything off with a sink",
            Base with { Logging = new LoggingOptions { Console = false, File = false, AdditionalSinks = [new MemoryLogSink(1, 64)] } });

        yield return new("Loop rate 1 with a 1 s max delta", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 1, MaxFrameDelta = TimeSpan.FromSeconds(1) } });
        yield return new(
            "Loop rate 1000 with a 1 ms max delta", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 1000, MaxFrameDelta = TimeSpan.FromMilliseconds(1) } });
        yield return new(
            "Loop max delta exactly one step", Base with { Loop = new FrameLoopOptions { FixedUpdateRate = 60, MaxFrameDelta = TimeSpan.FromTicks(166_667) } });

        yield return new(
            "every optional member set",
            Base with
            {
                ApplicationVersion = "1.2.3",
                FrameLimit = 10,
                LeakCheck = false,
                Graphics = new GraphicsSettings { Validation = true, FramesInFlight = 3 },
            });
    }

    private sealed record InvalidCase(string Name, EngineOptions Options, Type Exception, string Property, InvalidOn On = InvalidOn.AllOperatingSystems);

    private sealed record ValidCase(string Name, EngineOptions Options);
}
