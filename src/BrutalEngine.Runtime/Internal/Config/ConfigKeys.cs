using System;
using System.Globalization;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Internal.Config;

/// <summary>
/// The keys of the player's config file and the value tokens each accepts (docs/design/runtime.md section 1, "Config
/// file"). Tokens match exactly (ordinal), never through <see cref="Enum.TryParse{TEnum}(string, out TEnum)"/>, the same
/// way the command line's values do.
/// </summary>
/// <remarks>Stateless and thread-safe. The parsers allocate nothing.</remarks>
internal static class ConfigKeys
{
    /// <summary>The window's content size, <c>"&lt;w&gt;x&lt;h&gt;"</c>, each side 1 to 16384.</summary>
    public const string WindowSize = "window.size";

    /// <summary>The window's mode: <c>"windowed"</c> or <c>"borderless"</c>.</summary>
    public const string WindowMode = "window.mode";

    /// <summary>The adapter selection, as <see cref="AdapterSelection.TryParse"/> reads it.</summary>
    public const string GraphicsAdapter = "graphics.adapter";

    /// <summary>The present mode: <c>"fifo"</c>, <c>"fifo-relaxed"</c>, <c>"mailbox"</c> or <c>"immediate"</c>.</summary>
    public const string GraphicsPresentMode = "graphics.presentMode";

    /// <summary>Graphics validation, a JSON boolean.</summary>
    public const string GraphicsValidation = "graphics.validation";

    /// <summary>The logger's minimum level: one of the command line's <c>--log-level</c> tokens.</summary>
    public const string LogLevel = "log.level";

    // The largest side of window.size: the platform's content-size limit, as for --size.
    private const int MaxSizeSide = 16384;

    /// <summary>Reads <c>"&lt;w&gt;x&lt;h&gt;"</c>: a lowercase x and each side 1 to 16384 in ASCII digits, no sign or whitespace.</summary>
    /// <param name="text">The value.</param>
    /// <param name="size">The size when the value is valid; otherwise <c>default</c>.</param>
    /// <returns>Whether the value is valid.</returns>
    public static bool TryParseSize(string text, out WindowSize size)
    {
        size = default;
        int x = text.IndexOf('x', StringComparison.Ordinal);
        if (x < 0 || !TryParseSide(text.AsSpan(0, x), out int width) || !TryParseSide(text.AsSpan(x + 1), out int height))
        {
            return false;
        }

        size = new WindowSize(width, height);
        return true;
    }

    /// <summary>Reads <c>"windowed"</c> or <c>"borderless"</c>.</summary>
    /// <param name="text">The value.</param>
    /// <param name="mode"><see cref="Platform.WindowMode.Windowed"/> or <see cref="Platform.WindowMode.BorderlessFullscreen"/>.</param>
    /// <returns>Whether the value is one of the two tokens.</returns>
    public static bool TryParseWindowMode(string text, out WindowMode mode)
    {
        mode = text == "borderless" ? Platform.WindowMode.BorderlessFullscreen : Platform.WindowMode.Windowed;
        return text is "windowed" or "borderless";
    }

    /// <summary>Reads <c>"fifo"</c>, <c>"fifo-relaxed"</c>, <c>"mailbox"</c> or <c>"immediate"</c>.</summary>
    /// <param name="text">The value.</param>
    /// <param name="mode">The present mode when the value is a token; otherwise <see cref="PresentMode.Fifo"/>.</param>
    /// <returns>Whether the value is one of the tokens.</returns>
    public static bool TryParsePresentMode(string text, out PresentMode mode)
    {
        (mode, bool known) = text switch
        {
            "fifo" => (PresentMode.Fifo, true),
            "fifo-relaxed" => (PresentMode.FifoRelaxed, true),
            "mailbox" => (PresentMode.Mailbox, true),
            "immediate" => (PresentMode.Immediate, true),
            _ => (PresentMode.Fifo, false),
        };
        return known;
    }

    /// <summary>Reads one of <c>trace</c>, <c>debug</c>, <c>information</c>, <c>warning</c>, <c>error</c>, <c>critical</c>.</summary>
    /// <param name="text">The value.</param>
    /// <param name="level">The level when the value is a token; otherwise <see cref="Core.Logging.LogLevel.None"/>.</param>
    /// <returns>Whether the value is one of the tokens; <c>none</c> isn't one.</returns>
    public static bool TryParseLogLevel(string text, out LogLevel level)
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

    /// <summary>What a key's value must be, for the warning about a bad one.</summary>
    /// <param name="key">One of the keys.</param>
    /// <returns>The accepted values in words.</returns>
    public static string Expected(string key) => key switch
    {
        WindowSize => "<width>x<height>, each side a whole number from 1 to 16384",
        WindowMode => "windowed or borderless",
        GraphicsAdapter => "auto, index:<n>, name:<text> or type:<other|discrete|integrated|virtual|cpu>",
        GraphicsPresentMode => "fifo, fifo-relaxed, mailbox or immediate",
        _ => "one of trace, debug, information, warning, error, critical",
    };

    // A whole number from 1 to MaxSizeSide: NumberStyles.None allows no sign, whitespace or separators.
    private static bool TryParseSide(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1 && value <= MaxSizeSide;
}
