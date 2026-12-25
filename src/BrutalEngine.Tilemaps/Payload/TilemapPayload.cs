using System;
using System.Diagnostics;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps.Payload;

/// <summary>
/// The name of a record, or of a field in it, in a map payload's messages: <c>layers[3].name</c>, or <c>map.properties</c>
/// for what the map itself has.
/// </summary>
/// <param name="Table">The record's table.</param>
/// <param name="Index">The record's index in it, from 0; -1 for the map, which is a record of no table.</param>
/// <param name="Field">What of the record is meant; empty for the whole record.</param>
/// <remarks>Making one costs nothing: the text is put together by <see cref="ToString"/>, so only for a failure.</remarks>
internal readonly record struct RecordName(TilemapTable Table, int Index, string Field)
{
    /// <summary>Names something of the map itself, whose fields are in the header.</summary>
    /// <param name="field">What of the map is meant.</param>
    /// <returns>The name.</returns>
    public static RecordName Map(string field) => new(default, -1, field);

    /// <summary>The error for a broken rule of this record or field.</summary>
    /// <param name="problem">The value and what is allowed: numbers and names of tables, never text of the payload.</param>
    /// <returns><see cref="ErrorKind.InvalidData"/> with the name before the problem.</returns>
    public EngineError Invalid(FormattableString problem) =>
        new(ErrorKind.InvalidData, string.Create(CultureInfo.InvariantCulture, $"map payload: {this}: {problem}"));

    /// <summary>The name as messages show it: the table in lower camel case, the index and the field.</summary>
    /// <returns>The text.</returns>
    public override string ToString()
    {
        if (Index < 0)
        {
            return $"map.{Field}";
        }

        string table = Table.ToString();
        string record = string.Create(CultureInfo.InvariantCulture, $"{char.ToLowerInvariant(table[0])}{table.AsSpan(1)}[{Index}]");
        return Field.Length == 0 ? record : $"{record}.{Field}";
    }
}

/// <summary>A cooked map payload whose header was read, as its tables' records.</summary>
/// <remarks>
/// It views the payload's bytes, so it is used while a load runs and not kept. Only the header was checked: what a record
/// holds is for the one who reads it. No member allocates.
/// </remarks>
internal readonly ref struct TilemapPayload
{
    private readonly ReadOnlySpan<byte> _bytes;
    private readonly TilemapHeader _header;

    /// <summary>Views a payload.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <param name="header">The header that <see cref="TilemapHeader.Read"/> gave for exactly these bytes.</param>
    public TilemapPayload(ReadOnlySpan<byte> payload, scoped in TilemapHeader header)
    {
        _bytes = payload;
        _header = header;
    }

    /// <summary>The payload's header.</summary>
    public TilemapHeader Header => _header;

    /// <summary>The bytes of all texts, which <see cref="TilemapStrings"/> reads. They aren't checked.</summary>
    public ReadOnlySpan<byte> Strings => _bytes.Slice(_header.Offset(TilemapTable.Strings), _header.Count(TilemapTable.Strings));

    /// <summary>The bytes of one record.</summary>
    /// <param name="table">The record's table.</param>
    /// <param name="index">
    /// The record's index, from 0 and below the table's count. Another one is the caller's mistake and stops a debug build;
    /// a release build gives other bytes of the payload or throws <see cref="ArgumentOutOfRangeException"/>.
    /// </param>
    /// <returns>Exactly the record, <see cref="TilemapHeader.RecordSize"/> bytes.</returns>
    public ReadOnlySpan<byte> Record(TilemapTable table, int index)
    {
        Debug.Assert((uint)index < (uint)_header.Count(table), "The record is in its table.");
        int size = TilemapHeader.RecordSize(table);
        return _bytes.Slice(_header.Offset(table) + (size * index), size);
    }
}
