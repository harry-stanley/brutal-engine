using System.Numerics;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>The mouse as an <see cref="InputService"/> last saw it.</summary>
/// <param name="Position">
/// The pointer's position from the last motion event that counted, in window coordinates: those of the input window, or,
/// when every window is the input window, those of the window that the event was for. Zero before the first one.
/// </param>
/// <param name="Buttons">The buttons held. Only the five that <see cref="MouseButtons"/> names appear here.</param>
/// <param name="IsInWindow">
/// Whether the pointer is in the input window. <see langword="false"/> until it is first reported to enter.
/// </param>
/// <remarks>
/// Equality compares every field. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </remarks>
public readonly record struct MouseSnapshot(Vector2 Position, MouseButtons Buttons, bool IsInWindow);
