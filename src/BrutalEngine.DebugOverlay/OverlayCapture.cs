namespace BrutalEngine.DebugOverlay;

/// <summary>
/// Which of the frame's input the overlay's ImGui wants for itself: <see cref="Overlay.Capture"/> after
/// <see cref="Overlay.BeginFrame(in OverlayInput)"/>, describing the batch just passed.
/// </summary>
/// <param name="Keyboard">
/// ImGui's <c>WantCaptureKeyboard</c>: while set, the game ignores the batch's key presses and text. Key releases are
/// never ignored.
/// </param>
/// <param name="Mouse">
/// ImGui's <c>WantCaptureMouse</c>: while set, the game ignores the batch's mouse presses, wheel and motion. Button
/// releases are never ignored.
/// </param>
/// <param name="TextInput">ImGui's <c>WantTextInput</c>: an ImGui text field is active.</param>
/// <remarks>
/// The overlay never filters the batch itself: it is read-only and shared, and the game's input applies these rules.
/// Immutable and safe to use from any thread.
/// </remarks>
public readonly record struct OverlayCapture(bool Keyboard, bool Mouse, bool TextInput)
{
    /// <summary>Gets the capture that leaves every input to the game.</summary>
    /// <value>All three flags <see langword="false"/>; equal to <c>default(OverlayCapture)</c>.</value>
    public static OverlayCapture None => default;
}
