using Brutal.ImGuiApi;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>Configures a freshly created ImGui context as docs/design/debug-overlay.md section 3 says.</summary>
internal static class ContextSetup
{
    /// <summary>The base font size, in points: ImGui's built-in font is drawn at 13.</summary>
    internal const float FontSizeBase = 13f;

    /// <summary>
    /// Configures the current context: no <c>imgui.ini</c> or log file, no configuration flags, the backend flags the
    /// overlay implements, the dark style, ImGui's built-in font in an RGBA32 atlas, font size 13 at DPI scale 1.
    /// </summary>
    /// <remarks>Call inside the serialised scope, with the new context current. Passes ImGui no managed string.</remarks>
    public static void Apply()
    {
        ImGuiIOPtr io = ImGui.GetIO();

        // The default writes imgui.ini (and imgui_log.txt) into the working directory, outside the user data directory.
        io.IniFilename = default;
        io.LogFilename = default;
        io.ConfigFlags = ImGuiConfigFlags.None;
        io.BackendFlags = ImGuiBackendFlags.HasMouseCursors | ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.RendererHasTextures;
        ImGui.StyleColorsDark();
        io.Fonts.TexDesiredFormat = ImTextureFormat.RGBA32;
        _ = io.Fonts.AddFontDefault();
        ImGuiStylePtr style = ImGui.GetStyle();
        style.FontSizeBase = FontSizeBase;
        style.FontScaleDpi = 1f;
    }
}
