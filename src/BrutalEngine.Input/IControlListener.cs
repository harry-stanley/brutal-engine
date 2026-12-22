using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>Told about each key and mouse button that goes down or up while a batch is applied.</summary>
/// <remarks>
/// <para>
/// What an implementation may rely on: there is one call per change, made at the change, in the order of the events. A
/// control that changes several times in a batch gets a call each time, so its calls alternate between down and up. An
/// event that changes nothing makes no call. At each call <see cref="InputDevices"/> already has that change and none of
/// the later ones, so reading it gives the state right after the change.
/// </para>
/// <para>
/// Nothing is stored on the way, so a batch can make any number of changes without allocating. Implementations are
/// structs, which <see cref="InputDevices.Apply{TListener}"/> calls directly rather than through the interface. They must
/// not throw: the rest of the batch would be lost, and any release in it with it.
/// </para>
/// </remarks>
internal interface IControlListener
{
    /// <summary>A key went down or up.</summary>
    /// <param name="scancode">The key, one <see cref="InputDevices"/> tracks.</param>
    /// <param name="keycode">
    /// The keycode of the press, on the way up too: never the one of the release, which can differ after a layout change.
    /// </param>
    /// <param name="isDown"><see langword="true"/> when the key went down.</param>
    public void KeyChanged(Scancode scancode, Keycode keycode, bool isDown);

    /// <summary>A mouse button went down or up.</summary>
    /// <param name="button">The button, one with a member other than <see cref="MouseButton.None"/>.</param>
    /// <param name="isDown"><see langword="true"/> when the button went down.</param>
    public void ButtonChanged(MouseButton button, bool isDown);
}
