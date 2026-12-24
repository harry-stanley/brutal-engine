using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Threading;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Packs;

// Reading entries' contents (docs/design/assets.md, section 6, "Reading packs" and step 4 of the reader's checks).
public sealed partial class AssetPack
{
    // The most bytes read per hold of the lock, so that a large read lets other readers in between its chunks. Also the
    // most that one read of a view (PackEntryStream) returns.
    internal const int ChunkSize = 256 * 1024;

    // The entry table's DataCrc32 field.
    private const int DataCrcOffset = 48;

    // Written under _readLock.
    private long _readLockHolds;

    // What a content read gives way to (GiveWay): the view reads waiting for the lock, changed with Interlocked, and how
    // many have got it, written under the lock.
    private int _waitingViews;
    private long _servedViews;

    /// <summary>
    /// Gets how many times reads have taken the lock, for the tests that check a large read releases it between chunks.
    /// A hold inside another one of the same thread isn't counted, nor is one that finds the pack disposed.
    /// </summary>
    internal long ReadLockHolds => _readLockHolds;

    /// <summary>Reads an entry's content, decompressed, into a buffer of exactly its size.</summary>
    /// <param name="index">The entry's index, from 0 to <see cref="EntryCount"/> - 1.</param>
    /// <param name="destination">
    /// Receives the content. Its length must be the entry's <see cref="AssetPackEntry.Length"/>. Its contents are
    /// unspecified when the read fails or throws; nothing outside it is written.
    /// </param>
    /// <returns>
    /// Success, or the first failure, whose message names the pack and the entry: <see cref="ErrorKind.Io"/> when the
    /// pack's stream can't be read or ends before the entry's data does (it threw an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/>, whose <see cref="Exception.HResult"/> is the error's native code);
    /// <see cref="ErrorKind.InvalidData"/> when the stored bytes don't match the entry's <c>DataCrc32</c>, aren't a valid
    /// stream of the entry's compression, end inside it, decompress to more or fewer bytes than
    /// <see cref="AssetPackEntry.Length"/>, or go on after the stream's end. A failure is that read's only: the pack
    /// stays usable.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Safe on any thread, also while others read and while <see cref="Dispose"/> runs. The stored bytes are read under
    /// the pack's lock, at most 256 KiB at a time, and checked and decompressed outside it. The arguments are checked
    /// before the pack's disposal.
    /// </para>
    /// <para>
    /// Before each 256 KiB chunk, the read gives way to the streams of <see cref="OpenContent"/>: when any is waiting for
    /// the lock, it lets one read of one of them go first. So a waiting stream waits for at most one chunk of each
    /// <see cref="ReadContent"/> already running, plus, each time another stream's read goes first, one more chunk of
    /// each <see cref="ReadContent"/> running then. Streams that are read without a pause can't stop a
    /// <see cref="ReadContent"/>.
    /// </para>
    /// <para>
    /// An exception of the pack's stream other than an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/> isn't turned into a failure: it reaches the caller, and the pack stays
    /// usable.
    /// </para>
    /// <para>
    /// Reading an uncompressed entry allocates nothing, unless the read fails, has to wait for the lock or gives way to a
    /// stream, or the pack's own stream allocates. Reading a compressed one allocates an array of
    /// <see cref="AssetPackEntry.StoredLength"/> bytes and the decoder's state.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="EntryCount"/> or more.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/>'s length isn't the entry's <see cref="AssetPackEntry.Length"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The pack is disposed, also when that happens while the read waits for the lock or between two of its chunks.
    /// </exception>
    public Result ReadContent(int index, Span<byte> destination) => ReadUnlessCancelled(index, destination, CancellationToken.None);

    /// <summary>
    /// Reads an entry's content as <see cref="ReadContent"/> does, but doesn't decompress it any more when a token is
    /// cancelled by then.
    /// </summary>
    /// <param name="index">As for <see cref="ReadContent"/>.</param>
    /// <param name="destination">As for <see cref="ReadContent"/>.</param>
    /// <param name="cancellationToken">
    /// Looked at once, between reading and decompressing, so not at all for an uncompressed entry.
    /// </param>
    /// <returns>As for <see cref="ReadContent"/>, or <see cref="ErrorKind.Cancelled"/>.</returns>
    internal Result ReadUnlessCancelled(int index, Span<byte> destination, CancellationToken cancellationToken)
    {
        AssetPackEntry entry = GetEntry(index);
        if (destination.Length != entry.Length)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Name}: entry {index} Length {entry.Length}, but the destination is {destination.Length} bytes"),
                nameof(destination));
        }

        // ReadChunk checks this under the lock; here, it covers an entry with no bytes and saves allocating for nothing.
        ObjectDisposedException.ThrowIf(_stream is null, this);
        if (entry.Compression == PackCompression.None)
        {
            return ReadStored(index, destination);
        }

        // Open checked that StoredLength is at most Array.MaxLength.
        byte[] stored = GC.AllocateUninitializedArray<byte>((int)entry.StoredLength);
        Result read = ReadStored(index, stored);
        return read.IsFailure ? read
            : cancellationToken.IsCancellationRequested ? Fail(ErrorKind.Cancelled, Name, $"entry {index} wasn't decompressed, because that was cancelled")
            : Decompress(index, entry.Compression, stored, destination);
    }

    /// <summary>
    /// Opens a read-only, seekable stream over an uncompressed entry's content, for reading it piece by piece, such as a
    /// long piece of music.
    /// </summary>
    /// <param name="index">The entry's index, from 0 to <see cref="EntryCount"/> - 1.</param>
    /// <returns>
    /// The stream, at position 0, which the caller disposes; or <see cref="ErrorKind.Unsupported"/>, naming the pack, the
    /// entry and its compression, when the entry's <see cref="AssetPackEntry.Compression"/> isn't
    /// <see cref="PackCompression.None"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Safe on any thread. It reads nothing, and allocates the stream. The index is checked before the pack's disposal.
    /// </para>
    /// <para>
    /// <b>Reads.</b> One read takes the pack's lock once and returns at most 256 KiB, so a caller that needs more loops,
    /// as with any <see cref="Stream"/>; at the entry's end or past it, a read returns 0. The bytes go straight into the
    /// caller's buffer, and a read allocates nothing, unless it throws, has to wait for the lock, or the pack's own
    /// stream allocates. The position can be set past the entry's end, but not below 0. The writing members throw
    /// <see cref="NotSupportedException"/>.
    /// </para>
    /// <para>
    /// <b>The bytes aren't checked</b> against the entry's <c>DataCrc32</c>, which covers the whole entry:
    /// <see cref="ReadContent"/> checks it. A read that fails throws the exception of the pack's stream, not a
    /// <see cref="Result"/>: an <see cref="EndOfStreamException"/> for a file that ends early.
    /// </para>
    /// <para>
    /// <b>Threads and disposal.</b> A stream belongs to one reader at a time, but several streams and
    /// <see cref="ReadContent"/> calls can run at once. Disposing a stream closes only that stream. After the pack is
    /// disposed, a stream's reads throw <see cref="ObjectDisposedException"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="EntryCount"/> or more.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The pack is disposed.</exception>
    public Result<Stream> OpenContent(int index)
    {
        ReadOnlySpan<byte> entry = Entry(index);
        ObjectDisposedException.ThrowIf(_stream is null, this);
        var compression = (PackCompression)entry[CompressionOffset];
        if (compression != PackCompression.None)
        {
            return Fail(
                ErrorKind.Unsupported,
                Name,
                $"entry {index} Compression {compression}, but only an uncompressed entry can be read as a stream");
        }

        // Open checked that the entry's bytes lie inside the file and, uncompressed, are Length long.
        return new PackEntryStream(
            this,
            (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[DataOffsetOffset..]),
            (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[LengthOffset..]));
    }

    /// <summary>Fills a view's buffer from a file position, in one hold of the lock; none for an empty buffer.</summary>
    /// <param name="position">The position in the pack's stream. Not used for an empty buffer.</param>
    /// <param name="chunk">Receives the bytes; at most <see cref="ChunkSize"/>, inside the view's entry.</param>
    /// <exception cref="ObjectDisposedException">The pack is disposed.</exception>
    internal void ReadView(long position, Span<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
            return;
        }

        bool nested = _readLock.IsHeldByCurrentThread;
        _ = Interlocked.Increment(ref _waitingViews);
        try
        {
            _readLock.Enter();
        }
        finally
        {
            // Also when the wait is interrupted: a view left in the count would hold up every content read for ever.
            _ = Interlocked.Decrement(ref _waitingViews);
        }

        try
        {
            _servedViews++;
            ReadLocked(position, chunk, nested);
        }
        finally
        {
            _readLock.Exit();
        }
    }

    // Reads all of an entry's stored bytes into stored, which has their length, then checks their CRC outside the lock.
    private Result ReadStored(int index, Span<byte> stored)
    {
        ReadOnlySpan<byte> entry = Entry(index);
        long offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[DataOffsetOffset..]);
        try
        {
            int read = 0;
            while (read < stored.Length)
            {
                Span<byte> chunk = stored.Slice(read, Math.Min(ChunkSize, stored.Length - read));
                ReadChunk(offset + read, chunk);
                read += chunk.Length;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string reason = exception is EndOfStreamException ? "the file ends before the data does" : exception.Message;
            return Fail(
                ErrorKind.Io,
                Name,
                $"entry {index} data (DataOffset {offset}, StoredLength {stored.Length}) can't be read: {reason}",
                exception.HResult);
        }

        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(entry[DataCrcOffset..]);
        uint computedCrc = Crc32.Compute(stored);
        return storedCrc == computedCrc
            ? Result.Success
            : Fail(ErrorKind.InvalidData, Name, $"entry {index} DataCrc32 0x{storedCrc:x8}, expected 0x{computedCrc:x8}");
    }

    // Fills chunk from the file position for a content read, in one hold of the lock, after giving way to a view.
    private void ReadChunk(long position, Span<byte> chunk)
    {
        // The lock is re-entrant, and no view can get it while this thread holds it: giving way would never end.
        bool nested = _readLock.IsHeldByCurrentThread;
        if (!nested)
        {
            GiveWay();
        }

        lock (_readLock)
        {
            ReadLocked(position, chunk, nested);
        }
    }

    // Waits until no view is waiting for the lock, or one has got it since the call. Lock isn't fair: without this, a
    // content read would nearly always take it for its next chunk before a waiting view wakes up. One view and no more,
    // so that views that read without a pause can't hold up a content read for ever. That one view ends the wait of every
    // content read that is giving way, so each of them can read a chunk before the next view gets the lock.
    private void GiveWay()
    {
        long served = Volatile.Read(ref _servedViews);
        var spinner = new SpinWait();
        while (Volatile.Read(ref _waitingViews) != 0 && Volatile.Read(ref _servedViews) == served)
        {
            spinner.SpinOnce();
        }
    }

    // Fills chunk from the file position. The caller holds the lock; nested says that it held it before too.
    private void ReadLocked(long position, Span<byte> chunk, bool nested)
    {
        ObjectDisposedException.ThrowIf(_stream is null, this);

        // A hold inside another one lets nobody in when it ends, so it isn't counted.
        _readLockHolds += nested ? 0 : 1;
        _stream.Position = position;
        _stream.ReadExactly(chunk);
    }

    // Decompresses all of an entry's stored bytes into exactly destination.
    private Result Decompress(int index, PackCompression compression, byte[] stored, Span<byte> destination)
    {
        int length = destination.Length;
        return PackDecoder.Decode(compression, stored, destination, out int consumed, out int written) switch
        {
            OperationStatus.InvalidData =>
                Fail(ErrorKind.InvalidData, Name, $"entry {index} data is not a valid {compression} stream"),
            OperationStatus.NeedMoreData =>
                Fail(ErrorKind.InvalidData, Name, $"entry {index} StoredLength {stored.Length} ends inside its {compression} stream"),
            OperationStatus.DestinationTooSmall =>
                Fail(ErrorKind.InvalidData, Name, $"entry {index} Length {length} is below its decompressed size"),
            _ when written != length =>
                Fail(ErrorKind.InvalidData, Name, $"entry {index} Length {length}, expected {written} (its decompressed size)"),
            _ when consumed != stored.Length =>
                Fail(ErrorKind.InvalidData, Name, $"entry {index} StoredLength {stored.Length}, expected {consumed} (the end of its {compression} stream)"),
            _ => Result.Success,
        };
    }
}
