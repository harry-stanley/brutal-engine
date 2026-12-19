using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Packs;

/// <summary>
/// An open asset pack: one file of cooked assets in the pack format (docs/design/assets.md, section 6). Opening a pack
/// reads and checks its 64-byte header.
/// </summary>
/// <remarks>
/// <para>
/// <b>Header checks.</b> <see cref="Open(Stream, string)"/> checks, in this order: the stream can seek
/// (<see cref="ErrorKind.Unsupported"/> otherwise) and is at least 64 bytes long; the 8 magic bytes
/// <c>89 42 45 50 4B 0D 0A 1A</c>; <c>FormatVersion</c> 1 (0 is <see cref="ErrorKind.InvalidData"/>, above 1
/// <see cref="ErrorKind.Unsupported"/>); <c>HeaderCrc32</c>, the CRC-32 of bytes 0-59; <c>Flags</c> 0; and the 12
/// reserved bytes 0. Every other failure is <see cref="ErrorKind.InvalidData"/>. The first failed check is reported,
/// and its message starts with the pack's <see cref="Name"/> and names the field, for example
/// <c>game.bepack: FormatVersion 0</c>. The header is read into a stack buffer.
/// </para>
/// <para>
/// <b>Ownership.</b> The pack owns the stream it is opened with and closes it in <see cref="Dispose"/>. A pack is
/// never partly opened: when opening fails, by a failed <see cref="Result{T}"/> or an exception, the stream is
/// disposed and no pack is returned.
/// </para>
/// <para>
/// <b>Thread safety.</b> <see cref="Name"/> and <see cref="EntryCount"/> never change, and <see cref="Dispose"/> may be
/// called from any thread, any number of times.
/// </para>
/// </remarks>
public sealed class AssetPack : IDisposable
{
    // The header's size and its fields' offsets (docs/design/assets.md, section 6, the header table).
    private const int HeaderSize = 64;
    private const int MagicSize = 8;
    private const int FormatVersionOffset = 8;
    private const int FlagsOffset = 12;
    private const int EntryCountOffset = 24;
    private const int ReservedOffset = 48;
    private const int HeaderCrcOffset = 60;

    // The only format version this reader reads.
    private const uint SupportedFormatVersion = 1;

    // Null once disposed.
    private Stream? _stream;

    private AssetPack(Stream stream, string name, int entryCount)
    {
        _stream = stream;
        Name = name;
        EntryCount = entryCount;
    }

    // 89 42 45 50 4B 0D 0A 1A: "\x89BEPK\r\n\x1a".
    private static ReadOnlySpan<byte> Magic => [0x89, 0x42, 0x45, 0x50, 0x4B, 0x0D, 0x0A, 0x1A];

    /// <summary>The name used in messages: the path's text for a pack opened through a file system, else the name given.</summary>
    public string Name { get; }

    /// <summary>The number of entries the header's <c>EntryCount</c> field declares.</summary>
    /// <remarks>
    /// Opening checks only the header rules in the type's remarks: <c>FileLength</c> and the format's count limits
    /// (at most 1,048,576 entries) are not checked. The field is an unsigned 32-bit value read as an
    /// <see cref="int"/>, so a header count above <see cref="int.MaxValue"/> reads as a negative value: the count
    /// limits belong with the table-of-contents checks (#718), which this reader doesn't make yet.
    /// </remarks>
    public int EntryCount { get; }

    /// <summary>Opens the pack at a path of a virtual file system and checks its header.</summary>
    /// <param name="files">The file system to open the pack through.</param>
    /// <param name="path">The path of the pack. Its text (<see cref="VfsPath.ToString"/>) becomes <see cref="Name"/>.</param>
    /// <returns>
    /// The open pack; the error of <see cref="VirtualFileSystem.OpenRead"/> unchanged when the file can't be opened
    /// (<see cref="ErrorKind.NotFound"/> for a missing file); or the header check's error, as
    /// <see cref="Open(Stream, string)"/> reports it.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="IOException">Reading the header failed. The stream is disposed.</exception>
    public static Result<AssetPack> Open(VirtualFileSystem files, VfsPath path)
    {
        ArgumentNullException.ThrowIfNull(files);
        Result<Stream> opened = files.OpenRead(path);
        return opened.TryGetValue(out Stream? stream) ? Open(stream, path.ToString()) : opened.Error;
    }

    /// <summary>Opens a pack from a stream and checks its header, reading from the stream's start whatever its position.</summary>
    /// <param name="stream">
    /// The pack's bytes. The pack takes ownership: the stream is disposed when the pack is, and when opening fails.
    /// </param>
    /// <param name="name">The name used in messages, for example the file name.</param>
    /// <returns>
    /// The open pack, or the first failed header check (see the type's remarks): <see cref="ErrorKind.Unsupported"/>
    /// for a stream that can't seek or a <c>FormatVersion</c> above 1, otherwise <see cref="ErrorKind.InvalidData"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="stream"/> or <paramref name="name"/> is <see langword="null"/>. A stream given with a
    /// <see langword="null"/> name is disposed.
    /// </exception>
    /// <exception cref="IOException">Reading the header failed. The stream is disposed.</exception>
    public static Result<AssetPack> Open(Stream stream, string name)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (name is null)
        {
            stream.Dispose();
            throw new ArgumentNullException(nameof(name));
        }

        Result<int> header;
        try
        {
            header = ReadHeader(stream, name);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        if (!header.TryGetValue(out int entryCount))
        {
            stream.Dispose();
            return header.Error;
        }

        return new AssetPack(stream, name, entryCount);
    }

    /// <summary>Closes the pack's stream. Calling it again does nothing.</summary>
    public void Dispose() => Interlocked.Exchange(ref _stream, null)?.Dispose();

    // Reads the header from the stream's start and runs the checks in the documented order. Returns EntryCount, or
    // the first failed check.
    private static Result<int> ReadHeader(Stream stream, string name)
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

        Span<byte> header = stackalloc byte[HeaderSize];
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

        // Not checked against its limit (1,048,576), so a count above int.MaxValue casts to a negative int.
        // TODO(#718): check the count limits and FileLength with the table of contents.
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(header[EntryCountOffset..]);
    }

    // "<pack name>: <detail>", formatted with the invariant culture.
    private static EngineError Fail(ErrorKind kind, string name, FormattableString detail) =>
        new(kind, string.Create(CultureInfo.InvariantCulture, $"{name}: {detail.ToString(CultureInfo.InvariantCulture)}"));
}
