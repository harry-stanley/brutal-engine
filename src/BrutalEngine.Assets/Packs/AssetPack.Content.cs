using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Packs;

// Reading entries' contents (docs/design/assets.md, section 6, "Reading packs" and step 4 of the reader's checks).
public sealed partial class AssetPack
{
    // The most bytes read per hold of the lock, so that a large read lets other readers in between its chunks.
    private const int ChunkSize = 256 * 1024;

    // The entry table's DataCrc32 field.
    private const int DataCrcOffset = 48;

    // Written under _readLock.
    private long _readLockHolds;

    /// <summary>Gets how many times reads have taken the lock, for the tests that check a large read releases it between chunks.</summary>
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
    /// Reading an uncompressed entry allocates nothing, unless the read fails, has to wait for the lock, or the pack's
    /// own stream allocates. Reading a compressed one allocates an array of <see cref="AssetPackEntry.StoredLength"/>
    /// bytes and the decoder's state.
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
    public Result ReadContent(int index, Span<byte> destination)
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
        return read.IsSuccess ? Decompress(index, entry.Compression, stored, destination) : read;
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

    // Fills chunk from the file position, in one hold of the lock.
    private void ReadChunk(long position, Span<byte> chunk)
    {
        // The lock is re-entrant: a hold inside another one lets nobody in when it ends, so it isn't counted.
        bool nested = _readLock.IsHeldByCurrentThread;
        lock (_readLock)
        {
            ObjectDisposedException.ThrowIf(_stream is null, this);
            _readLockHolds += nested ? 0 : 1;
            _stream.Position = position;
            _stream.ReadExactly(chunk);
        }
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
