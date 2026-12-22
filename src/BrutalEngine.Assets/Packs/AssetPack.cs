using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Packs;

/// <summary>
/// An open asset pack: one file of cooked assets in the pack format (docs/design/assets.md, section 6). Opening a pack
/// reads and checks its 64-byte header and its table of contents.
/// </summary>
/// <remarks>
/// <para>
/// <b>Header checks.</b> <see cref="Open(Stream, string)"/> checks, in this order: the stream can seek
/// (<see cref="ErrorKind.Unsupported"/> otherwise) and is at least 64 bytes long; the 8 magic bytes
/// <c>89 42 45 50 4B 0D 0A 1A</c>; <c>FormatVersion</c> 1 (0 is <see cref="ErrorKind.InvalidData"/>, above 1
/// <see cref="ErrorKind.Unsupported"/>); <c>HeaderCrc32</c>, the CRC-32 of bytes 0-59; <c>Flags</c> 0; and the 12
/// reserved bytes 0. The header is read into a stack buffer.
/// </para>
/// <para>
/// <b>Table-of-contents checks.</b> Then, in this order: <c>FileLength</c> equals the stream's length;
/// <c>EntryCount</c> is at most 1,048,576, <c>DependencyCount</c> at most 16,777,216 and <c>PathTableLength</c> at
/// most 67,108,864; <c>TocEnd</c> = 64 + 64 x <c>EntryCount</c> + 16 x <c>DependencyCount</c> +
/// <c>PathTableLength</c>, computed in 64 bits, is at most <c>FileLength</c>; and <c>DataStart</c> is <c>TocEnd</c>
/// rounded up to a multiple of 16 and at most <c>FileLength</c>. Only then is the table of contents allocated, as one
/// array of <c>DataStart</c> - 64 bytes (at most 384 MiB by the limits, and never more than the file), and read:
/// <c>TocCrc32</c> must be the CRC-32 of bytes 64 to <c>TocEnd</c>, and the 0-15 padding bytes from <c>TocEnd</c> to
/// <c>DataStart</c> must be zero.
/// </para>
/// <para>
/// <b>Entry checks.</b> Then each 64-byte entry, in table order, and in this order within an entry: its <c>Id</c> isn't
/// all zero, and is above the previous entry's (ids strictly ascending); its <c>Kind</c> is four ASCII letters or
/// digits (the <see cref="AssetKind"/> character rule); <c>Compression</c> is 0, 1 or 2 (<see cref="PackCompression"/>);
/// the three reserved bytes (entry bytes 21-23) are 0; <c>Length</c>, then <c>StoredLength</c>, is at most
/// <see cref="Array.MaxLength"/> (2,147,483,591), compared as unsigned 64-bit values; <c>DataOffset</c> is
/// <c>DataStart</c> for the first entry and the previous entry's end (its <c>DataOffset</c> + <c>StoredLength</c>)
/// rounded up to a multiple of 16 for a later one, and at most <c>FileLength</c>; <c>StoredLength</c> is at most
/// <c>FileLength</c> - <c>DataOffset</c> (a difference, never a sum a hostile <c>StoredLength</c> could wrap); with
/// <c>Compression</c> 0 <c>Length</c> equals <c>StoredLength</c>, and with Deflate or Brotli it isn't 0;
/// <c>FirstDependency</c> is the sum of the previous entries' <c>DependencyCount</c>, and the entry's
/// <c>DependencyCount</c> is at most the header's <c>DependencyCount</c> - <c>FirstDependency</c>; then each of the
/// entry's dependency ids, in table order, isn't all zero, is above the entry's previous dependency id (strictly
/// ascending), and isn't the entry's own <c>Id</c>; then <c>PathLength</c> is at most 1,024; <c>PathOffset</c> is the
/// sum of the previous entries' <c>PathLength</c>; <c>PathLength</c> is at most the header's <c>PathTableLength</c> -
/// <c>PathOffset</c>; and, unless <c>PathLength</c> is 0 (no path), the path's bytes are strict UTF-8 (invalid
/// sequences, overlong forms and encoded surrogates fail) and the path is normalised:
/// <see cref="VfsPath.TryParse"/> of <c>res://</c> and the path succeeds, and its <see cref="VfsPath.RelativePath"/>
/// equals the path. That limit makes 1,018 bytes the longest path that passes, because <see cref="VfsPath"/>'s
/// 1,024-byte limit counts the 6 bytes of <c>res://</c>.
/// </para>
/// <para>
/// <b>Table totals.</b> After the last entry, in this order: the sum of the entries' <c>DependencyCount</c> equals the
/// header's <c>DependencyCount</c>, and the sum of their <c>PathLength</c> the header's <c>PathTableLength</c>, so no
/// dependency id or path byte is unused; and the last entry's data ends at <c>FileLength</c> (with no entries,
/// <c>DataStart</c> equals <c>FileLength</c>). <c>DataCrc32</c> isn't checked at open: <see cref="ReadContent"/> checks
/// it, and that compressed data decompresses to exactly <c>Length</c> bytes.
/// </para>
/// <para>
/// <b>Path rules.</b> Last, the paths are sorted ordinally (by UTF-16 code unit, ties by entry index) into the path
/// index <see cref="TryFindPath"/> searches, and checked in that order: no two paths are equal, and no path is a
/// directory prefix of another (<c>a</c> and <c>a/b</c>; <c>ab</c> and <c>a/b</c> pass). For each path in that order,
/// an equal next path is reported before a path inside it, and the first such path in that order is the one named:
/// <c>game.bepack: entry 7 Path "a/b" is also entry 2's Path</c>, or
/// <c>game.bepack: entry 2 Path "a" is a directory prefix of entry 5's Path "a/b"</c>.
/// </para>
/// <para>
/// Every failure other than the two <see cref="ErrorKind.Unsupported"/> ones is <see cref="ErrorKind.InvalidData"/>.
/// The first failed check is reported, and its message starts with the pack's <see cref="Name"/> and names the
/// field, for example <c>game.bepack: FormatVersion 0</c> or <c>game.bepack: TocEnd 4160 is past FileLength 4096</c>.
/// An entry's failure also names the entry's index: <c>game.bepack: entry 12 DataOffset 4096, expected 4112</c>.
/// Raw bytes (magic, kind, reserved and padding bytes), <c>Flags</c> and CRCs are written in hexadecimal with a
/// <c>0x</c> prefix (<c>0x01</c>); counts, offsets, lengths, indexes and codes such as <c>Compression</c> in decimal.
/// </para>
/// <para>
/// <b>Memory.</b> Opening allocates the table of contents, as one array; the dependency ids, decoded once into one
/// array; each path's string, decoded once; one array of references to those strings, one per entry; and the path
/// index, one array of entry indexes. Checking the paths allocates temporary strings too. <see cref="GetEntry"/>,
/// <see cref="GetDependencies"/>, <see cref="TryFind"/> and <see cref="TryFindPath"/> allocate nothing,
/// <see cref="OpenContent"/> the stream it returns, and <see cref="ReadContent"/> only for a compressed entry or a
/// failure (see its remarks).
/// </para>
/// <para>
/// <b>Ownership.</b> The pack owns the stream it is opened with and closes it in <see cref="Dispose"/>. A pack is
/// never partly opened: when opening fails, by a failed <see cref="Result{T}"/> or an exception, the stream is
/// disposed and no pack is returned.
/// </para>
/// <para>
/// <b>Thread safety.</b> <see cref="Name"/>, <see cref="EntryCount"/>, <see cref="GetEntry"/>,
/// <see cref="GetDependencies"/>, <see cref="TryFind"/> and <see cref="TryFindPath"/> read only what opening read, which
/// never changes, so they may be called from any thread, and keep answering after <see cref="Dispose"/>.
/// <see cref="ReadContent"/> and <see cref="OpenContent"/> may be called from any thread too. Content reads and the
/// streams of <see cref="OpenContent"/> share the pack's one stream, and each takes the pack's lock for at most 256 KiB
/// at a time, so other reads can get in between a large one's chunks. <see cref="Dispose"/> may be called from any
/// thread, any number of times. It takes the same lock, so a read in progress finishes its chunk first; its next chunk,
/// every later read, and <see cref="OpenContent"/> then throw <see cref="ObjectDisposedException"/>.
/// </para>
/// </remarks>
public sealed partial class AssetPack : IDisposable
{
    // The header's size and its fields' offsets (docs/design/assets.md, section 6, the header table).
    private const int HeaderSize = 64;
    private const int MagicSize = 8;
    private const int FormatVersionOffset = 8;
    private const int FlagsOffset = 12;
    private const int FileLengthOffset = 16;
    private const int EntryCountOffset = 24;
    private const int DependencyCountOffset = 28;
    private const int PathTableLengthOffset = 32;
    private const int TocCrcOffset = 36;
    private const int DataStartOffset = 40;
    private const int ReservedOffset = 48;
    private const int HeaderCrcOffset = 60;

    // The table of contents: entry and dependency id sizes, the count limits, and the data alignment.
    private const ulong EntrySize = 64;
    private const ulong DependencySize = 16;
    private const uint MaxEntryCount = 1_048_576;
    private const uint MaxDependencyCount = 16_777_216;
    private const uint MaxPathTableLength = 67_108_864;
    private const ulong DataAlignment = 16;

    // Field offsets within an entry (docs/design/assets.md, section 6, the entry table).
    private const int KindOffset = 16;
    private const int CompressionOffset = 20;
    private const int EntryReservedOffset = 21;
    private const int DataOffsetOffset = 24;
    private const int StoredLengthOffset = 32;
    private const int LengthOffset = 40;
    private const int FirstDependencyOffset = 52;
    private const int EntryDependencyCountOffset = 56;
    private const int PathLengthOffset = 58;
    private const int PathOffsetOffset = 60;
    private const int KindSize = 4;

    // An entry's PathLength limit, in bytes.
    private const int MaxPathLength = 1024;

    // The only format version this reader reads.
    private const uint SupportedFormatVersion = 1;

    // Decodes paths as strict UTF-8: invalid sequences, overlongs and encoded surrogates throw instead of becoming
    // U+FFFD. Immutable after construction.
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Every entry's dependency ids, in table order, decoded at open.
    private readonly AssetId[] _dependencies;

    // Every entry's path, decoded at open; null for an entry with none.
    private readonly string?[] _paths;

    // The path index: the indexes of the entries with a path, sorted by path, ordinally.
    private readonly int[] _pathOrder;

    // Guards _stream: its position, and closing it.
    private readonly Lock _readLock = new();

    // Null once disposed.
    private Stream? _stream;

    private AssetPack(Stream stream, string name, ReadOnlyMemory<byte> tableOfContents, AssetId[] dependencies, string?[] paths, int[] pathOrder)
    {
        _stream = stream;
        Name = name;
        EntryCount = paths.Length;
        TableOfContents = tableOfContents;
        _dependencies = dependencies;
        _paths = paths;
        _pathOrder = pathOrder;
    }

    // 89 42 45 50 4B 0D 0A 1A: "\x89BEPK\r\n\x1a".
    private static ReadOnlySpan<byte> Magic => [0x89, 0x42, 0x45, 0x50, 0x4B, 0x0D, 0x0A, 0x1A];

    /// <summary>The name used in messages: the path's text for a pack opened through a file system, else the name given.</summary>
    public string Name { get; }

    /// <summary>The number of entries in the pack: the header's <c>EntryCount</c>, at most 1,048,576.</summary>
    public int EntryCount { get; }

    // Bytes 64 to TocEnd: the entries, the dependency ids and the paths, as read and checked against TocCrc32.
    internal ReadOnlyMemory<byte> TableOfContents { get; }

    /// <summary>Opens the pack at a path of a virtual file system and checks its header and table of contents.</summary>
    /// <param name="files">The file system to open the pack through.</param>
    /// <param name="path">The path of the pack. Its text (<see cref="VfsPath.ToString"/>) becomes <see cref="Name"/>.</param>
    /// <returns>
    /// The open pack; the error of <see cref="VirtualFileSystem.OpenRead"/> unchanged when the file can't be opened
    /// (<see cref="ErrorKind.NotFound"/> for a missing file); or the first failed check, as
    /// <see cref="Open(Stream, string)"/> reports it.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="IOException">Reading the pack failed. The stream is disposed.</exception>
    public static Result<AssetPack> Open(VirtualFileSystem files, VfsPath path)
    {
        ArgumentNullException.ThrowIfNull(files);
        Result<Stream> opened = files.OpenRead(path);
        return opened.TryGetValue(out Stream? stream) ? Open(stream, path.ToString()) : opened.Error;
    }

    /// <summary>
    /// Opens a pack from a stream and checks its header and table of contents, reading from the stream's start
    /// whatever its position.
    /// </summary>
    /// <param name="stream">
    /// The pack's bytes. The pack takes ownership: the stream is disposed when the pack is, and when opening fails.
    /// </param>
    /// <param name="name">The name used in messages, for example the file name.</param>
    /// <returns>
    /// The open pack, or the first failed check (see the type's remarks): <see cref="ErrorKind.Unsupported"/> for a
    /// stream that can't seek or a <c>FormatVersion</c> above 1, otherwise <see cref="ErrorKind.InvalidData"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="stream"/> or <paramref name="name"/> is <see langword="null"/>. A stream given with a
    /// <see langword="null"/> name is disposed.
    /// </exception>
    /// <exception cref="IOException">Reading the pack failed. The stream is disposed.</exception>
    public static Result<AssetPack> Open(Stream stream, string name)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (name is null)
        {
            stream.Dispose();
            throw new ArgumentNullException(nameof(name));
        }

        Result<AssetPack> pack;
        try
        {
            pack = Read(stream, name);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        if (pack.IsFailure)
        {
            stream.Dispose();
        }

        return pack;
    }

    /// <summary>Returns an entry of the pack's entry table.</summary>
    /// <param name="index">The entry's index, from 0 to <see cref="EntryCount"/> - 1. Entries are in id order.</param>
    /// <returns>
    /// The entry, built from the table of contents read at open. Allocates nothing, and keeps answering after
    /// <see cref="Dispose"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="EntryCount"/> or more.
    /// </exception>
    public AssetPackEntry GetEntry(int index)
    {
        // Open checked every field read here: the id, the kind's characters, the compression code and both lengths
        // (at most Array.MaxLength, so they fit a long).
        ReadOnlySpan<byte> entry = Entry(index);
        return new AssetPackEntry
        {
            Id = AssetId.ReadBytes(entry),
            Kind = AssetKind.FromValue(BinaryPrimitives.ReadUInt32LittleEndian(entry[KindOffset..])),
            Compression = (PackCompression)entry[CompressionOffset],
            Length = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[LengthOffset..]),
            StoredLength = (long)BinaryPrimitives.ReadUInt64LittleEndian(entry[StoredLengthOffset..]),
            Path = _paths[index],
        };
    }

    /// <summary>Returns the ids an entry depends on.</summary>
    /// <param name="index">The entry's index, from 0 to <see cref="EntryCount"/> - 1.</param>
    /// <returns>
    /// The entry's dependency ids, strictly ascending, none all zero and none the entry's own id; empty for an entry
    /// with none. An id need not be in this pack. The span views the ids decoded at open. Allocates nothing, and keeps
    /// answering after <see cref="Dispose"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative, or <see cref="EntryCount"/> or more.
    /// </exception>
    public ReadOnlySpan<AssetId> GetDependencies(int index)
    {
        // Open checked that the range lies inside the dependency table, so inside _dependencies.
        ReadOnlySpan<byte> entry = Entry(index);
        int first = (int)BinaryPrimitives.ReadUInt32LittleEndian(entry[FirstDependencyOffset..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(entry[EntryDependencyCountOffset..]);
        return _dependencies.AsSpan(first, count);
    }

    /// <summary>Finds the entry with an id, by binary search over the entry table.</summary>
    /// <param name="id">The id to find. <c>default(AssetId)</c> is never found.</param>
    /// <param name="index">The entry's index when found; -1 otherwise.</param>
    /// <returns>
    /// <see langword="true"/> when the pack has an entry with <paramref name="id"/>. Allocates nothing, and keeps
    /// answering after <see cref="Dispose"/>.
    /// </returns>
    public bool TryFind(AssetId id, out int index)
    {
        // Open checked that the ids are strictly ascending.
        ReadOnlySpan<byte> entries = TableOfContents.Span;
        int low = 0;
        int high = EntryCount - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            int order = AssetId.ReadBytes(entries[(middle * (int)EntrySize)..]).CompareTo(id);
            if (order == 0)
            {
                index = middle;
                return true;
            }

            if (order < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        index = -1;
        return false;
    }

    /// <summary>Finds the entry with a path, by binary search over the path index built at open.</summary>
    /// <param name="path">
    /// The path to find, relative to <c>res://</c> as <see cref="AssetPackEntry.Path"/> holds it, for example
    /// <c>textures/hero.png</c>. Compared ordinally, so case-sensitive; only a whole path matches.
    /// </param>
    /// <param name="index">The entry's index when found; -1 otherwise.</param>
    /// <returns>
    /// <see langword="true"/> when an entry has <paramref name="path"/> as its <see cref="AssetPackEntry.Path"/>. An
    /// entry with no path is never found, so the empty string never is. Allocates nothing, and keeps answering after
    /// <see cref="Dispose"/>, as <see cref="GetEntry"/> does.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public bool TryFindPath(string path, out int index)
    {
        ArgumentNullException.ThrowIfNull(path);
        int found = LowerBound(_paths, _pathOrder, path);
        if (found < _pathOrder.Length && string.Equals(_paths[_pathOrder[found]], path, StringComparison.Ordinal))
        {
            index = _pathOrder[found];
            return true;
        }

        index = -1;
        return false;
    }

    /// <summary>
    /// Closes the pack's stream, after the chunk that a <see cref="ReadContent"/> or a stream of
    /// <see cref="OpenContent"/> is reading on another thread, if any. Calling it again does nothing.
    /// </summary>
    public void Dispose()
    {
        lock (_readLock)
        {
            Stream? stream = _stream;
            _stream = null;
            stream?.Dispose();
        }
    }

    // The 64 bytes of entry index, after the range check every entry member makes.
    private ReadOnlySpan<byte> Entry(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, EntryCount);
        return TableOfContents.Span.Slice(index * (int)EntrySize, (int)EntrySize);
    }

    // Reads and checks the header, then the table of contents, in the documented order. Returns the pack, or the
    // first failed check.
    private static Result<AssetPack> Read(Stream stream, string name)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        Result headerRead = ReadHeader(stream, name, header);
        if (headerRead.TryGetError(out EngineError error))
        {
            return error;
        }

        Result<int> layout = CheckLayout(header, stream.Length, name);
        if (!layout.TryGetValue(out int tocEnd))
        {
            return layout.Error;
        }

        // CheckLayout proved DataStart: TocEnd rounded up to 16, at most 402,653,248 by the limits and within the file.
        byte[] table = new byte[RoundUpToData((ulong)tocEnd) - HeaderSize];
        stream.Position = HeaderSize;
        stream.ReadExactly(table);
        Result tableRead = CheckTable(header, table, tocEnd, name);
        if (tableRead.TryGetError(out error))
        {
            return error;
        }

        int entryCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[EntryCountOffset..]);
        string?[] paths = new string?[entryCount];
        Result entriesRead = CheckEntries(header, table, paths, name);
        if (entriesRead.TryGetError(out error))
        {
            return error;
        }

        Result<int[]> indexed = IndexPaths(paths, name);
        if (!indexed.TryGetValue(out int[]? pathOrder))
        {
            return indexed.Error;
        }

        // At most 16,777,216 by the limit.
        int dependencyCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[DependencyCountOffset..]);
        AssetId[] dependencies = ReadDependencies(table.AsSpan(entryCount * (int)EntrySize), dependencyCount);
        return new AssetPack(stream, name, table.AsMemory(0, tocEnd - HeaderSize), dependencies, paths, pathOrder);
    }

    // Reads the header from the stream's start into header and runs the header checks in the documented order.
    private static Result ReadHeader(Stream stream, string name, Span<byte> header)
    {
        if (!stream.CanSeek)
        {
            return Fail(ErrorKind.Unsupported, name, $"the stream can't seek; a pack is read with seeks");
        }

        long length = stream.Length;
        if (length < HeaderSize)
        {
            return Fail(ErrorKind.InvalidData, name, $"length {length}, shorter than the {HeaderSize}-byte header");
        }

        stream.Position = 0;
        stream.ReadExactly(header);

        ReadOnlySpan<byte> magic = Magic;
        for (int i = 0; i < MagicSize; i++)
        {
            if (header[i] != magic[i])
            {
                return Fail(ErrorKind.InvalidData, name, $"Magic byte {i} is 0x{header[i]:x2}, expected 0x{magic[i]:x2}");
            }
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[FormatVersionOffset..]);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, name, $"FormatVersion 0");
        }

        if (version > SupportedFormatVersion)
        {
            return Fail(
                ErrorKind.Unsupported,
                name,
                $"pack format {version} is newer than this runtime reads ({SupportedFormatVersion}); update the engine or re-cook with its cooker");
        }

        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(header[HeaderCrcOffset..]);
        uint computedCrc = Crc32.Compute(header[..HeaderCrcOffset]);
        if (storedCrc != computedCrc)
        {
            return Fail(ErrorKind.InvalidData, name, $"HeaderCrc32 0x{storedCrc:x8}, expected 0x{computedCrc:x8}");
        }

        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header[FlagsOffset..]);
        if (flags != 0)
        {
            return Fail(ErrorKind.InvalidData, name, $"Flags 0x{flags:x8}, expected 0");
        }

        int reserved = header[ReservedOffset..HeaderCrcOffset].IndexOfAnyExcept((byte)0);
        if (reserved >= 0)
        {
            int offset = ReservedOffset + reserved;
            return Fail(ErrorKind.InvalidData, name, $"reserved byte {offset} is 0x{header[offset]:x2}, expected 0");
        }

        return Result.Success;
    }

    // Checks FileLength, the count limits, TocEnd and DataStart against each other and the stream's length, before
    // anything is allocated. Returns TocEnd.
    private static Result<int> CheckLayout(ReadOnlySpan<byte> header, long length, string name)
    {
        ulong fileLength = BinaryPrimitives.ReadUInt64LittleEndian(header[FileLengthOffset..]);
        if (fileLength != (ulong)length)
        {
            return Fail(ErrorKind.InvalidData, name, $"FileLength {fileLength}, expected {length} (the stream's length)");
        }

        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(header[EntryCountOffset..]);
        if (entryCount > MaxEntryCount)
        {
            return Fail(ErrorKind.InvalidData, name, $"EntryCount {entryCount} is above the limit {MaxEntryCount}");
        }

        uint dependencyCount = BinaryPrimitives.ReadUInt32LittleEndian(header[DependencyCountOffset..]);
        if (dependencyCount > MaxDependencyCount)
        {
            return Fail(ErrorKind.InvalidData, name, $"DependencyCount {dependencyCount} is above the limit {MaxDependencyCount}");
        }

        uint pathTableLength = BinaryPrimitives.ReadUInt32LittleEndian(header[PathTableLengthOffset..]);
        if (pathTableLength > MaxPathTableLength)
        {
            return Fail(ErrorKind.InvalidData, name, $"PathTableLength {pathTableLength} is above the limit {MaxPathTableLength}");
        }

        ulong tocEnd = HeaderSize + (EntrySize * entryCount) + (DependencySize * dependencyCount) + pathTableLength;
        if (tocEnd > fileLength)
        {
            return Fail(ErrorKind.InvalidData, name, $"TocEnd {tocEnd} is past FileLength {fileLength}");
        }

        ulong dataStart = BinaryPrimitives.ReadUInt64LittleEndian(header[DataStartOffset..]);
        ulong expectedDataStart = RoundUpToData(tocEnd);
        if (dataStart != expectedDataStart)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"DataStart {dataStart}, expected {expectedDataStart} (TocEnd {tocEnd} rounded up to {DataAlignment})");
        }

        if (dataStart > fileLength)
        {
            return Fail(ErrorKind.InvalidData, name, $"DataStart {dataStart} is past FileLength {fileLength}");
        }

        // At most 402,653,248 by the limits above.
        return (int)tocEnd;
    }

    // Checks TocCrc32 over bytes 64 to TocEnd, then the padding up to DataStart. table holds bytes 64 to DataStart.
    private static Result CheckTable(ReadOnlySpan<byte> header, ReadOnlySpan<byte> table, int tocEnd, string name)
    {
        int tocLength = tocEnd - HeaderSize;
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(header[TocCrcOffset..]);
        uint computedCrc = Crc32.Compute(table[..tocLength]);
        if (storedCrc != computedCrc)
        {
            return Fail(ErrorKind.InvalidData, name, $"TocCrc32 0x{storedCrc:x8}, expected 0x{computedCrc:x8}");
        }

        int padding = table[tocLength..].IndexOfAnyExcept((byte)0);
        if (padding >= 0)
        {
            byte value = table[tocLength + padding];
            return Fail(ErrorKind.InvalidData, name, $"padding byte {tocEnd + padding} is 0x{value:x2}, expected 0");
        }

        return Result.Success;
    }

    // Checks each entry, in table order, in the documented order, then the table totals, and decodes each entry's
    // path into paths, which has one element per entry. table starts with the entries, followed by the dependency
    // ids and the path table.
    private static Result CheckEntries(ReadOnlySpan<byte> header, ReadOnlySpan<byte> table, string?[] paths, string name)
    {
        int entryCount = paths.Length;
        ulong fileLength = BinaryPrimitives.ReadUInt64LittleEndian(header[FileLengthOffset..]);
        uint dependencyTotal = BinaryPrimitives.ReadUInt32LittleEndian(header[DependencyCountOffset..]);
        ReadOnlySpan<byte> dependencyIds = table[(entryCount * (int)EntrySize)..];

        // CheckLayout proved the path table, at most 67,108,864 bytes, ends at TocEnd, inside table.
        int pathTableLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[PathTableLengthOffset..]);
        ReadOnlySpan<byte> pathTable = dependencyIds.Slice((int)dependencyTotal * (int)DependencySize, pathTableLength);

        // default(AssetId) is below every id that isn't all zero, so entry 0 needs no special case. Nor does its
        // DataOffset: DataStart is a multiple of 16, so rounding it up keeps it.
        AssetId previous = default;
        ulong dataEnd = BinaryPrimitives.ReadUInt64LittleEndian(header[DataStartOffset..]);
        uint dependencySum = 0;
        int pathSum = 0;
        for (int index = 0; index < entryCount; index++)
        {
            ReadOnlySpan<byte> entry = table.Slice(index * (int)EntrySize, (int)EntrySize);
            var id = AssetId.ReadBytes(entry);
            Result entryRead = CheckEntry(entry, id, previous, index, name);
            if (entryRead.IsSuccess)
            {
                entryRead = CheckData(entry, RoundUpToData(dataEnd), fileLength, index, name);
            }

            if (entryRead.IsSuccess)
            {
                entryRead = CheckDependencies(entry, id, dependencyIds, dependencySum, dependencyTotal, index, name);
            }

            if (entryRead.IsSuccess)
            {
                entryRead = CheckPath(entry, pathTable, pathSum, index, name, out paths[index]);
            }

            if (entryRead.IsFailure)
            {
                return entryRead;
            }

            // CheckData proved DataOffset + StoredLength is at most FileLength, CheckDependencies that the sum stays
            // at most the header's DependencyCount, and CheckPath that the path sum stays at most PathTableLength.
            previous = id;
            dataEnd = BinaryPrimitives.ReadUInt64LittleEndian(entry[DataOffsetOffset..])
                + BinaryPrimitives.ReadUInt64LittleEndian(entry[StoredLengthOffset..]);
            dependencySum += BinaryPrimitives.ReadUInt16LittleEndian(entry[EntryDependencyCountOffset..]);
            pathSum += BinaryPrimitives.ReadUInt16LittleEndian(entry[PathLengthOffset..]);
        }

        if (dependencySum != dependencyTotal)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"the entries' DependencyCount sum {dependencySum}, expected {dependencyTotal} (the header's DependencyCount)");
        }

        if (pathSum != pathTableLength)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"the entries' PathLength sum {pathSum}, expected {pathTableLength} (the header's PathTableLength)");
        }

        if (dataEnd == fileLength)
        {
            return Result.Success;
        }

        return entryCount == 0
            ? Fail(ErrorKind.InvalidData, name, $"DataStart {dataEnd} with no entries, expected FileLength {fileLength}")
            : Fail(ErrorKind.InvalidData, name, $"entry {entryCount - 1} data ends at {dataEnd}, expected FileLength {fileLength}");
    }

    // Checks one entry's id, kind, compression, reserved bytes and lengths, in that order.
    private static Result CheckEntry(ReadOnlySpan<byte> entry, AssetId id, AssetId previous, int index, string name)
    {
        if (id.IsNone)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} Id is all zero");
        }

        if (id <= previous)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} Id {id}, expected above entry {index - 1}'s Id {previous}");
        }

        // Each byte as the character it is in a code; a byte of 0x80 or more is a character outside the rule too.
        ReadOnlySpan<byte> kind = entry.Slice(KindOffset, KindSize);
        ReadOnlySpan<char> code = [(char)kind[0], (char)kind[1], (char)kind[2], (char)kind[3]];
        if (!AssetKind.TryFromCode(code, out _))
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"entry {index} Kind bytes 0x{kind[0]:x2} 0x{kind[1]:x2} 0x{kind[2]:x2} 0x{kind[3]:x2}, expected four ASCII letters or digits");
        }

        byte compression = entry[CompressionOffset];
        if (compression > (byte)PackCompression.Brotli)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} Compression {compression}, expected 0, 1 or 2");
        }

        int reserved = entry[EntryReservedOffset..DataOffsetOffset].IndexOfAnyExcept((byte)0);
        if (reserved >= 0)
        {
            int offset = EntryReservedOffset + reserved;
            return Fail(ErrorKind.InvalidData, name, $"entry {index} reserved byte {offset} is 0x{entry[offset]:x2}, expected 0");
        }

        Result length = CheckLength(entry, LengthOffset, "Length", index, name);
        return length.IsFailure ? length : CheckLength(entry, StoredLengthOffset, "StoredLength", index, name);
    }

    // Checks that the entry's 64-bit length field at offset is at most Array.MaxLength, as an unsigned value.
    private static Result CheckLength(ReadOnlySpan<byte> entry, int offset, string field, int index, string name)
    {
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(entry[offset..]);
        return value > (ulong)Array.MaxLength
            ? Fail(ErrorKind.InvalidData, name, $"entry {index} {field} {value} is above the limit {Array.MaxLength}")
            : Result.Success;
    }

    // Checks DataOffset against expectedOffset and FileLength, StoredLength against the bytes after DataOffset, then
    // Length against StoredLength and the compression, in that order.
    private static Result CheckData(ReadOnlySpan<byte> entry, ulong expectedOffset, ulong fileLength, int index, string name)
    {
        ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(entry[DataOffsetOffset..]);
        if (offset != expectedOffset)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} DataOffset {offset}, expected {expectedOffset}");
        }

        if (offset > fileLength)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} DataOffset {offset} is past FileLength {fileLength}");
        }

        // A difference, which can't wrap now that DataOffset is at most FileLength; never DataOffset + StoredLength.
        ulong available = fileLength - offset;
        ulong storedLength = BinaryPrimitives.ReadUInt64LittleEndian(entry[StoredLengthOffset..]);
        if (storedLength > available)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"entry {index} StoredLength {storedLength}, expected at most {available} (FileLength {fileLength} - DataOffset {offset})");
        }

        ulong length = BinaryPrimitives.ReadUInt64LittleEndian(entry[LengthOffset..]);
        byte compression = entry[CompressionOffset];
        if (compression == (byte)PackCompression.None && length != storedLength)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"entry {index} Length {length}, expected {storedLength} (StoredLength, with Compression 0)");
        }

        return compression != (byte)PackCompression.None && length == 0
            ? Fail(ErrorKind.InvalidData, name, $"entry {index} Length 0, expected above 0 with Compression {compression}")
            : Result.Success;
    }

    // Checks FirstDependency against the previous entries' sum, the entry's range against the header's
    // DependencyCount, then each of its ids in table order: not all zero, above the previous one, not the entry's own.
    private static Result CheckDependencies(
        ReadOnlySpan<byte> entry,
        AssetId id,
        ReadOnlySpan<byte> dependencyIds,
        uint expectedFirst,
        uint total,
        int index,
        string name)
    {
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(entry[FirstDependencyOffset..]);
        if (first != expectedFirst)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} FirstDependency {first}, expected {expectedFirst}");
        }

        // Every earlier range was inside the table, so their sum, first, is at most total and the difference can't wrap.
        uint count = BinaryPrimitives.ReadUInt16LittleEndian(entry[EntryDependencyCountOffset..]);
        if (count > total - first)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"entry {index} DependencyCount {count}, expected at most {total - first} (the header's DependencyCount {total} - FirstDependency {first})");
        }

        // default(AssetId) is below every id that isn't all zero, so the first id needs no special case.
        AssetId previous = default;
        for (int d = 0; d < (int)count; d++)
        {
            // At most 16 x 16,777,216 bytes in, by the limit.
            var dependency = AssetId.ReadBytes(dependencyIds[(((int)first + d) * (int)DependencySize)..]);
            if (dependency.IsNone)
            {
                return Fail(ErrorKind.InvalidData, name, $"entry {index} dependency {d} Id is all zero");
            }

            if (dependency <= previous)
            {
                return Fail(
                    ErrorKind.InvalidData,
                    name,
                    $"entry {index} dependency {d} Id {dependency}, expected above dependency {d - 1}'s Id {previous}");
            }

            if (dependency == id)
            {
                return Fail(ErrorKind.InvalidData, name, $"entry {index} dependency {d} Id {dependency} is the entry's own Id");
            }

            previous = dependency;
        }

        return Result.Success;
    }

    // Checks PathLength against the limit, PathOffset against the previous entries' sum, the range against the path
    // table, then decodes the path as strict UTF-8 and checks that it is normalised, in that order. path is the
    // decoded path, or null for a PathLength of 0 or a failure.
    private static Result CheckPath(ReadOnlySpan<byte> entry, ReadOnlySpan<byte> pathTable, int expectedOffset, int index, string name, out string? path)
    {
        path = null;
        int length = BinaryPrimitives.ReadUInt16LittleEndian(entry[PathLengthOffset..]);
        if (length > MaxPathLength)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} PathLength {length} is above the limit {MaxPathLength}");
        }

        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[PathOffsetOffset..]);
        if (offset != (uint)expectedOffset)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} PathOffset {offset}, expected {expectedOffset}");
        }

        // Every earlier range was inside the table, so their sum, offset, is at most its length: no wrap.
        int available = pathTable.Length - expectedOffset;
        if (length > available)
        {
            return Fail(
                ErrorKind.InvalidData,
                name,
                $"entry {index} PathLength {length}, expected at most {available} (PathTableLength {pathTable.Length} - PathOffset {offset})");
        }

        if (length == 0)
        {
            return Result.Success;
        }

        string text;
        try
        {
            text = _strictUtf8.GetString(pathTable.Slice(expectedOffset, length));
        }
        catch (DecoderFallbackException)
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} Path bytes are not valid UTF-8");
        }

        // Normalised means VfsPath leaves it unchanged (docs/design/assets.md, section 6, the "Path table" bullet).
        if (!VfsPath.TryParse("res://" + text, out VfsPath parsed) || !string.Equals(parsed.RelativePath, text, StringComparison.Ordinal))
        {
            return Fail(ErrorKind.InvalidData, name, $"entry {index} Path \"{text}\" is not a normalised res:// path");
        }

        path = text;
        return Result.Success;
    }

    // Builds the path index: the indexes of the entries with a path, sorted by path ordinally, ties by index. Then
    // walks it in that order and, for each path, checks that the next path isn't equal to it, then that no path
    // starts with it and "/": a binary search for that prefix, because paths such as "a-b" sort between "a" and "a/b".
    private static Result<int[]> IndexPaths(string?[] paths, string name)
    {
        int count = 0;
        foreach (string? path in paths)
        {
            count += path is null ? 0 : 1;
        }

        int[] order = new int[count];
        int next = 0;
        for (int index = 0; index < paths.Length; index++)
        {
            if (paths[index] is not null)
            {
                order[next++] = index;
            }
        }

        Array.Sort(order, (a, b) =>
        {
            int byPath = paths[a].AsSpan().SequenceCompareTo(paths[b]);
            return byPath != 0 ? byPath : a.CompareTo(b);
        });

        // A path is at most 1,024 bytes, so at most 1,024 UTF-16 characters; one more for the "/".
        Span<char> directory = stackalloc char[MaxPathLength + 1];
        for (int k = 0; k < order.Length; k++)
        {
            string path = paths[order[k]]!;
            if (k + 1 < order.Length && string.Equals(paths[order[k + 1]], path, StringComparison.Ordinal))
            {
                return Fail(ErrorKind.InvalidData, name, $"entry {order[k + 1]} Path \"{path}\" is also entry {order[k]}'s Path");
            }

            path.CopyTo(directory);
            directory[path.Length] = '/';
            ReadOnlySpan<char> prefix = directory[..(path.Length + 1)];
            int child = LowerBound(paths, order, prefix);
            if (child < order.Length && paths[order[child]].AsSpan().StartsWith(prefix, StringComparison.Ordinal))
            {
                return Fail(
                    ErrorKind.InvalidData,
                    name,
                    $"entry {order[k]} Path \"{path}\" is a directory prefix of entry {order[child]}'s Path \"{paths[order[child]]}\"");
            }
        }

        return order;
    }

    // The first position in order whose path is at or after key, ordinally; order.Length when none is.
    private static int LowerBound(string?[] paths, int[] order, ReadOnlySpan<char> key)
    {
        int low = 0;
        int high = order.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (paths[order[middle]].AsSpan().SequenceCompareTo(key) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    // Decodes the dependency table's count ids, which open has checked.
    private static AssetId[] ReadDependencies(ReadOnlySpan<byte> ids, int count)
    {
        var dependencies = new AssetId[count];
        for (int i = 0; i < count; i++)
        {
            dependencies[i] = AssetId.ReadBytes(ids[(i * (int)DependencySize)..]);
        }

        return dependencies;
    }

    private static ulong RoundUpToData(ulong offset) => (offset + DataAlignment - 1) & ~(DataAlignment - 1);

    // "<pack name>: <detail>", formatted with the invariant culture.
    private static EngineError Fail(ErrorKind kind, string name, FormattableString detail, int nativeCode = 0) =>
        new(kind, string.Create(CultureInfo.InvariantCulture, $"{name}: {detail.ToString(CultureInfo.InvariantCulture)}"), nativeCode);
}
