using System.Threading;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>The one process-wide lock around every ImGui call an overlay makes.</summary>
/// <remarks>
/// ImGui keeps its current context in a native process global (<c>GImGui</c>), not a thread-local, so one thread switching
/// context switches it for every thread (docs/design/debug-overlay.md section 3). Overlays on different threads therefore
/// take this lock, switch to their own context, and switch back before leaving it (<see cref="ImGuiScope"/>). The lock is
/// re-entrant on its own thread. A <see langword="static"/> <see langword="readonly"/> field holding no game type, so
/// hot reload isn't affected: it guards a native global, not managed state.
/// </remarks>
internal static class ImGuiSerialisation
{
    /// <summary>The lock. Uncontended entry allocates nothing; a contended one allocates on the waiting thread.</summary>
    public static readonly Lock Lock = new();
}
