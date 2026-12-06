namespace BrutalEngine.Runtime.Internal.CommandLine;

/// <summary>
/// The usage text the host prints to standard error after a usage error: every engine option, its value and what it
/// sets (docs/design/runtime.md section 1, "Command line").
/// </summary>
/// <remarks>A constant: thread-safe and allocation-free to read.</remarks>
internal static class UsageText
{
    /// <summary>The usage text, lines separated by <c>\n</c>, with no line break at the end.</summary>
    public const string Text =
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
}
