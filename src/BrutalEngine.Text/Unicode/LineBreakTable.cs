using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Text.Unicode;

/// <summary>
/// The line-break data of every code point, in unmanaged memory (docs/design/text.md, section 6, "The UAX #14 subset",
/// which describes the file it's read from).
/// </summary>
/// <remarks>
/// <para>
/// Ownership: whoever calls <see cref="Load"/> disposes the table, before its allocator. A free that the allocator
/// refuses is dropped, so an owner that needs to know observes its own allocator, as for <c>FreeTypeMemory</c>.
/// </para>
/// <para>Thread safety: a loaded table never changes, so any thread may read it until it's disposed.</para>
/// </remarks>
internal sealed unsafe class LineBreakTable : IDisposable
{
    private const int HeaderSize = 16;
    private const int BlockShift = 7;
    private const int BlockSize = 1 << BlockShift;
    private const int NumberCount = 0x110000 / BlockSize;

    private readonly INativeAllocator _allocator;

    // The file without its header: NumberCount block numbers of one byte, then the blocks.
    private byte* _content;

    private LineBreakTable(INativeAllocator allocator) => _allocator = allocator;

    /// <summary>Opens the file that <c>tools/unicode/make-line-break-table.cs</c> made, a resource of this assembly.</summary>
    /// <returns>The file, which the caller disposes; null when the assembly doesn't hold it.</returns>
    internal static Stream? OpenFile() =>
        typeof(LineBreakTable).Assembly.GetManifestResourceStream("BrutalEngine.Text.Unicode.LineBreak.bin");

    /// <summary>Checks a table's file and copies it into unmanaged memory.</summary>
    /// <param name="allocator">Where the memory comes from.</param>
    /// <param name="file">The file, at its start; it must know its length. Null is a file that is missing.</param>
    /// <returns>
    /// The table; or <see cref="ErrorKind.InvalidData"/>, with nothing left allocated, when the file is missing or its
    /// magic, its format, the 0 behind its Unicode version, its length, its CRC-32 or a block number is wrong. The first
    /// of these, in this order, is the one the message names, except that a file shorter than the header is refused for
    /// its length. The version itself isn't checked: it only says which data the table was made from.
    /// </returns>
    /// <remarks>
    /// Throws what <paramref name="allocator"/> throws when it has no memory, and leaves nothing allocated. No managed
    /// copy of the file is made: what is checked is the memory that <see cref="Get"/> reads.
    /// </remarks>
    internal static Result<LineBreakTable> Load(INativeAllocator allocator, Stream? file)
    {
        if (file is null)
        {
            return Refuse($"the Text assembly doesn't hold the file");
        }

        if (file.Length < HeaderSize)
        {
            return Refuse($"length {file.Length}, expected at least the header's {HeaderSize}");
        }

        Span<byte> header = stackalloc byte[HeaderSize];
        file.ReadExactly(header);
        if (!header.StartsWith("BELB"u8))
        {
            return Refuse($"magic 0x{BinaryPrimitives.ReadUInt32BigEndian(header):X8}, expected 0x42454C42 (BELB)");
        }

        ushort format = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        if (format != 1)
        {
            return Refuse($"format {format}, expected 1");
        }

        if (header[9] != 0)
        {
            return Refuse($"byte {header[9]} behind the Unicode version, expected 0");
        }

        int blockCount = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        int size = NumberCount + (blockCount * BlockSize);
        if (file.Length != HeaderSize + size)
        {
            return Refuse($"length {file.Length}, expected {HeaderSize + size} for a block count of {blockCount}");
        }

        LineBreakTable table = new(allocator);
        bool isValid = false;
        try
        {
            // Sound: the block is new, has size bytes and lives until Dispose, which the span doesn't outlive.
            table._content = (byte*)allocator.Allocate((nuint)size, 1);
            Span<byte> content = new(table._content, size);
            file.ReadExactly(content);

            uint expected = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            uint actual = Crc32(content);
            if (actual != expected)
            {
                return Refuse($"CRC-32 0x{actual:X8}, expected 0x{expected:X8}");
            }

            // A file that was made wrongly has a right CRC, and Get would read behind the memory.
            for (int i = 0; i < NumberCount; i++)
            {
                if (content[i] >= blockCount)
                {
                    return Refuse($"block number {content[i]} for U+{i * BlockSize:X4}, expected one below the block count, {blockCount}");
                }
            }

            isValid = true;
            return table;
        }
        finally
        {
            if (!isValid)
            {
                table.Dispose();
            }
        }
    }

    /// <summary>Returns what the line-break rules ask of a character: two reads, no branch and no allocation.</summary>
    /// <param name="codePoint">
    /// A code point, 0 to 0x10FFFF, surrogates included. <b>The caller checks it.</b> Only a debug build asserts it: with
    /// another value a release build reads outside the table's memory, which returns anything or ends the process.
    /// </param>
    /// <returns>The character's properties.</returns>
    /// <remarks>The table isn't disposed yet, which is the caller's to know as well.</remarks>
    internal LineBreakProperties Get(int codePoint)
    {
        Debug.Assert((uint)codePoint <= 0x10FFFF, "Not a code point.");
        Debug.Assert(_content != null, "The table is disposed.");

        // Sound for a code point: the first index is below NumberCount, and Load checked that the memory holds a block for
        // every number in it, so the second is inside that block.
        int number = _content[codePoint >> BlockShift];
        return new LineBreakProperties(_content[NumberCount + (number << BlockShift) + (codePoint & (BlockSize - 1))]);
    }

    /// <summary>Frees the table's memory. Doesn't throw when the allocator refuses that.</summary>
    public void Dispose()
    {
        if (_content == null)
        {
            return;
        }

        // Sound: the memory came from this allocator, and nothing else frees it.
        byte* content = _content;
        _content = null;
        try
        {
            _allocator.Free(content);
        }
        catch (Exception)
        {
            // The owner's allocator knows (see the remarks).
        }
    }

    private static EngineError Refuse(FormattableString problem) =>
        new(ErrorKind.InvalidData, "LineBreak.bin: " + FormattableString.Invariant(problem) + ".");

    // The CRC-32 of zlib and PNG, over a table of 256 entries that only this one call needs.
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        Span<uint> entries = stackalloc uint[256];
        for (int i = 0; i < entries.Length; i++)
        {
            uint entry = (uint)i;
            for (int bit = 0; bit < 8; bit++)
            {
                entry = (entry & 1) != 0 ? (entry >> 1) ^ 0xEDB8_8320 : entry >> 1;
            }

            entries[i] = entry;
        }

        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc = entries[(byte)(crc ^ value)] ^ (crc >> 8);
        }

        return ~crc;
    }
}
