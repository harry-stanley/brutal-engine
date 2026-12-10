using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Applies ImGui's mouse cursor to the platform while the overlay captures the mouse, and restores the default cursor
/// afterwards, as docs/design/debug-overlay.md section 2 ("Clipboard and cursors") says.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Update"/> calls the platform only when the cursor changed: <see cref="ImGuiMouseCursor.None"/> hides the
/// cursor; any other shows it again if it was hidden, then sets the shape <see cref="ToSystemCursor"/> maps it to.
/// <see cref="Restore"/> sets <see cref="SystemCursor.Default"/> and shows the cursor, once, only if this control
/// changed it since the last restore. A failed call isn't retried until the cursor changes again; the first failure of
/// any cursor call logs one <see cref="LogLevel.Warning"/>, later ones nothing.
/// </para>
/// <para>Owner thread only, like the platform's cursor calls. Allocates nothing, except to log the failure.</para>
/// </remarks>
internal sealed class CursorControl(IPlatform platform, LogCategory log)
{
    // The cursor last applied; Unchanged while the platform's cursor is as the overlay found it (or restored it).
    private const ImGuiMouseCursor Unchanged = ImGuiMouseCursor.COUNT;

    private ImGuiMouseCursor _applied = Unchanged;
    private bool _failureLogged;

    /// <summary>Follows ImGui's cursor for the frame just laid out.</summary>
    /// <param name="cursor">ImGui's <c>GetMouseCursor()</c> after <c>Render</c>.</param>
    /// <param name="capturingMouse">
    /// <see cref="OverlayCapture.Mouse"/>: <see langword="false"/> restores the cursor instead of applying it.
    /// </param>
    public void Update(ImGuiMouseCursor cursor, bool capturingMouse)
    {
        if (!capturingMouse)
        {
            Restore();
            return;
        }

        if (cursor == _applied)
        {
            return;
        }

        if (cursor == ImGuiMouseCursor.None)
        {
            Check(platform.SetCursorVisible(false), nameof(IPlatform.SetCursorVisible));
        }
        else
        {
            if (_applied == ImGuiMouseCursor.None)
            {
                Check(platform.SetCursorVisible(true), nameof(IPlatform.SetCursorVisible));
            }

            Check(platform.SetCursor(ToSystemCursor(cursor)), nameof(IPlatform.SetCursor));
        }

        _applied = cursor;
    }

    /// <summary>Sets the default, visible cursor if this control changed it: on losing the mouse, hiding or disposal.</summary>
    public void Restore()
    {
        if (_applied == Unchanged)
        {
            return;
        }

        _applied = Unchanged;
        Check(platform.SetCursor(SystemCursor.Default), nameof(IPlatform.SetCursor));
        Check(platform.SetCursorVisible(true), nameof(IPlatform.SetCursorVisible));
    }

    /// <summary>The platform's shape for one of ImGui's cursors, one to one (the design note's table).</summary>
    /// <param name="cursor">An ImGui cursor other than <see cref="ImGuiMouseCursor.None"/>.</param>
    /// <returns>The shape; <see cref="SystemCursor.Default"/> for a value ImGui doesn't define.</returns>
    internal static SystemCursor ToSystemCursor(ImGuiMouseCursor cursor) => cursor switch
    {
        ImGuiMouseCursor.Arrow => SystemCursor.Default,
        ImGuiMouseCursor.TextInput => SystemCursor.Text,
        ImGuiMouseCursor.ResizeAll => SystemCursor.Move,
        ImGuiMouseCursor.ResizeNS => SystemCursor.ResizeNs,
        ImGuiMouseCursor.ResizeEW => SystemCursor.ResizeEw,
        ImGuiMouseCursor.ResizeNESW => SystemCursor.ResizeNesw,
        ImGuiMouseCursor.ResizeNWSE => SystemCursor.ResizeNwse,
        ImGuiMouseCursor.Hand => SystemCursor.Pointer,
        ImGuiMouseCursor.Wait => SystemCursor.Wait,
        ImGuiMouseCursor.Progress => SystemCursor.Progress,
        ImGuiMouseCursor.NotAllowed => SystemCursor.NotAllowed,
        _ => SystemCursor.Default,
    };

    private void Check(Result result, string call)
    {
        if (!result.TryGetError(out EngineError error) || _failureLogged)
        {
            return;
        }

        _failureLogged = true;
        log.Warning($"IPlatform.{call} failed; later cursor failures aren't logged: {error.Message}");
    }
}
