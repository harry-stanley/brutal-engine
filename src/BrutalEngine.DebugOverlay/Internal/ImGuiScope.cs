using System;
using System.Threading;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// One serialised use of an overlay's ImGui context: enters <see cref="ImGuiSerialisation.Lock"/>, saves the current
/// context and makes the overlay's current; <see cref="Dispose"/> restores the saved context, then leaves the lock.
/// </summary>
/// <remarks>
/// Use with <see langword="using"/>, once, on the thread that created it. Re-entrant on that thread: an inner scope
/// saves the outer one's context and gives it back. No overlay call waits for anything while holding a scope.
/// </remarks>
internal ref struct ImGuiScope : IDisposable
{
    private readonly IImGuiNative _native;
    private readonly nint _saved;
    private Lock.Scope _held;

    /// <summary>Enters the lock and makes <paramref name="context"/> current.</summary>
    /// <param name="native">The native calls of the overlay that owns <paramref name="context"/>.</param>
    /// <param name="context">The overlay's live context.</param>
    /// <remarks>When a native call throws, the lock is left again before the exception propagates.</remarks>
    internal ImGuiScope(IImGuiNative native, nint context)
    {
        _native = native;
        _held = ImGuiSerialisation.Lock.EnterScope();
        try
        {
            _saved = native.GetCurrentContext();
            native.SetCurrentContext(context);
        }
        catch
        {
            _held.Dispose();
            throw;
        }
    }

    /// <summary>Restores the context that was current before the scope, then leaves the lock (also when the restore throws).</summary>
    public void Dispose()
    {
        try
        {
            _native.SetCurrentContext(_saved);
        }
        finally
        {
            _held.Dispose();
        }
    }
}
