using System;
using System.IO;

namespace BrutalEngine.Assets.Packs;

/// <summary>
/// A read-only, seekable view of one uncompressed entry of an open pack, as <see cref="AssetPack.OpenContent"/> returns
/// it. It holds a position and no data: each read goes to the pack's stream, under the pack's lock.
/// </summary>
/// <remarks>
/// <para>
/// A view belongs to one reader at a time: its members aren't synchronised with each other. Several views of one pack,
/// and the pack's other members, can be used at once.
/// </para>
/// <para>
/// Disposing a view closes only the view: its members then throw <see cref="ObjectDisposedException"/>, except the
/// three <c>Can</c> properties, which are <see langword="false"/>, <see cref="Flush"/>, the writing members, which
/// always throw <see cref="NotSupportedException"/>, and the inherited <c>ReadAsync</c> overloads, which throw it on a
/// closed view. Disposing the pack makes the view's reads throw <see cref="ObjectDisposedException"/>, the ones that
/// would return 0 included.
/// </para>
/// <para>
/// The members declared here allocate nothing, unless one throws, a read has to wait for the pack's lock, or the pack's
/// own stream allocates. The inherited ones, such as the asynchronous reads, may allocate.
/// </para>
/// </remarks>
internal sealed class PackEntryStream : Stream
{
    private readonly AssetPack _pack;

    // The entry's DataOffset.
    private readonly long _start;
    private readonly long _length;

    // Relative to _start; from 0 up, past _length included.
    private long _position;
    private bool _closed;

    /// <summary>Makes a view at position 0.</summary>
    /// <param name="pack">The pack that holds the entry. The view doesn't own it.</param>
    /// <param name="start">The entry's first byte in the pack's stream.</param>
    /// <param name="length">The entry's size in bytes, which ends inside the pack's stream.</param>
    public PackEntryStream(AssetPack pack, long start, long length)
    {
        _pack = pack;
        _start = start;
        _length = length;
    }

    /// <inheritdoc/>
    public override bool CanRead => !_closed;

    /// <inheritdoc/>
    public override bool CanSeek => !_closed;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <summary>Gets the entry's size in bytes.</summary>
    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return _length;
        }
    }

    /// <summary>Gets or sets the position in the entry. It may be past the entry's end, where reads return 0.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is negative.</exception>
    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            return _position;
        }

        set
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <summary>Reads the entry's next bytes, in one hold of the pack's lock.</summary>
    /// <param name="buffer">Receives the bytes. Its contents are unspecified when the read throws.</param>
    /// <returns>
    /// The number of bytes read: the size of <paramref name="buffer"/>, but at most 256 KiB and at most what is left of
    /// the entry; 0 at its end or past it.
    /// </returns>
    /// <remarks>
    /// The bytes aren't checked. An exception of the pack's stream reaches the caller, and leaves the position where it was.
    /// </remarks>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        int count = (int)Math.Min(Math.Min(buffer.Length, AssetPack.ChunkSize), Math.Max(_length - _position, 0));
        _pack.ReadView(_start + _position, buffer[..count]);
        _position += count;
        return count;
    }

    /// <inheritdoc cref="Read(Span{byte})"/>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Reads the entry's next byte, as <see cref="Read(Span{byte})"/> does.</summary>
    /// <returns>The byte; -1 at the entry's end or past it.</returns>
    public override int ReadByte()
    {
        byte value = 0;
        return Read(new Span<byte>(ref value)) == 0 ? -1 : value;
    }

    /// <summary>Moves the position to <paramref name="offset"/> bytes from <paramref name="origin"/>.</summary>
    /// <param name="offset">The distance in bytes, negative to go back.</param>
    /// <param name="origin">Where to count from: the entry's start, the position, or the entry's end.</param>
    /// <returns>The new position, which may be past the entry's end.</returns>
    /// <exception cref="IOException">
    /// The new position would be negative, or above <see cref="long.MaxValue"/>. The position stays as it was.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="origin"/> isn't a <see cref="SeekOrigin"/> value.</exception>
    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        long from = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, "Not a SeekOrigin value."),
        };

        // from is 0 or above, so a sum past long.MaxValue wraps to a negative number.
        long position = unchecked(from + offset);
        if (position < 0)
        {
            throw new IOException("The seek would move before the entry's start, or past the largest position.");
        }

        _position = position;
        return position;
    }

    /// <summary>Does nothing: a view has nothing to write.</summary>
    public override void Flush()
    {
    }

    /// <summary>Not supported: a view is read-only.</summary>
    /// <param name="value">Not used.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void SetLength(long value) => throw ReadOnly();

    /// <summary>Not supported: a view is read-only.</summary>
    /// <param name="buffer">Not used.</param>
    /// <param name="offset">Not used.</param>
    /// <param name="count">Not used.</param>
    /// <exception cref="NotSupportedException">Always.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw ReadOnly();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        _closed = true;
        base.Dispose(disposing);
    }

    private static NotSupportedException ReadOnly() => new("A view of a pack entry is read-only.");
}
