using System;
using System.IO;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Context;

public sealed unsafe class ContextSetupTests
{
    // ImGui's dark style colours (imgui_draw.cpp, StyleColorsDark); the light and classic styles differ in each.
    private static readonly float4 _darkText = new(1.00f, 1.00f, 1.00f, 1.00f);
    private static readonly float4 _darkWindowBg = new(0.06f, 0.06f, 0.06f, 0.94f);
    private static readonly float4 _darkTitleBgActive = new(0.16f, 0.29f, 0.48f, 1.00f);

    public static TheoryData<string> Fields =>
        ["IniFilename", "LogFilename", "ConfigFlags", "BackendFlags", "DarkStyle", "DefaultFont", "TexDesiredFormat", "FontSizeBase", "FontScaleDpi"];

    [Theory]
    [MemberData(nameof(Fields))]
    public void Create_ConfiguresContext(string field)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        using (overlay.EnterScope())
        {
            ImGuiIOPtr io = ImGui.GetIO();
            ImGuiStylePtr style = ImGui.GetStyle();
            switch (field)
            {
                case "IniFilename":
                    Assert.True(io.IniFilename.IsNull());
                    break;
                case "LogFilename":
                    Assert.True(io.LogFilename.IsNull());
                    break;
                case "ConfigFlags":
                    Assert.Equal(ImGuiConfigFlags.None, io.ConfigFlags);
                    break;
                case "BackendFlags":
                    Assert.Equal(ImGuiBackendFlags.HasMouseCursors | ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.RendererHasTextures, io.BackendFlags);
                    break;
                case "DarkStyle":
                    Assert.True(style.Colors[(int)ImGuiCol.Text] == _darkText, "Text isn't the dark style's.");
                    Assert.True(style.Colors[(int)ImGuiCol.WindowBg] == _darkWindowBg, "WindowBg isn't the dark style's.");
                    Assert.True(style.Colors[(int)ImGuiCol.TitleBgActive] == _darkTitleBgActive, "TitleBgActive isn't the dark style's.");
                    break;
                case "DefaultFont":
                    Assert.Single(io.Fonts.Fonts);
                    break;
                case "TexDesiredFormat":
                    Assert.Equal(ImTextureFormat.RGBA32, io.Fonts.TexDesiredFormat);
                    break;
                case "FontSizeBase":
                    Assert.Equal(13f, style.FontSizeBase);
                    break;
                case "FontScaleDpi":
                    Assert.Equal(1f, style.FontScaleDpi);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(field), field, null);
            }
        }
    }

    [Fact]
    public void Frames_WriteNoIniFile()
    {
        string ini = Path.Combine(Environment.CurrentDirectory, "imgui.ini");
        File.Delete(ini);
        try
        {
            using var fixture = new OverlayFixture();
            Overlay overlay = fixture.Create();
            for (int i = 0; i < 3; i++)
            {
                using (overlay.EnterScope())
                {
                    ImGuiProbe.RawFrame("Ini"u8);
                }
            }

            // ImGui saves its settings at shutdown, once a frame has loaded them, unless IniFilename is null.
            overlay.Dispose();

            Assert.False(File.Exists(ini), "The overlay wrote imgui.ini into the working directory.");
        }
        finally
        {
            File.Delete(ini);
        }
    }
}
