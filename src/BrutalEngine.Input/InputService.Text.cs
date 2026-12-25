using System;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

// Typed text.
public sealed partial class InputService
{
    private readonly FrameText _text;

    /// <summary>
    /// Whether the context on top of the stack takes typed text (<see cref="InputContextDefinition.TextEntry"/>). Changes at a
    /// push, a pop, <see cref="SetMap"/> or <see cref="InputReplayer.Create"/>, without waiting for the next frame.
    /// </summary>
    /// <remarks>
    /// An OS sends text only to a window that has asked for it. So call <see cref="IWindow.StartTextInput"/> on the input
    /// window when this becomes <see langword="true"/>, and <see cref="IWindow.StopTextInput"/> when it is over.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public bool WantsTextInput
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.WantsTextInput");
            return IsTextOnTop;
        }
    }

    /// <summary>
    /// The text typed in this frame, as UTF-8: the <see cref="PlatformEventKind.TextInput"/> events of the last
    /// <see cref="BeginFrame"/>, joined. Empty unless the context on top of the stack takes text
    /// (<see cref="InputContextDefinition.TextEntry"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The context that was on top at that call is the one that counts: a later push or pop changes this from the next frame
    /// on. Text counts from the input window (<see cref="InputOptions.Window"/>) while it has the focus, like a key press.
    /// </para>
    /// <para>
    /// Text isn't held back like a held key: when the key that opened a chat box is still down and repeats, its character
    /// arrives here. Open the box when the key is released to avoid that.
    /// </para>
    /// <para>
    /// The text belongs to the frame, and nothing keeps it for the fixed steps. So read it once per frame, not in a step.
    /// </para>
    /// <para>
    /// The bytes are the service's own, and valid until the next <see cref="BeginFrame"/>, <see cref="Rebase"/> or
    /// <see cref="SetMap"/>: copy what should last longer. The last two make the text empty at once.
    /// </para>
    /// <para>
    /// A frame has at most <see cref="InputOptions.TextCapacityBytes"/>. Text beyond that is cut before the first character (a
    /// Unicode code point) that doesn't fit whole, and what follows in the frame is dropped too, so there is never a gap in it.
    /// <see cref="TruncatedTextCount"/> counts such frames.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public ReadOnlySpan<byte> Text
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.Text");
            return _text.Bytes;
        }
    }

    /// <summary>
    /// The number of frames so far whose text was longer than <see cref="InputOptions.TextCapacityBytes"/>, so that
    /// <see cref="Text"/> lost some of it.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public long TruncatedTextCount
    {
        get
        {
            _owner.ThrowIfNotCurrentThread("InputService.TruncatedTextCount");
            return _text.CutCount;
        }
    }

    private bool IsTextOnTop => _stack.Count > 0 && _map.Definition.Contexts[PlaceOf(_stack[^1])].TextEntry;
}
