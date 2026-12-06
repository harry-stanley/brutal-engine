using System;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay.Tests.Context;

/// <summary>
/// A context of the test's own, made current for the test's duration: enters the overlays' process-wide lock (held until
/// <see cref="Dispose"/>, so no other test switches context meanwhile; it is re-entrant, so overlay calls on this thread
/// still run), saves the current context, creates the sentinel and makes it current. <see cref="Dispose"/> destroys it,
/// restores the saved context and leaves the lock.
/// </summary>
internal sealed unsafe class SentinelContext : IDisposable
{
    private readonly nint _previous;

    public SentinelContext()
    {
        ImGuiSerialisation.Lock.Enter();
        _previous = ImGuiProbe.Current;
        Context = (nint)ImGui.CreateContext().Ptr;
        ImGui.SetCurrentContext((ImGuiContext*)Context);
    }

    public nint Context { get; }

    public void Dispose()
    {
        ImGui.DestroyContext((ImGuiContext*)Context);
        ImGui.SetCurrentContext((ImGuiContext*)_previous);
        ImGuiSerialisation.Lock.Exit();
    }
}
