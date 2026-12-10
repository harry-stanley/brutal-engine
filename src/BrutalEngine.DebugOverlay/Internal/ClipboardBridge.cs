using System;
using System.Runtime.InteropServices;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The platform side of ImGui's clipboard callbacks (docs/design/debug-overlay.md section 2, "Clipboard and cursors"):
/// reads the platform's text into a NUL-terminated UTF-8 buffer of its own, and passes ImGui's text to the platform.
/// </summary>
/// <remarks>
/// <para>
/// The buffer comes from the overlay's allocator: allocated here, grown as needed, freed by <see cref="Dispose"/>. A
/// pointer <see cref="Paste"/> returns stays valid until the next <see cref="Paste"/> or <see cref="Dispose"/>, as ImGui
/// requires.
/// </para>
/// <para>
/// Neither call throws: both run inside <c>[UnmanagedCallersOnly]</c> callbacks, where an exception would end the process.
/// A failed <see cref="Result"/> or an exception is logged at <see cref="LogLevel.Warning"/>, the first of each call only.
/// Owner thread only. Each call allocates (the platform's strings). The class is <see langword="unsafe"/> for the buffer
/// and ImGui's strings; each pointer use says why it is sound.
/// </para>
/// </remarks>
internal sealed unsafe class ClipboardBridge : IDisposable
{
    /// <summary>The buffer's first size, in bytes; it doubles, at least, when a text needs more.</summary>
    internal const int InitialCapacity = 256;

    private readonly IPlatform _platform;
    private readonly INativeAllocator _allocator;
    private readonly LogCategory _log;
    private byte* _buffer;
    private int _capacity;
    private bool _pasteFailureLogged;
    private bool _copyFailureLogged;

    /// <summary>Allocates the buffer from <paramref name="allocator"/>.</summary>
    /// <param name="platform">The platform whose clipboard ImGui uses. Not owned.</param>
    /// <param name="allocator">The overlay's allocator. Not owned.</param>
    /// <param name="log">The overlay's log category.</param>
    /// <exception cref="OutOfMemoryException">The buffer couldn't be allocated.</exception>
    public ClipboardBridge(IPlatform platform, INativeAllocator allocator, LogCategory log)
    {
        _platform = platform;
        _allocator = allocator;
        _log = log;
        _buffer = (byte*)allocator.Allocate(InitialCapacity, 1);
        _capacity = InitialCapacity;
    }

    /// <summary>Gets the platform's clipboard text for ImGui.</summary>
    /// <returns>
    /// The text as NUL-terminated UTF-8 in the buffer; an empty string there when the platform fails or throws. Null only
    /// after <see cref="Dispose"/>.
    /// </returns>
    public byte* Paste()
    {
        if (_buffer == null)
        {
            return null;
        }

        try
        {
            Result<string> text = _platform.GetClipboardText();
            if (text.TryGetValue(out string? value))
            {
                // Sound: Reserve leaves _capacity bytes at _buffer, room for the encoded text and its NUL.
                Reserve(Encoding.UTF8.GetByteCount(value) + 1);
                _buffer[Encoding.UTF8.GetBytes(value, new Span<byte>(_buffer, _capacity))] = 0;
                return _buffer;
            }

            LogOnce(ref _pasteFailureLogged, nameof(IPlatform.GetClipboardText), text.Error.Message);
        }
        catch (Exception e)
        {
            // Catch-all by design: nothing may leave the [UnmanagedCallersOnly] caller (see the remarks).
            LogOnce(ref _pasteFailureLogged, nameof(IPlatform.GetClipboardText), $"{e.GetType().Name}: {e.Message}");
        }

        // Sound: the buffer, live until Dispose, always has at least InitialCapacity bytes.
        _buffer[0] = 0;
        return _buffer;
    }

    /// <summary>Puts ImGui's text on the platform's clipboard.</summary>
    /// <param name="text">NUL-terminated UTF-8 from ImGui; null is taken as empty.</param>
    public void Copy(byte* text)
    {
        try
        {
            // Sound: ImGui passes a NUL-terminated string it keeps alive for the duration of the call.
            string value = text == null ? string.Empty : Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));
            Result copied = _platform.SetClipboardText(value);
            if (copied.TryGetError(out EngineError error))
            {
                LogOnce(ref _copyFailureLogged, nameof(IPlatform.SetClipboardText), error.Message);
            }
        }
        catch (Exception e)
        {
            // Catch-all by design: nothing may leave the [UnmanagedCallersOnly] caller (see the remarks).
            LogOnce(ref _copyFailureLogged, nameof(IPlatform.SetClipboardText), $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Frees the buffer. A second call does nothing.</summary>
    public void Dispose()
    {
        if (_buffer != null)
        {
            _allocator.Free(_buffer);
            _buffer = null;
            _capacity = 0;
        }
    }

    /// <summary>Grows the buffer to hold at least <paramref name="needed"/> bytes; its contents are not kept.</summary>
    private void Reserve(int needed)
    {
        if (needed <= _capacity)
        {
            return;
        }

        int capacity = Math.Max(needed, _capacity * 2);
        byte* grown = (byte*)_allocator.Allocate((nuint)capacity, 1);
        _allocator.Free(_buffer);
        _buffer = grown;
        _capacity = capacity;
    }

    private void LogOnce(ref bool logged, string call, string reason)
    {
        if (logged)
        {
            return;
        }

        logged = true;
        _log.Warning($"IPlatform.{call} failed in ImGui's clipboard callback; later failures of it aren't logged: {reason}");
    }
}
