using System;
using System.Buffers.Binary;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps.Payload;

/// <summary>Records of one table that are next to each other.</summary>
/// <param name="First">The index of the first one; 0 when there are none.</param>
/// <param name="Count">How many there are.</param>
internal readonly record struct TableRange(int First, int Count);

/// <summary>
/// Checks the ranges that name records of one table of a map payload, so that no record has two owners and none is left
/// over (docs/design/tilemaps.md, section 7).
/// </summary>
/// <remarks>
/// <para>
/// A small file could otherwise name the same records again and again, and so grow into gigabytes. The ranges are given in
/// the order of their owners: first the map's, then those of each table's records, the tables in the order of
/// <see cref="TilemapTable"/> and each by index. So for <see cref="TilemapTable.Properties"/> come the map, the tilesets,
/// tile infos, Wang sets, layers, levels and objects, and for <see cref="TilemapTable.Objects"/> the tile infos, then the
/// layers.
/// </para>
/// <para>
/// One instance is for one table, and <see cref="Finish"/> comes after the last owner. It changes as it goes on, so it's
/// kept in a variable and passed by reference. Not thread-safe. Only a failure allocates, for its message.
/// </para>
/// </remarks>
internal struct TableRanges
{
    private readonly TilemapTable _table;
    private readonly int _count;

    // The first record that has no owner: all before it have one.
    private int _next;

    /// <summary>Starts at a table's first record.</summary>
    /// <param name="table">The table whose records the ranges name.</param>
    /// <param name="count">The number of its records.</param>
    public TableRanges(TilemapTable table, int count)
    {
        _table = table;
        _count = count;
    }

    /// <summary>
    /// Checks one range by itself, for a reader that doesn't see all owners of the table. Whether it shares records with
    /// another range is left to <see cref="Next"/>.
    /// </summary>
    /// <param name="table">The table whose records the range names.</param>
    /// <param name="count">The number of its records.</param>
    /// <param name="firstAndCount">
    /// The payload's bytes from the range on: its first index and its count, 8 bytes together. What follows them isn't read.
    /// </param>
    /// <param name="maxCount">The most records the owner may have.</param>
    /// <param name="owner">The field that holds the range, for a message.</param>
    /// <returns>
    /// The range, or the first failed check's error, which is <see cref="ErrorKind.InvalidData"/> and names
    /// <paramref name="owner"/>. The checks, in order: the count is at most <paramref name="maxCount"/>; the range ends
    /// inside the table; an empty one starts at 0.
    /// </returns>
    public static Result<TableRange> CheckInside(TilemapTable table, int count, ReadOnlySpan<byte> firstAndCount, int maxCount, in RecordName owner)
    {
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(firstAndCount);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(firstAndCount[sizeof(uint)..]);
        if (length > maxCount)
        {
            return owner.Invalid($"count {length}, expected 0 to {maxCount}");
        }

        // 64-bit, because the end of a range of two 32-bit numbers can wrap to a place inside the table.
        long end = (long)first + length;
        if (end > count)
        {
            return owner.Invalid($"first {first} and count {length} end at {end}, expected at most {count}, the number of {table}");
        }

        return length == 0 && first != 0
            ? owner.Invalid($"first {first}, expected 0 for a count of 0")
            : new TableRange((int)first, (int)length);
    }

    /// <summary>Checks the range of the next owner.</summary>
    /// <param name="firstAndCount">The range's bytes, as for <see cref="CheckInside"/>.</param>
    /// <param name="maxCount">The most records the owner may have.</param>
    /// <param name="owner">The field that holds the range, for a message.</param>
    /// <returns>
    /// The range, or an error as from <see cref="CheckInside"/>, whose checks come first. After them, a range that isn't
    /// empty starts at the first record that no earlier range holds.
    /// </returns>
    /// <remarks>A failure changes nothing.</remarks>
    public Result<TableRange> Next(ReadOnlySpan<byte> firstAndCount, int maxCount, in RecordName owner)
    {
        Result<TableRange> inside = CheckInside(_table, _count, firstAndCount, maxCount, owner);
        if (!inside.TryGetValue(out TableRange range) || range.Count == 0)
        {
            return inside;
        }

        if (range.First != _next)
        {
            return owner.Invalid($"first {range.First}, expected {_next}, the first record that has no owner");
        }

        _next += range.Count;
        return range;
    }

    /// <summary>Checks, after the last owner, that every record of the table has one.</summary>
    /// <returns>Success, or <see cref="ErrorKind.InvalidData"/> naming the first record that no range holds.</returns>
    public readonly Result Finish() => _next == _count
        ? Result.Success
        : new RecordName(_table, _next, string.Empty).Invalid($"no owner, expected one for each of the {_count} records");
}
