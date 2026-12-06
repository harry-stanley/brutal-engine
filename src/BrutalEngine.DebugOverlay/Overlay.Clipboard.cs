using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    private readonly ClipboardBridge _clipboard;

    // A GCHandle to this overlay, as ImGui's clipboard user data, so no static field refers to it: allocated by the
    // constructor, freed (and 0) by ReleaseClipboard.
    private nint _clipboardHandle;

    /// <summary>
    /// With the new context current: points ImGui's clipboard callbacks at <see cref="GetClipboardText"/> and
    /// <see cref="SetClipboardText"/>, with the handle to this overlay as their user data.
    /// </summary>
    private unsafe void RegisterClipboard()
    {
        ImGuiPlatformIOPtr io = ImGui.GetPlatformIO();
        io.Platform_ClipboardUserData = _clipboardHandle;

        // Sound: static [UnmanagedCallersOnly] methods have fixed native entry points for the process's lifetime.
        io.Platform_GetClipboardTextFn = (nint)(delegate* unmanaged[Cdecl]<ImGuiContext*, byte*>)&GetClipboardText;
        io.Platform_SetClipboardTextFn = (nint)(delegate* unmanaged[Cdecl]<ImGuiContext*, byte*, void>)&SetClipboardText;
    }

    /// <summary>Frees the clipboard buffer and the handle; the callbacks must already be unregistered or gone.</summary>
    private void ReleaseClipboard()
    {
        _clipboard.Dispose();
        if (_clipboardHandle != 0)
        {
            GCHandle.FromIntPtr(_clipboardHandle).Free();
            _clipboardHandle = 0;
        }
    }

    /// <summary>
    /// With the context current: clears ImGui's clipboard callbacks and user data, before the context is destroyed and
    /// the handle freed.
    /// </summary>
    private static void UnregisterClipboard()
    {
        ImGuiPlatformIOPtr io = ImGui.GetPlatformIO();
        io.Platform_GetClipboardTextFn = 0;
        io.Platform_SetClipboardTextFn = 0;
        io.Platform_ClipboardUserData = 0;
    }

    /// <summary>The overlay whose handle is <paramref name="context"/>'s clipboard user data; null when none is set.</summary>
    private static unsafe Overlay? ClipboardOwner(ImGuiContext* context)
    {
        // Sound: ImGui passes its live context, inside its own call on the owner thread, holding the overlays' lock.
        nint data = context->PlatformIO.Platform_ClipboardUserData;
        return data == 0 ? null : GCHandle.FromIntPtr(data).Target as Overlay;
    }

    /// <summary>ImGui's <c>Platform_GetClipboardTextFn</c>: the platform's text, or an empty string on failure.</summary>
    /// <remarks>Never throws (<see cref="ClipboardBridge.Paste"/>); an exception here would end the process.</remarks>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe byte* GetClipboardText(ImGuiContext* context) => ClipboardOwner(context)?._clipboard.Paste();

    /// <summary>ImGui's <c>Platform_SetClipboardTextFn</c>: puts the text on the platform's clipboard.</summary>
    /// <remarks>Never throws (<see cref="ClipboardBridge.Copy"/>); an exception here would end the process.</remarks>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void SetClipboardText(ImGuiContext* context, byte* text) => ClipboardOwner(context)?._clipboard.Copy(text);
}
