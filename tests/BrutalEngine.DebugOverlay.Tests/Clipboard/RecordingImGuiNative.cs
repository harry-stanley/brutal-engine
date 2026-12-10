using System;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay.Tests.Clipboard;

/// <summary>
/// The loader seam over the real <see cref="ImGuiNative"/> for the clipboard's lifetime rows: records ImGui's clipboard
/// callbacks as they stand when a context is destroyed.
/// </summary>
/// <remarks>Not thread-safe: one per overlay, used on that overlay's thread (always under the ImGui lock).</remarks>
internal sealed class RecordingImGuiNative : IImGuiNative
{
    private readonly ImGuiNative _real = new();

    /// <summary>
    /// The context's clipboard getter, setter and user data just before <see cref="DestroyContext"/> destroyed it (the
    /// overlay makes the context current first); null until then.
    /// </summary>
    public (nint Get, nint Set, nint UserData)? AtDestroy { get; private set; }

    /// <summary>When set, <see cref="DestroyContext"/> throws it after destroying the context.</summary>
    public Exception? FailDestroy { get; set; }

    public nint GetCurrentContext() => _real.GetCurrentContext();

    public void SetCurrentContext(nint context) => _real.SetCurrentContext(context);

    public bool CheckVersionAndDataLayout() => _real.CheckVersionAndDataLayout();

    public nint CreateContext() => _real.CreateContext();

    public void DestroyContext(nint context)
    {
        if (_real.GetCurrentContext() == context)
        {
            ImGuiPlatformIOPtr io = ImGui.GetPlatformIO();
            AtDestroy = (io.Platform_GetClipboardTextFn, io.Platform_SetClipboardTextFn, io.Platform_ClipboardUserData);
        }

        _real.DestroyContext(context);
        if (FailDestroy is { } failure)
        {
            throw failure;
        }
    }
}
