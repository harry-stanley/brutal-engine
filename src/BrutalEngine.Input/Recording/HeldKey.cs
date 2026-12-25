using BrutalEngine.Platform;

namespace BrutalEngine.Input.Recording;

/// <summary>A key that is held when a recording starts.</summary>
/// <param name="Scancode">The key.</param>
/// <param name="Keycode">The keycode that its press reported, which its release goes by after a layout switch too.</param>
internal readonly record struct HeldKey(Scancode Scancode, Keycode Keycode);
