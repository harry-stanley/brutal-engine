namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The native ImGui calls an overlay makes to load the library, check it and manage its context: the loader seam.
/// </summary>
/// <remarks>
/// <see cref="ImGuiNative"/> is the production implementation, over BRUTAL's binding. Tests pass their own through the
/// internal <c>Overlay.Create</c> overload to count the calls and to make them fail as a broken native library would.
/// It is instance state handed to each overlay, never a static. Contexts are raw <c>ImGuiContext*</c> values; 0 is no
/// context. Callers hold <see cref="ImGuiSerialisation.Lock"/> around every call.
/// </remarks>
internal interface IImGuiNative
{
    /// <summary>Returns the process-wide current context. The first native call <c>Overlay.Create</c> makes.</summary>
    /// <returns>The current context, or 0 when there is none.</returns>
    public nint GetCurrentContext();

    /// <summary>Makes <paramref name="context"/> the process-wide current context.</summary>
    /// <param name="context">The context, or 0 for none.</param>
    public void SetCurrentContext(nint context);

    /// <summary>Checks that the native library matches the binding's version and data layout.</summary>
    /// <returns><see langword="true"/> when they match.</returns>
    public bool CheckVersionAndDataLayout();

    /// <summary>Creates a context with its own font atlas.</summary>
    /// <returns>The new context. ImGui makes it current only when no context was current.</returns>
    public nint CreateContext();

    /// <summary>Destroys <paramref name="context"/>. When it was current, no context is current afterwards.</summary>
    /// <param name="context">A context <see cref="CreateContext"/> returned, not destroyed yet.</param>
    public void DestroyContext(nint context);
}
