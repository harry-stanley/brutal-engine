using System;
using System.Numerics;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// Told about each key and mouse button that goes down or up while a batch is applied, about the repeats of held keys, about
/// the wheel, and about text.
/// </summary>
/// <remarks>
/// <para>
/// What an implementation may rely on: there is one call per change, repeat, turn or text, made at its place in the order of
/// the events. A control that changes several times in a batch gets a call each time, so its calls for a change alternate
/// between down and up. Any other event makes no call. At each call <see cref="InputDevices"/> already has what the call is
/// about and nothing later, so reading it gives the state right after the event.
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

    /// <summary>The OS repeated a key that is held, which changes nothing in <see cref="InputDevices"/>.</summary>
    /// <param name="scancode">The key.</param>
    /// <param name="keycode">The keycode of the press, not the one of the repeat.</param>
    public void KeyRepeated(Scancode scancode, Keycode keycode);

    /// <summary>The wheel turned. <see cref="InputDevices.Wheel"/> already has the amounts.</summary>
    /// <param name="amounts">The amounts of this event alone, both finite. Either can be 0.</param>
    public void WheelTurned(Vector2 amounts);

    /// <summary>Text was typed, which changes nothing in <see cref="InputDevices"/>.</summary>
    /// <param name="utf8">The text of this event alone. Valid during the call.</param>
    public void TextEntered(ReadOnlySpan<byte> utf8);
}
