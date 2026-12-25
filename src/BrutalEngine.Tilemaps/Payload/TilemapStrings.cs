using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Text.Unicode;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps.Payload;

/// <summary>
/// The texts of one map payload, each checked and decoded once, however often it is named (docs/design/tilemaps.md,
/// section 7).
/// </summary>
/// <remarks>One instance is for one load of one payload. Not thread-safe.</remarks>
internal sealed class TilemapStrings
{
    private const int MaxBytes = 65_536;

    // By offset and length. The hash of a tuple differs from process to process, so no file can choose references that all
    // have the same one.
    private readonly Dictionary<(int Offset, int Length), string> _texts = [];

    /// <summary>Reads the text that a record names.</summary>
    /// <param name="payload">The payload, the same one for every call.</param>
    /// <param name="reference">
    /// The payload's bytes from the reference on: the text's offset in the string table and its length in bytes, 8 bytes
    /// together. What follows them isn't read.
    /// </param>
    /// <param name="minBytes">The least length allowed: 1 for a name, 0 for a text that may be empty.</param>
    /// <param name="owner">The field that holds the reference, for a message.</param>
    /// <returns>
    /// The text, the same object for the same offset and length, or the first failed check's error, which is
    /// <see cref="ErrorKind.InvalidData"/> and names <paramref name="owner"/>. The checks, in order:
    /// <list type="number">
    /// <item>The length is <paramref name="minBytes"/> to 65,536.</item>
    /// <item>The text ends inside the string table. For an empty text its offset does.</item>
    /// <item>The bytes are UTF-8. Half a character isn't. U+0000 is allowed.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// A failure changes nothing: reading the refused text again fails again. A text that was read
    /// before is returned without allocating.
    /// </remarks>
    public Result<string> Read(in TilemapPayload payload, ReadOnlySpan<byte> reference, int minBytes, in RecordName owner)
    {
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(reference);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(reference[sizeof(uint)..]);
        if (length < minBytes || length > MaxBytes)
        {
            return owner.Invalid($"length {length}, expected {minBytes} to {MaxBytes}");
        }

        // 64-bit, because the end of a text of two 32-bit numbers can wrap to a place inside the table.
        ReadOnlySpan<byte> table = payload.Strings;
        long end = (long)offset + length;
        if (end > table.Length)
        {
            return owner.Invalid($"length {length} from offset {offset} ends at {end}, expected at most {table.Length}, the size of the string table");
        }

        if (length == 0)
        {
            return string.Empty;
        }

        var key = ((int)offset, (int)length);
        if (_texts.TryGetValue(key, out string? text))
        {
            return text;
        }

        ReadOnlySpan<byte> bytes = table.Slice((int)offset, (int)length);
        if (!Utf8.IsValid(bytes))
        {
            return owner.Invalid($"length {length} from offset {offset} has bytes that aren't valid UTF-8");
        }

        text = Encoding.UTF8.GetString(bytes);
        _texts.Add(key, text);
        return text;
    }
}
