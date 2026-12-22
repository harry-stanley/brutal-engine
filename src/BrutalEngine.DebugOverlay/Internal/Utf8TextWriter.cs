using System;
using System.Globalization;
using System.Text;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Builds the overlay's text as NUL-terminated UTF-8 pieces in one buffer it owns, without allocating
/// (docs/design/debug-overlay.md section 5, "Zero allocation in steady frames"). A piece is the text of one widget: the
/// appends since the last <see cref="TryEndPiece"/>, then a NUL byte.
/// </summary>
/// <remarks>
/// <para>
/// Numbers are formatted with <see cref="CultureInfo.InvariantCulture"/> whatever the current culture: a
/// <see cref="double"/> with two decimals (<c>F2</c>), an <see cref="int"/> or a <see cref="long"/> as digits with no
/// group separator.
/// </para>
/// <para>
/// A piece that doesn't fit, its NUL included, is refused whole: <see cref="TryEndPiece"/> returns
/// <see langword="false"/> and the buffer keeps only the pieces before it, so a full buffer never truncates mid-piece.
/// </para>
/// <para>Not thread-safe: use it on one thread. Only the constructor allocates.</para>
/// </remarks>
internal sealed class Utf8TextWriter
{
    private readonly byte[] _buffer;
    private int _length;
    private int _pieceStart;
    private bool _overflow;

    /// <summary>Creates an empty writer over a buffer of its own.</summary>
    /// <param name="capacity">The buffer's size in bytes, NUL bytes included.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below 1.</exception>
    public Utf8TextWriter(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _buffer = new byte[capacity];
    }

    /// <summary>Gets the bytes used: every finished piece with its NUL, plus the open piece's bytes so far.</summary>
    public int Length => _length;

    /// <summary>Gets the buffer's size in bytes.</summary>
    public int Capacity => _buffer.Length;

    /// <summary>Gets the bytes used (<see cref="Length"/>): the finished pieces, each followed by its NUL; for tests.</summary>
    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    /// <summary>Drops every piece, the open one included, so the next append starts at the buffer's start.</summary>
    public void Reset() => (_length, _pieceStart, _overflow) = (0, 0, false);

    /// <summary>Appends UTF-8 text (a <c>u8</c> literal) to the open piece.</summary>
    public void Append(ReadOnlySpan<byte> utf8)
    {
        if (Reserve(utf8.Length, out Span<byte> free))
        {
            utf8.CopyTo(free);
            _length += utf8.Length;
        }
    }

    /// <summary>Appends <paramref name="text"/> as UTF-8 to the open piece; <see langword="null"/> appends nothing.</summary>
    /// <remarks>An unpaired surrogate becomes U+FFFD, as <see cref="Encoding.UTF8"/> encodes it.</remarks>
    public void Append(string? text)
    {
        ReadOnlySpan<char> chars = text;
        if (Reserve(Encoding.UTF8.GetByteCount(chars), out Span<byte> free))
        {
            _length += Encoding.UTF8.GetBytes(chars, free);
        }
    }

    /// <summary>Appends <paramref name="value"/> with two decimals in the invariant culture to the open piece.</summary>
    public void Append(double value) =>
        TakeFormatted(value.TryFormat(Free(), out int written, "F2", CultureInfo.InvariantCulture), written);

    /// <summary>Appends <paramref name="value"/> in the invariant culture to the open piece.</summary>
    public void Append(long value) =>
        TakeFormatted(value.TryFormat(Free(), out int written, default, CultureInfo.InvariantCulture), written);

    /// <summary>Appends <paramref name="value"/> in the invariant culture to the open piece.</summary>
    public void Append(int value) =>
        TakeFormatted(value.TryFormat(Free(), out int written, default, CultureInfo.InvariantCulture), written);

    /// <summary>
    /// Appends <paramref name="value"/>'s time of day in UTC as <c>HH:mm:ss.fff</c> in the invariant culture to the open
    /// piece.
    /// </summary>
    public void AppendUtcTime(DateTimeOffset value) =>
        TakeFormatted(value.ToUniversalTime().TryFormat(Free(), out int written, "HH:mm:ss.fff", CultureInfo.InvariantCulture), written);

    /// <summary>Ends the open piece with a NUL byte, unless some append didn't fit.</summary>
    /// <param name="piece">
    /// The piece's text without its NUL, which follows it in the buffer, valid until the next <see cref="Reset"/>; empty
    /// when refused.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the piece fits; <see langword="false"/> when it was refused, in which case none of it
    /// stays in the buffer and the next piece starts where it did.
    /// </returns>
    public bool TryEndPiece(out ReadOnlySpan<byte> piece)
    {
        // Appends always leave room for the NUL, so only an empty piece in a full buffer lacks it.
        if (_overflow || _length == _buffer.Length)
        {
            (_length, _overflow) = (_pieceStart, false);
            piece = default;
            return false;
        }

        _buffer[_length] = 0;
        piece = _buffer.AsSpan(_pieceStart, _length - _pieceStart);
        _pieceStart = ++_length;
        return true;
    }

    // The free bytes, less the one the piece's NUL needs; empty once the piece has overflowed, so nothing more is written.
    private Span<byte> Free() => _overflow ? default : _buffer.AsSpan(_length, Math.Max(_buffer.Length - _length - 1, 0));

    // Whether count more bytes fit with the piece's NUL; if not, marks the piece overflowed.
    private bool Reserve(int count, out Span<byte> free)
    {
        free = Free();
        _overflow |= count > free.Length;
        return !_overflow;
    }

    // Takes the bytes a TryFormat wrote, or marks the piece overflowed when it didn't fit.
    private void TakeFormatted(bool formatted, int written)
    {
        _overflow |= !formatted;
        _length += formatted ? written : 0;
    }
}
