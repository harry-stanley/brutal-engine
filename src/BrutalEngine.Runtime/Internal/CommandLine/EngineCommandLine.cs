using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Internal.CommandLine;

/// <summary>
/// The engine's command-line options, parsed from <see cref="EngineOptions.CommandLine"/> and applied over the options
/// from code (docs/design/runtime.md section 1, "Command line"). The host parses at <see cref="HostStep.Configure"/>,
/// after the options are checked and before anything starts.
/// </summary>
/// <remarks>
/// <para>
/// <b>Options.</b> <c>--headless</c> (<see cref="EngineOptions.Headless"/> = <see cref="HeadlessMode.Offscreen"/>),
/// <c>--no-graphics</c> (<see cref="HeadlessMode.NoSurface"/>), <c>--frames &lt;n&gt;</c>
/// (<see cref="EngineOptions.FrameLimit"/>, 1 to <see cref="int.MaxValue"/>), <c>--size &lt;w&gt;x&lt;h&gt;</c>
/// (<see cref="WindowOptions.ContentSize"/>, each side 1 to 16384), <c>--gpu &lt;selection&gt;</c>
/// (<see cref="GraphicsSettings.Adapter"/>, as <see cref="AdapterSelection.TryParse"/> reads it), <c>--validation</c>
/// (<see cref="GraphicsSettings.Validation"/> = <see langword="true"/>), <c>--vulkan-loader &lt;path&gt;</c>
/// (<see cref="GraphicsSettings.VulkanLoaderPath"/>), <c>--log-level &lt;level&gt;</c> (<see cref="LogLevel"/>, one of
/// <c>trace</c>, <c>debug</c>, <c>information</c>, <c>warning</c>, <c>error</c>, <c>critical</c>) and
/// <c>--user-data &lt;dir&gt;</c> (<see cref="EngineOptions.UserDataDirectory"/>). Both paths must be fully qualified
/// (<see cref="Path.IsPathFullyQualified(string)"/>). An option that takes a value takes the next argument, whatever
/// it is.
/// </para>
/// <para>
/// <b>Matching.</b> Names and the listed tokens match exactly (ordinal, so <c>--Frames</c> and <c>Information</c> are
/// rejected), never through <see cref="Enum.TryParse{TEnum}(string, out TEnum)"/>. Numbers are ASCII digits with no
/// sign or whitespace. Each option may appear once, and <c>--headless</c> and <c>--no-graphics</c> choose different
/// modes, so they can't be combined. The first argument that breaks a rule is the usage error.
/// </para>
/// <para>
/// An instance is immutable and thread-safe. Parsing allocates (start-up only): a copy of each options record that a
/// present option changes, and the error on failure. It never writes anywhere.
/// </para>
/// </remarks>
internal sealed class EngineCommandLine
{
    // Each option's bit in the set of options seen, so a repeat is found without a collection.
    private const int Headless = 1 << 0;
    private const int NoGraphics = 1 << 1;
    private const int Frames = 1 << 2;
    private const int Size = 1 << 3;
    private const int Gpu = 1 << 4;
    private const int Validation = 1 << 5;
    private const int VulkanLoader = 1 << 6;
    private const int Level = 1 << 7;
    private const int UserData = 1 << 8;
    private const int Flags = Headless | NoGraphics | Validation;

    // The largest side of --size: the platform's content-size limit.
    private const int MaxSizeSide = 16384;

    private EngineCommandLine(EngineOptions options, LogLevel? logLevel)
    {
        Options = options;
        LogLevel = logLevel;
    }

    /// <summary>
    /// The options from code with the command line applied over them: the same instance when the command line changes
    /// nothing.
    /// </summary>
    public EngineOptions Options { get; }

    /// <summary>
    /// The minimum level for the host's logger from <c>--log-level</c>, or <see langword="null"/> when it is absent.
    /// </summary>
    public LogLevel? LogLevel { get; }

    /// <summary>Parses the command line of <paramref name="options"/> and applies it over them.</summary>
    /// <param name="options">The options from code, already validated, whose <see cref="EngineOptions.CommandLine"/> is parsed.</param>
    /// <param name="commandLine">The result when the command line is valid; otherwise <see langword="null"/>.</param>
    /// <param name="error">The usage error when it isn't; otherwise <see langword="null"/>.</param>
    /// <returns>Whether every argument is a valid engine option.</returns>
    public static bool TryParse(
        EngineOptions options,
        [NotNullWhen(true)] out EngineCommandLine? commandLine,
        [NotNullWhen(false)] out CommandLineError? error)
    {
        commandLine = null;
        error = null;
        EngineOptions applied = options;
        LogLevel? level = null;
        int seen = 0;
        IReadOnlyList<string> arguments = options.CommandLine;
        for (int i = 0; i < arguments.Count; i++)
        {
            string name = arguments[i];
            int option = OptionOf(name);
            if (option == 0)
            {
                error = CommandLineError.UnknownOption(name);
                return false;
            }

            if ((seen & option) != 0)
            {
                error = CommandLineError.Repeated(name);
                return false;
            }

            seen |= option;
            if ((seen & (Headless | NoGraphics)) == (Headless | NoGraphics))
            {
                error = CommandLineError.ModeConflict(name, option == Headless ? "--no-graphics" : "--headless");
                return false;
            }

            if ((option & Flags) != 0)
            {
                applied = ApplyFlag(option, applied);
                continue;
            }

            if (i + 1 == arguments.Count)
            {
                error = CommandLineError.MissingValue(name);
                return false;
            }

            string value = arguments[++i];
            if (!TryApplyValue(option, value, ref applied, ref level))
            {
                error = CommandLineError.BadValue(name, value, Expected(option));
                return false;
            }
        }

        commandLine = new EngineCommandLine(applied, level);
        return true;
    }

    // The option a name stands for, or 0. A string switch compares ordinally.
    private static int OptionOf(string name) => name switch
    {
        "--headless" => Headless,
        "--no-graphics" => NoGraphics,
        "--frames" => Frames,
        "--size" => Size,
        "--gpu" => Gpu,
        "--validation" => Validation,
        "--vulkan-loader" => VulkanLoader,
        "--log-level" => Level,
        "--user-data" => UserData,
        _ => 0,
    };

    private static EngineOptions ApplyFlag(int option, EngineOptions options) => option switch
    {
        Headless => options with { Headless = HeadlessMode.Offscreen },
        NoGraphics => options with { Headless = HeadlessMode.NoSurface },
        _ => options with { Graphics = options.Graphics with { Validation = true } },
    };

    // Applies an option's value; false when the value breaks the option's rule.
    private static bool TryApplyValue(int option, string value, ref EngineOptions options, ref LogLevel? level)
    {
        switch (option)
        {
            case Frames when TryParseCount(value, int.MaxValue, out int frames):
                options = options with { FrameLimit = frames };
                return true;
            case Size when TryParseSize(value, out WindowSize size):
                options = options with { Window = options.Window with { ContentSize = size } };
                return true;
            case Gpu when AdapterSelection.TryParse(value, out AdapterSelection adapter):
                options = options with { Graphics = options.Graphics with { Adapter = adapter } };
                return true;
            case VulkanLoader when Path.IsPathFullyQualified(value):
                options = options with { Graphics = options.Graphics with { VulkanLoaderPath = value } };
                return true;
            case Level when TryParseLevel(value, out LogLevel parsed):
                level = parsed;
                return true;
            case UserData when Path.IsPathFullyQualified(value):
                options = options with { UserDataDirectory = value };
                return true;
            default:
                return false;
        }
    }

    // What an option's value must be, for the error message.
    private static string Expected(int option) => option switch
    {
        Frames => "a whole number from 1 to 2147483647",
        Size => "<width>x<height>, each side a whole number from 1 to 16384",
        Gpu => "auto, index:<n>, name:<text> or type:<other|discrete|integrated|virtual|cpu>",
        Level => "one of trace, debug, information, warning, error, critical",
        _ => "a fully qualified path",
    };

    // A whole number from 1 to max in ASCII digits: NumberStyles.None allows no sign, whitespace or separators.
    private static bool TryParseCount(ReadOnlySpan<char> text, int max, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= max;

    // <w>x<h> with a lowercase x and each side a count up to MaxSizeSide; a second x leaves the height unparsable.
    private static bool TryParseSize(string text, out WindowSize size)
    {
        size = default;
        int x = text.IndexOf('x', StringComparison.Ordinal);
        if (x < 0
            || !TryParseCount(text.AsSpan(0, x), MaxSizeSide, out int width)
            || !TryParseCount(text.AsSpan(x + 1), MaxSizeSide, out int height))
        {
            return false;
        }

        size = new WindowSize(width, height);
        return true;
    }

    // One of the listed tokens, exactly; LogLevel.None isn't one.
    private static bool TryParseLevel(string text, out LogLevel level)
    {
        level = text switch
        {
            "trace" => Core.Logging.LogLevel.Trace,
            "debug" => Core.Logging.LogLevel.Debug,
            "information" => Core.Logging.LogLevel.Information,
            "warning" => Core.Logging.LogLevel.Warning,
            "error" => Core.Logging.LogLevel.Error,
            "critical" => Core.Logging.LogLevel.Critical,
            _ => Core.Logging.LogLevel.None,
        };
        return level != Core.Logging.LogLevel.None;
    }
}
