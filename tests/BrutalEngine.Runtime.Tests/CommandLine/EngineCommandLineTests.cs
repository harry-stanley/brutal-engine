using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Internal.CommandLine;
using BrutalEngine.Runtime.Tests.Lifecycle;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.CommandLine;

public sealed class EngineCommandLineTests
{
    // A fully qualified path on the OS the test runs on.
    private static string FullPath => OperatingSystem.IsWindows() ? @"C:\Games\Rocket\vulkan-1.dll" : "/opt/rocket/libvulkan.so.1";

    // The usage text as it was before --project was added, copied by hand: runs without the flag print exactly this.
    private const string TodaysUsageText =
        "Engine options (each at most once):\n"
        + "  --headless               render without a window on the desktop\n"
        + "  --no-graphics            run with no window, no GPU device and no splash\n"
        + "  --frames <n>             exit after n frames, 1 to 2147483647\n"
        + "  --size <w>x<h>           the window's content size, each side 1 to 16384\n"
        + "  --gpu <selection>        the GPU: auto, index:<n>, name:<text> or type:<other|discrete|integrated|virtual|cpu>\n"
        + "  --validation             turn on the graphics API's validation\n"
        + "  --vulkan-loader <path>   the Vulkan loader to load, a fully qualified path\n"
        + "  --log-level <level>      the lowest level logged: trace, debug, information, warning, error or critical\n"
        + "  --user-data <dir>        the per-user data directory, a fully qualified path";

    public static TheoryData<string> OptionRows() =>
    [
        "--headless", "--no-graphics", "--frames 1", "--frames 2147483647", "--size 1x1", "--size 16384x16384",
        "--size 1920x1080", "--gpu auto", "--gpu index:0", "--gpu name:RTX 2070 SUPER", "--gpu type:discrete",
        "--validation", "--vulkan-loader", "--log-level trace", "--log-level debug", "--log-level information",
        "--log-level warning", "--log-level error", "--log-level critical", "--user-data",
    ];

    [Theory]
    [MemberData(nameof(OptionRows))]
    public void EachOption_Applies(string row)
    {
        string[] parts = row.Split(' ', 2);
        string[] args = parts.Length == 1 ? [parts[0]] : [parts[0], parts[1]];
        if (row is "--vulkan-loader" or "--user-data")
        {
            args = [row, FullPath];
        }

        // Every value the rows set differs from the code's, so a row that applies nothing fails.
        using HostHarness harness = new();
        EngineOptions code = CodeOptions(harness, args) with
        {
            Headless = row == "--no-graphics" ? HeadlessMode.None : HeadlessMode.NoSurface,
        };
        EngineOptions expected = row switch
        {
            "--headless" => code with { Headless = HeadlessMode.Offscreen },
            "--no-graphics" => code with { Headless = HeadlessMode.NoSurface },
            "--frames 1" => code with { FrameLimit = 1 },
            "--frames 2147483647" => code with { FrameLimit = int.MaxValue },
            "--size 1x1" => code with { Window = code.Window with { ContentSize = new WindowSize(1, 1) } },
            "--size 16384x16384" => code with { Window = code.Window with { ContentSize = new WindowSize(16384, 16384) } },
            "--size 1920x1080" => code with { Window = code.Window with { ContentSize = new WindowSize(1920, 1080) } },
            "--gpu auto" => code with { Graphics = code.Graphics with { Adapter = AdapterSelection.Auto } },
            "--gpu index:0" => code with { Graphics = code.Graphics with { Adapter = AdapterSelection.ByIndex(0) } },
            "--gpu name:RTX 2070 SUPER" => code with { Graphics = code.Graphics with { Adapter = AdapterSelection.ByName("RTX 2070 SUPER") } },
            "--gpu type:discrete" => code with { Graphics = code.Graphics with { Adapter = AdapterSelection.ByType(AdapterType.Discrete) } },
            "--validation" => code with { Graphics = code.Graphics with { Validation = true } },
            "--vulkan-loader" => code with { Graphics = code.Graphics with { VulkanLoaderPath = FullPath } },
            "--user-data" => code with { UserDataDirectory = FullPath },
            _ => code,
        };
        LogLevel? expectedLevel = row switch
        {
            "--log-level trace" => LogLevel.Trace,
            "--log-level debug" => LogLevel.Debug,
            "--log-level information" => LogLevel.Information,
            "--log-level warning" => LogLevel.Warning,
            "--log-level error" => LogLevel.Error,
            "--log-level critical" => LogLevel.Critical,
            _ => null,
        };

        Assert.True(EngineCommandLine.TryParse(code, out EngineCommandLine? parsed, out CommandLineError? error), error?.Message);
        Assert.Equal(expected, parsed.Options);
        Assert.Equal(expectedLevel, parsed.LogLevel);

        // Through the host: the run uses the applied options and gives its logger the level. --headless runs the graphics
        // steps, which this harness's platform has no window for (Headless_ReachesThePlatformAsOffscreen).
        if (row != "--headless")
        {
            (HostRunResult result, EngineOptions? seen, LogLevel? minimum, string printed) = RunHost(harness, code);
            Assert.Equal(HostExitCode.Success, result.ExitCode);
            Assert.Equal(expected, seen);
            Assert.Equal(expectedLevel ?? LogLevel.Information, minimum);
            Assert.Empty(printed);
        }
    }

    [Fact]
    public void Absent_KeepsCodeValues()
    {
        using HostHarness harness = new();
        EngineOptions code = CodeOptions(harness, []);

        Assert.True(EngineCommandLine.TryParse(code, out EngineCommandLine? parsed, out _));

        // The code's own record, unchanged, and no level: the logger keeps its default.
        Assert.Same(code, parsed.Options);
        Assert.Null(parsed.LogLevel);
        (HostRunResult result, EngineOptions? seen, LogLevel? minimum, string printed) = RunHost(harness, code);
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Same(code, seen);
        Assert.Equal(LogLevel.Information, minimum);
        Assert.Empty(printed);
    }

    public static TheoryData<string[], string, string> BadInputRows()
    {
        const string Frames = "expected a whole number from 1 to 2147483647.";
        const string Size = "expected <width>x<height>, each side a whole number from 1 to 16384.";
        const string Gpu = "expected auto, index:<n>, name:<text> or type:<other|discrete|integrated|virtual|cpu>.";
        const string Level = "expected one of trace, debug, information, warning, error, critical.";
        const string Path = "expected a fully qualified path.";
        TheoryData<string[], string, string> rows = new()
        {
            // Unknown options, case variants of names included.
            { ["--bogus"], "Unknown option '--bogus'.", string.Empty },
            { ["--Frames", "5"], "Unknown option '--Frames'.", string.Empty },
            { ["--HEADLESS"], "Unknown option '--HEADLESS'.", string.Empty },
            { ["headless"], "Unknown option 'headless'.", string.Empty },
            { [string.Empty], "Unknown option ''.", string.Empty },
            { ["--frames=5"], "Unknown option '--frames=5'.", string.Empty },
            { ["--validation", "extra"], "Unknown option 'extra'.", string.Empty },

            // Repeats, with the same value too.
            { ["--validation", "--validation"], "Option '--validation' appears more than once.", string.Empty },
            { ["--frames", "5", "--frames", "6"], "Option '--frames' appears more than once.", string.Empty },
            { ["--log-level", "debug", "--log-level", "debug"], "Option '--log-level' appears more than once.", string.Empty },
            { ["--no-graphics", "--no-graphics"], "Option '--no-graphics' appears more than once.", string.Empty },

            // Missing values.
            { ["--frames"], "Option '--frames' needs a value.", string.Empty },
            { ["--validation", "--user-data"], "Option '--user-data' needs a value.", string.Empty },

            // Numbers out of range or malformed.
            { ["--frames", "0"], "Option '--frames' got '0': ", Frames },
            { ["--frames", "-1"], "Option '--frames' got '-1': ", Frames },
            { ["--frames", "2147483648"], "Option '--frames' got '2147483648': ", Frames },
            { ["--frames", "+5"], "Option '--frames' got '+5': ", Frames },
            { ["--frames", " 5"], "Option '--frames' got ' 5': ", Frames },
            { ["--frames", "abc"], "Option '--frames' got 'abc': ", Frames },

            // Control characters are shown as '?', one per character, so the error stays one line and no escape
            // sequence reaches the terminal: line feed, carriage return, CR LF, ESC and the C1 NEL (U+0085).
            { ["--frames", "1\n2"], "Option '--frames' got '1?2': ", Frames },
            { ["--frames", "1\r2"], "Option '--frames' got '1?2': ", Frames },
            { ["--frames", "1\r\n2"], "Option '--frames' got '1??2': ", Frames },
            { ["--frames", "\u001b[2J"], "Option '--frames' got '?[2J': ", Frames },
            { ["--frames", "1\u00852"], "Option '--frames' got '1?2': ", Frames },

            // The Unicode line and paragraph separators, which some editors and log viewers break lines on.
            { ["--frames", "1\u20282"], "Option '--frames' got '1?2': ", Frames },
            { ["--frames", "1\u20292"], "Option '--frames' got '1?2': ", Frames },

            // A value that looks like an option is still the value: a bad value, not a missing one.
            { ["--frames", "--validation"], "Option '--frames' got '--validation': ", Frames },

            // Malformed sizes.
            { ["--size", "0x720"], "Option '--size' got '0x720': ", Size },
            { ["--size", "1280x0"], "Option '--size' got '1280x0': ", Size },
            { ["--size", "16385x720"], "Option '--size' got '16385x720': ", Size },
            { ["--size", "1280x16385"], "Option '--size' got '1280x16385': ", Size },
            { ["--size", "1280X720"], "Option '--size' got '1280X720': ", Size },
            { ["--size", "1280x"], "Option '--size' got '1280x': ", Size },
            { ["--size", "x720"], "Option '--size' got 'x720': ", Size },
            { ["--size", "1280"], "Option '--size' got '1280': ", Size },
            { ["--size", "1280x720x2"], "Option '--size' got '1280x720x2': ", Size },
            { ["--size", "-1x720"], "Option '--size' got '-1x720': ", Size },

            // Adapter selections TryParse rejects.
            { ["--gpu", "Auto"], "Option '--gpu' got 'Auto': ", Gpu },
            { ["--gpu", "type:Discrete"], "Option '--gpu' got 'type:Discrete': ", Gpu },
            { ["--gpu", "index:-1"], "Option '--gpu' got 'index:-1': ", Gpu },
            { ["--gpu", string.Empty], "Option '--gpu' got '': ", Gpu },

            // Log levels: case variants, a level not listed, numbers.
            { ["--log-level", "Information"], "Option '--log-level' got 'Information': ", Level },
            { ["--log-level", "DEBUG"], "Option '--log-level' got 'DEBUG': ", Level },
            { ["--log-level", "none"], "Option '--log-level' got 'none': ", Level },
            { ["--log-level", "2"], "Option '--log-level' got '2': ", Level },
            { ["--log-level", string.Empty], "Option '--log-level' got '': ", Level },

            // Paths that aren't fully qualified; C:x and \x are rooted on Windows but not fully qualified.
            { ["--vulkan-loader", "libvulkan.so.1"], "Option '--vulkan-loader' got 'libvulkan.so.1': ", Path },
            { ["--vulkan-loader", @"C:vulkan-1.dll"], @"Option '--vulkan-loader' got 'C:vulkan-1.dll': ", Path },
            { ["--vulkan-loader", @"\vulkan-1.dll"], @"Option '--vulkan-loader' got '\vulkan-1.dll': ", Path },
            { ["--user-data", "saves"], "Option '--user-data' got 'saves': ", Path },
            { ["--user-data", string.Empty], "Option '--user-data' got '': ", Path },
            { ["--user-data", @"C:saves"], @"Option '--user-data' got 'C:saves': ", Path },
            { ["--user-data", @"\saves"], @"Option '--user-data' got '\saves': ", Path },
        };

        // On Windows a path from the current drive's root isn't fully qualified either; on Linux it is.
        if (OperatingSystem.IsWindows())
        {
            rows.Add(["--user-data", "/saves"], "Option '--user-data' got '/saves': ", Path);
            rows.Add(["--vulkan-loader", "/vulkan-1.dll"], "Option '--vulkan-loader' got '/vulkan-1.dll': ", Path);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(BadInputRows))]
    public void BadInput_Exit64(string[] args, string message, string expected)
    {
        using HostHarness harness = new();

        // A valid option first, so the error must come from the argument the row names.
        string[] withValid = ["--validation", .. args];
        if (args.Length > 0 && args[0] == "--validation")
        {
            withValid = args;
        }

        (HostRunResult result, _, _, string printed) = RunHost(harness, CodeOptions(harness, withValid));

        AssertUsageError(result, printed, message + expected);
    }

    public static TheoryData<string, bool> NothingStartsRows()
    {
        TheoryData<string, bool> rows = [];
        foreach (string row in (string[])["unknown", "repeat", "missing value", "bad value", "both modes"])
        {
            rows.Add(row, false);
            rows.Add(row, true);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(NothingStartsRows))]
    public void BadInput_NothingStarts(string row, bool customPlatform)
    {
        using HostHarness harness = new();
        string[] args = row switch
        {
            "unknown" => ["--bogus"],
            "repeat" => ["--frames", "2", "--frames", "2"],
            "missing value" => ["--gpu"],
            "bad value" => ["--size", "0x0"],
            _ => ["--no-graphics", "--headless"],
        };
        EngineOptions options = CodeOptions(harness, args);
        if (!customPlatform)
        {
            options = options with { Backends = new HostBackends() };
        }

        int liveSdlRuns = 0;
        int sdlCreates = 0;
        StringWriter error = new();

        HostRunResult result = GameHost.Execute(
            new ProbeGame(harness), options, ref liveSdlRuns, _ => HostHarness.Error("SDL " + ++sdlCreates), error);

        // Exit 64, and no platform of either kind was created, no game callback ran and the live-run count is untouched.
        Assert.Equal(HostExitCode.Usage, result.ExitCode);
        Assert.Empty(harness.Journal);
        Assert.Equal((0, 0), (sdlCreates, liveSdlRuns));
        Assert.Equal(0, result.FramesRun);
        Assert.Empty(result.Degradations);
    }

    [Theory]
    [InlineData("--headless", "--no-graphics")]
    [InlineData("--no-graphics", "--headless")]
    public void HeadlessAndNoGraphics_Exit64(string first, string second)
    {
        using HostHarness harness = new();

        (HostRunResult result, _, _, string printed) = RunHost(harness, CodeOptions(harness, [first, "--frames", "3", second]));

        AssertUsageError(result, printed, $"Option '{second}' can't be combined with '{first}': they choose different headless modes.");
    }

    [Fact]
    public void UsageText_ListsEveryOption()
    {
        // Each option once, with its value, from the note's table (docs/design/runtime.md section 1).
        string[] options =
        [
            "--headless", "--no-graphics", "--frames <n>", "--size <w>x<h>", "--gpu <selection>", "--validation",
            "--vulkan-loader <path>", "--log-level <level>", "--user-data <dir>",
        ];
        string[] values = ["2", "1x1", "auto", FullPath, "debug", FullPath];
        int valueIndex = 0;
        foreach (string option in options)
        {
            string name = option.Split(' ')[0];
            Assert.Contains("  " + option + " ", UsageText.Text, StringComparison.Ordinal);
            Assert.Equal(1, Count(UsageText.Text, "  " + name + " "));

            // The parser knows every option the text lists.
            string[] args = option.Contains(' ', StringComparison.Ordinal) ? [name, values[valueIndex++]] : [name];
            EngineOptions code = new() { Organization = "BrutalEngine", Application = "CommandLineTests", CommandLine = args };
            Assert.True(EngineCommandLine.TryParse(code, out _, out CommandLineError? error), error?.Message);
        }

        Assert.Contains("trace, debug, information, warning, error or critical", UsageText.Text, StringComparison.Ordinal);
        Assert.Contains("auto, index:<n>, name:<text> or type:<other|discrete|integrated|virtual|cpu>", UsageText.Text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', UsageText.Text);
        Assert.False(UsageText.Text.EndsWith('\n'));
    }

    [Fact]
    public void Usage_WithProjectFlag_ListsProject()
    {
        using HostHarness harness = new();

        (HostRunResult result, string printed) = RunUsageError(harness, listProjectOption: true);

        // The usage text gains one line for --project, after every engine option, which keeps its line unchanged.
        const string ProjectLine = "  --project <dir>          the game project's folder, a fully qualified path";
        Assert.Equal(TodaysUsageText + "\n" + ProjectLine, UsageText.WithProject);
        Assert.Equal(1, Count(UsageText.WithProject, "  --project "));
        Assert.Equal(
            "Unknown option '--bogus'." + Environment.NewLine + UsageText.WithProject + Environment.NewLine,
            printed);
        Assert.Equal(HostExitCode.Usage, result.ExitCode);
        Assert.Equal(HostStep.Configure, result.Failure?.Step);
        Assert.Empty(harness.Journal);
    }

    [Fact]
    public void Usage_WithoutFlag_Unchanged()
    {
        using HostHarness harness = new();

        (HostRunResult result, string printed) = RunUsageError(harness, listProjectOption: false);

        // Byte for byte the text before --project existed, through the flag's overload and through the overload the
        // public Execute forwards to (which has no flag).
        Assert.Equal(TodaysUsageText, UsageText.Text);
        string expected = "Unknown option '--bogus'." + Environment.NewLine + TodaysUsageText + Environment.NewLine;
        Assert.Equal(expected, printed);
        Assert.Equal(HostExitCode.Usage, result.ExitCode);

        int liveSdlRuns = 0;
        StringWriter error = new();
        HostRunResult viaDefault = GameHost.Execute(
            new ProbeGame(harness), CodeOptions(harness, ["--bogus"]), ref liveSdlRuns, _ => HostHarness.Error("SDL"), error);
        Assert.Equal(HostExitCode.Usage, viaDefault.ExitCode);
        Assert.Equal(expected, error.ToString());
        Assert.DoesNotContain("--project", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Headless_ReachesThePlatformAsOffscreen()
    {
        using HostHarness harness = new() { PlatformFailure = HostHarness.Error("platform") };
        EngineOptions code = CodeOptions(harness, ["--headless"]);
        code = code with { Backends = code.Backends with { Graphics = new FakeGraphicsBackend(new FakeBackendScript()) } };
        StringWriter error = new();
        int liveSdlRuns = 0;

        // A valid --headless is applied before start-up, and the host accepts Offscreen: the platform is asked for it.
        HostRunResult result = GameHost.Execute(new ProbeGame(harness), code, ref liveSdlRuns, _ => HostHarness.Error("SDL"), error);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.Platform, result.Failure?.Step);
        Assert.Equal(HeadlessMode.Offscreen, harness.PlatformOptions?.Headless);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void InvalidOptions_ThrowBeforeTheCommandLine()
    {
        using HostHarness harness = new();
        int liveSdlRuns = 0;
        StringWriter error = new();
        EngineOptions options = CodeOptions(harness, ["--bogus"]) with { FrameLimit = 0 };

        // Misuse from code is an exception, checked before a usage error is printed.
        Exception? exception = Record.Exception(() => GameHost.Execute(
            new ProbeGame(harness), options, ref liveSdlRuns, _ => HostHarness.Error("SDL"), error));

        Assert.IsType<ArgumentOutOfRangeException>(exception);
        Assert.Empty(error.ToString());
        Assert.Empty(harness.Journal);
    }

    [Theory]
    [InlineData("trace")]
    [InlineData("debug")]
    [InlineData("warning")]
    [InlineData("error")]
    [InlineData("critical")]
    public void DefaultPlatform_AppliesTheCommandLine(string level)
    {
        // The default-platform branch (HostBackends.CreatePlatform null), with the harness's working platform standing
        // in for SDL 3: the path a shipped game takes.
        using HostHarness harness = new();
        Func<PlatformOptions, Result<IPlatform>> stand = harness.Options().Backends.CreatePlatform!;
        EngineOptions code = CodeOptions(harness, ["--log-level", level, "--frames", "3"]) with { Backends = new HostBackends() };
        EngineOptions? seen = null;
        LogLevel? minimum = null;
        int liveSdlRuns = 0;
        int liveDuringRun = -1;
        ProbeGame game = new(harness)
        {
            OnInitialize = context =>
            {
                seen = context.Options;
                minimum = MinimumLevel(context.Logger);
                liveDuringRun = liveSdlRuns;
            },
        };
        StringWriter error = new();

        HostRunResult result = GameHost.Execute(game, code, ref liveSdlRuns, stand, error);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(code with { FrameLimit = 3 }, seen);
        Assert.Equal(Enum.Parse<LogLevel>(level, ignoreCase: true), minimum);
        Assert.Equal((1, 0), (liveDuringRun, liveSdlRuns));
        Assert.Empty(error.ToString());
    }

    // The harness's options with a value for every engine option that differs from what each row sets.
    private static EngineOptions CodeOptions(HostHarness harness, string[] commandLine) => harness.Options(o => o with
    {
        CommandLine = commandLine,
        FrameLimit = 5,
        Window = new WindowOptions { ContentSize = new WindowSize(800, 600) },
        Graphics = new GraphicsSettings { Adapter = AdapterSelection.ByIndex(1), Validation = false },
    });

    // Runs the host on the harness's platform with standard error captured; returns the result, the options the game saw,
    // the lowest level the host's logger had enabled for a new category, and what was printed.
    private static (HostRunResult Result, EngineOptions? Seen, LogLevel? Minimum, string Printed) RunHost(HostHarness harness, EngineOptions options)
    {
        EngineOptions? seen = null;
        LogLevel? minimum = null;
        ProbeGame game = new(harness)
        {
            OnInitialize = context =>
            {
                seen = context.Options;
                minimum = MinimumLevel(context.Logger);

                // One frame, whatever --frames asked for.
                context.RequestExit();
            },
        };
        int liveSdlRuns = 0;
        StringWriter error = new();
        HostRunResult result = GameHost.Execute(game, options, ref liveSdlRuns, _ => HostHarness.Error("SDL"), error);
        return (result, seen, minimum, error.ToString());
    }

    // A usage error (an unknown option) through the internal overload that takes the --project flag; returns the result
    // and what was printed.
    private static (HostRunResult Result, string Printed) RunUsageError(HostHarness harness, bool listProjectOption)
    {
        int liveSdlRuns = 0;
        StringWriter error = new();
        HostRunResult result = GameHost.Execute(
            new ProbeGame(harness),
            CodeOptions(harness, ["--bogus"]),
            ref liveSdlRuns,
            (_, _) => HostHarness.Error("SDL"),
            HostRun.CreateVulkanBackend,
            error,
            listProjectOption);
        return (result, error.ToString());
    }

    // The lowest level the logger has enabled for a new category, or null when none is.
    private static LogLevel? MinimumLevel(Logger logger)
    {
        LogCategory category = logger.CreateCategory("CommandLineProbe");
        LogLevel? minimum = null;

        // LogLevel is a byte, so count with an int: a decrement past Trace would wrap.
        for (int level = (int)LogLevel.Critical; level >= (int)LogLevel.Trace; level--)
        {
            if (logger.IsEnabled(category, (LogLevel)level))
            {
                minimum = (LogLevel)level;
            }
        }

        return minimum;
    }

    // Exit 64 at Configure, nothing started, and exactly the error line and the usage text on standard error.
    private static void AssertUsageError(HostRunResult result, string printed, string line)
    {
        Assert.Equal(HostExitCode.Usage, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal(HostStep.Configure, failure.Step);
        Assert.Equal(ErrorKind.InvalidData, failure.Error.Kind);
        Assert.Equal(line, failure.Error.Message);
        Assert.Equal(line + Environment.NewLine + UsageText.Text + Environment.NewLine, printed);
        foreach (char c in line)
        {
            Assert.False(char.IsControl(c) || c is '\u2028' or '\u2029', $"The error line has the line-breaking character U+{(int)c:X4}.");
        }
    }

    private static int Count(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
