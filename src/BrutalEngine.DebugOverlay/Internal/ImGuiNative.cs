using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>The production <see cref="IImGuiNative"/>: each member is one call into BRUTAL's ImGui binding.</summary>
/// <remarks>
/// Stateless. The binding loads the native library (<c>imgui</c>) on its first call, so a missing or unloadable library
/// surfaces as <see cref="DllNotFoundException"/>, <see cref="EntryPointNotFoundException"/> or
/// <see cref="BadImageFormatException"/> from whichever member runs first.
/// </remarks>
internal sealed unsafe class ImGuiNative : IImGuiNative
{
    /// <summary>The ImGui version the binding was generated for, NUL-terminated: <c>Constants.IMGUI_VERSION</c> in UTF-8.</summary>
    /// <remarks>A UTF-8 literal, so the native check never goes through <c>ImString</c>'s shared arena.</remarks>
    internal static ReadOnlySpan<byte> Version => "1.92.2"u8;

    // Every pointer below is a context ImGui returned or 0; the binding passes it to the native call unchanged.
    public nint GetCurrentContext() => (nint)ImGui.GetCurrentContext().Ptr;

    public void SetCurrentContext(nint context) => ImGui.SetCurrentContext((ImGuiContext*)context);

    // The sizes the binding's structs have; the native library compares each with its own (IMGUI_CHECKVERSION).
    public bool CheckVersionAndDataLayout() => ImGui.DebugCheckVersionAndDataLayout(
        Version,
        (nuint)sizeof(ImGuiIO),
        (nuint)sizeof(ImGuiStyle),
        (nuint)sizeof(float2),
        (nuint)sizeof(float4),
        (nuint)sizeof(ImDrawVert),
        sizeof(ushort));

    public nint CreateContext() => (nint)ImGui.CreateContext().Ptr;

    public void DestroyContext(nint context) => ImGui.DestroyContext((ImGuiContext*)context);
}
