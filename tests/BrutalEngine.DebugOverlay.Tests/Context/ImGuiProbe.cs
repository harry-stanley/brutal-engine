using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using Brutal.Numerics;

namespace BrutalEngine.DebugOverlay.Tests.Context;

/// <summary>Raw ImGui calls the tests make on the current context, inside an overlay's scope or a sentinel's lock.</summary>
internal static unsafe class ImGuiProbe
{
    /// <summary>The process-wide current context (an <c>ImGuiContext*</c>), 0 for none.</summary>
    public static nint Current => (nint)ImGui.GetCurrentContext().Ptr;

    /// <summary>
    /// One raw frame on the current context: <c>NewFrame</c>, a window named <paramref name="windowName"/> (a
    /// NUL-terminated UTF-8 literal), <c>Render</c>.
    /// </summary>
    public static void RawFrame(ReadOnlySpan<byte> windowName)
    {
        ImGuiIOPtr io = ImGui.GetIO();
        io.DisplaySize = new float2(640, 480);
        io.DeltaTime = 1f / 60f;
        ImGui.NewFrame();
        _ = ImGui.Begin(windowName);
        ImGui.End();
        ImGui.Render();
    }

    /// <summary>The names of every window the current context holds.</summary>
    public static List<string> WindowNames()
    {
        var names = new List<string>();
        foreach (ImGuiWindowPtr window in ImGui.GetCurrentContext().Windows)
        {
            names.Add(Marshal.PtrToStringUTF8((nint)window.Name) ?? "");
        }

        return names;
    }
}
