using System;

namespace BrutalEngine.Input;

/// <summary>
/// The text of one frame: UTF-8 bytes up to a fixed number. Text that doesn't fit is cut between two characters, and the rest
/// of the frame's text is dropped with it. Not thread-safe. Only the constructor allocates.
/// </summary>
/// <param name="capacity">The most bytes a frame has.</param>
internal sealed class FrameText(int capacity)
{
    private readonly byte[] _bytes = new byte[capacity];
    private int _length;
    private bool _isCut;

    /// <summary>The most bytes that a frame's text can have.</summary>
    public int Capacity => _bytes.Length;

    /// <summary>The text so far. Valid until the next <see cref="Clear"/>.</summary>
    public ReadOnlySpan<byte> Bytes => _bytes.AsSpan(0, _length);

    /// <summary>The number of frames whose text was cut.</summary>
    public long CutCount { get; private set; }

    /// <summary>Starts a frame without text.</summary>
    public void Clear()
    {
        _length = 0;
        _isCut = false;
    }

    /// <summary>Adds text, or as many whole characters of it as fit. Does nothing after a cut in the same frame.</summary>
    /// <param name="utf8">The text. Copied.</param>
    public void Append(ReadOnlySpan<byte> utf8)
    {
        if (_isCut)
        {
            return;
        }

        int length = Math.Min(utf8.Length, _bytes.Length - _length);
        if (length < utf8.Length)
        {
            _isCut = true;
            CutCount++;

            // The byte after the cut has to start a character. The others of one look like 10xxxxxx.
            while (length > 0 && (utf8[length] & 0b1100_0000) == 0b1000_0000)
            {
                length--;
            }
        }

        utf8[..length].CopyTo(_bytes.AsSpan(_length));
        _length += length;
    }
}
