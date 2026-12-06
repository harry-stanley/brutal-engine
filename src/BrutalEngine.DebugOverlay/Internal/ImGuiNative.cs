using System;
using Brutal.ImGuiApi;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>The production <see cref="IImGuiNative"/>: each member is one call into BRUTAL's ImGui binding.</summary>
/// <remarks>
/// Stateless. The binding loads the native library (<c>imgui</c>) on its first call, so a missing or unloadable library
/// surfaces as <see cref="DllNotFoundException"/>, <see cref="EntryPointNotFoundException"/> or
/// <see cref="BadImageFormatException"/> from whichever member runs first.
/// </remarks>
internal sealed unsafe class ImGuiNative : IImGuiNative
{
    // Every pointer below is a context ImGui returned or 0; the binding passes it to the native call unchanged.
    public nint GetCurrentContext() => (nint)ImGui.GetCurrentContext().Ptr;

    public void SetCurrentContext(nint context) => ImGui.SetCurrentContext((ImGuiContext*)context);

    public nint CreateContext() => (nint)ImGui.CreateContext().Ptr;

    public void DestroyContext(nint context) => ImGui.DestroyContext((ImGuiContext*)context);
}
