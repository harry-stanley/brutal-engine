using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps.Payload;

/// <summary>
/// The checked fixed part of a cooked map payload, kind <c>TMAP</c> version 1 (docs/design/tilemaps.md, section 7). The
/// tables follow it, in the order of <see cref="TilemapTable"/>.
/// </summary>
/// <remarks>
/// The payload is little-endian, whatever the machine is. A header from <see cref="Read"/> fits its payload: every table
/// is inside it, and nothing is after them. What the tables hold isn't checked here, nor whether the tileset source is
/// one of the asset's dependencies. Immutable; any thread may use it. No member allocates, except <see cref="Read"/> for a
/// failure's message.
/// </remarks>
internal readonly struct TilemapHeader
{
    /// <summary>The size of the fixed part in bytes, and so the offset of the first table.</summary>
    internal const int Size = 112;

    // The offsets of the fields; Version is at 0.
    private const int FlagsOffset = 2;
    private const int OrientationOffset = 4;
    private const int StaggerAxisOffset = 5;
    private const int StaggerIndexOffset = 6;
    private const int ChunkShiftOffset = 7;
    private const int TileWidthOffset = 8;
    private const int TileHeightOffset = 10;
    private const int HexSideLengthOffset = 12;
    private const int ReservedShortOffset = 14;
    private const int BackgroundColorOffset = 16;
    private const int ParallaxOriginXOffset = 20;
    private const int ParallaxOriginYOffset = 24;
    private const int ReservedIntOffset = 28;
    private const int TilesetSourceOffset = 32;
    private const int CountsOffset = 48;
    private const int MapPropertyFirstOffset = 96;
    private const int MapPropertyCountOffset = 100;
    private const int ReservedLongOffset = 104;

    private const int SupportedVersion = 1;
    private const int WorldFlag = 1;
    private const int LastReservedOrientation = 3;
    private const int ChunkShift = 5;
    private const int MaxTileSize = 4_096;
    private const int TableCount = 12;

    private readonly TableValues _counts;
    private readonly TableValues _offsets;

    private TilemapHeader(in TableValues counts, in TableValues offsets)
    {
        _counts = counts;
        _offsets = offsets;
    }

    /// <summary>Whether the payload is an LDtk world, which has levels and no chunks.</summary>
    public bool IsWorld { get; init; }

    /// <summary>The width of the grid's cells in texels, 1 to 4,096.</summary>
    public int TileWidth { get; init; }

    /// <summary>The height of the grid's cells in texels, 1 to 4,096.</summary>
    public int TileHeight { get; init; }

    /// <summary>The background colour, <c>0xRRGGBBAA</c>; 0 for none.</summary>
    public uint BackgroundColor { get; init; }

    /// <summary>The parallax origin in texels, finite.</summary>
    public Vector2 ParallaxOrigin { get; init; }

    /// <summary>The world whose tilesets an LDtk level uses; none for a map with its own tilesets.</summary>
    public AssetId TilesetSource { get; init; }

    /// <summary>The map's first property in <see cref="TilemapTable.Properties"/>; 0 when it has none.</summary>
    public int MapPropertyFirst { get; init; }

    /// <summary>The number of the map's properties.</summary>
    public int MapPropertyCount { get; init; }

    private static ReadOnlySpan<int> RecordSizes => [80, 40, 32, 12, 8, 80, 4_112, 64, 64, 8, 32, 1];

    private static ReadOnlySpan<uint> MaxCounts =>
        [256, 1_048_576, 4_096, 1_048_576, 1_048_576, 4_096, 262_144, 4_096, 2_097_152, 16_777_216, 4_194_304, 67_108_864];

    /// <summary>The number of records in a table; for <see cref="TilemapTable.Strings"/>, of bytes.</summary>
    /// <param name="table">The table.</param>
    /// <returns>The number, inside the table's range.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="table"/> isn't a table, which is the caller's mistake.</exception>
    public int Count(TilemapTable table) => _counts[(int)table];

    /// <summary>Where a table starts, from the payload's start.</summary>
    /// <param name="table">The table.</param>
    /// <returns>The offset in bytes. An empty table's is that of the next one, or the payload's length.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="table"/> isn't a table, which is the caller's mistake.</exception>
    public int Offset(TilemapTable table) => _offsets[(int)table];

    /// <summary>The size of a table's records in bytes; for <see cref="TilemapTable.Strings"/>, 1.</summary>
    /// <param name="table">The table.</param>
    /// <returns>The size.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="table"/> isn't a table, which is the caller's mistake.</exception>
    internal static int RecordSize(TilemapTable table) => RecordSizes[(int)table];

    /// <summary>Checks the fixed part of a whole payload and its length, and reads it.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The header, or the first failed check's error. Its message names the field, its value and what is allowed. The
    /// checks, in order, each <see cref="ErrorKind.InvalidData"/> unless it says otherwise:
    /// <list type="number">
    /// <item>The payload is at least as long as the fixed part.</item>
    /// <item>The version is 1; a newer one is <see cref="ErrorKind.Unsupported"/>.</item>
    /// <item>No flag but the world's is set.</item>
    /// <item>The orientation is 0, orthogonal; 1 to 3 are <see cref="ErrorKind.Unsupported"/>.</item>
    /// <item>
    /// The stagger axis and index are 0, the chunk shift is 5, the tile width and height are 1 to 4,096, and the hexagon's
    /// side length and the reserved field at 14 are 0.
    /// </item>
    /// <item>The parallax origin's X, then its Y, is finite, and the reserved fields at 28 and 104 are 0.</item>
    /// <item>Each table's count, in their order, is inside its range.</item>
    /// <item>
    /// A world has no chunks, then no tileset source; a level, which is a map with a tileset source, has no tilesets; and
    /// a map that isn't a world has no levels.
    /// </item>
    /// <item>The payload is exactly the fixed part and the tables.</item>
    /// <item>The map's properties are inside their table, and their first is 0 when there are none.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// Success allocates nothing; a failure allocates its message, which quotes no text from the payload, only numbers and
    /// the tileset source's id.
    /// </remarks>
    internal static Result<TilemapHeader> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < Size)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, shorter than the {Size}-byte header");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(payload[FlagsOffset..]);
        if ((flags & ~WorldFlag) != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Flags 0x{flags:x4}, expected 0 or {WorldFlag} (an LDtk world)");
        }

        byte orientation = payload[OrientationOffset];
        if (orientation > LastReservedOrientation)
        {
            return Fail(ErrorKind.InvalidData, $"Orientation {orientation}, expected 0 (orthogonal)");
        }

        if (orientation != 0)
        {
            return Fail(ErrorKind.Unsupported, $"Orientation {orientation}, expected 0: only orthogonal maps can be read");
        }

        byte staggerAxis = payload[StaggerAxisOffset];
        if (staggerAxis != 0)
        {
            return Fail(ErrorKind.InvalidData, $"StaggerAxis {staggerAxis}, expected 0");
        }

        byte staggerIndex = payload[StaggerIndexOffset];
        if (staggerIndex != 0)
        {
            return Fail(ErrorKind.InvalidData, $"StaggerIndex {staggerIndex}, expected 0");
        }

        byte chunkShift = payload[ChunkShiftOffset];
        if (chunkShift != ChunkShift)
        {
            return Fail(ErrorKind.InvalidData, $"ChunkShift {chunkShift}, expected {ChunkShift} (chunks of 32 x 32 cells)");
        }

        ushort tileWidth = BinaryPrimitives.ReadUInt16LittleEndian(payload[TileWidthOffset..]);
        if (tileWidth is 0 or > MaxTileSize)
        {
            return Fail(ErrorKind.InvalidData, $"TileWidth {tileWidth}, expected 1 to {MaxTileSize}");
        }

        ushort tileHeight = BinaryPrimitives.ReadUInt16LittleEndian(payload[TileHeightOffset..]);
        if (tileHeight is 0 or > MaxTileSize)
        {
            return Fail(ErrorKind.InvalidData, $"TileHeight {tileHeight}, expected 1 to {MaxTileSize}");
        }

        ushort hexSideLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[HexSideLengthOffset..]);
        if (hexSideLength != 0)
        {
            return Fail(ErrorKind.InvalidData, $"HexSideLength {hexSideLength}, expected 0");
        }

        ushort reservedShort = BinaryPrimitives.ReadUInt16LittleEndian(payload[ReservedShortOffset..]);
        if (reservedShort != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved at {ReservedShortOffset} is 0x{reservedShort:x4}, expected 0");
        }

        float originX = BinaryPrimitives.ReadSingleLittleEndian(payload[ParallaxOriginXOffset..]);
        if (!float.IsFinite(originX))
        {
            return Fail(ErrorKind.InvalidData, $"ParallaxOriginX {originX}, expected a finite number");
        }

        float originY = BinaryPrimitives.ReadSingleLittleEndian(payload[ParallaxOriginYOffset..]);
        if (!float.IsFinite(originY))
        {
            return Fail(ErrorKind.InvalidData, $"ParallaxOriginY {originY}, expected a finite number");
        }

        uint reservedInt = BinaryPrimitives.ReadUInt32LittleEndian(payload[ReservedIntOffset..]);
        if (reservedInt != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved at {ReservedIntOffset} is 0x{reservedInt:x8}, expected 0");
        }

        ulong reservedLong = BinaryPrimitives.ReadUInt64LittleEndian(payload[ReservedLongOffset..]);
        if (reservedLong != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved at {ReservedLongOffset} is 0x{reservedLong:x16}, expected 0");
        }

        // The ranges keep the sum below 2^31; it's 64-bit as a margin in case one is widened. The offsets of an accepted
        // payload fit an int either way, because the sum is its length.
        TableValues counts = default;
        TableValues offsets = default;
        long length = Size;
        for (int i = 0; i < TableCount; i++)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(payload[(CountsOffset + (sizeof(uint) * i))..]);
            if (count > MaxCounts[i])
            {
                var table = (TilemapTable)i;
                string field = table == TilemapTable.Strings ? "StringBytes" : table.ToString();
                return Fail(ErrorKind.InvalidData, $"{field} {count}, expected 0 to {MaxCounts[i]}");
            }

            counts[i] = (int)count;
            offsets[i] = (int)length;
            length += (long)RecordSizes[i] * count;
        }

        bool isWorld = (flags & WorldFlag) != 0;
        int chunks = counts[(int)TilemapTable.Chunks];
        if (isWorld && chunks != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Chunks {chunks}, expected 0 for a world");
        }

        var source = AssetId.ReadBytes(payload[TilesetSourceOffset..]);
        if (isWorld && !source.IsNone)
        {
            return Fail(ErrorKind.InvalidData, $"TilesetSource {source}, expected none for a world");
        }

        int tilesets = counts[(int)TilemapTable.Tilesets];
        if (!source.IsNone && tilesets != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Tilesets {tilesets}, expected 0 for a level, which uses its world's");
        }

        int levels = counts[(int)TilemapTable.Levels];
        if (!isWorld && levels != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Levels {levels}, expected 0 for a map that isn't a world");
        }

        if (payload.Length != length)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, expected {length} for the header's counts");
        }

        // 64-bit, because the end of a range of two 32-bit numbers can wrap to a small one.
        uint propertyFirst = BinaryPrimitives.ReadUInt32LittleEndian(payload[MapPropertyFirstOffset..]);
        uint propertyCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[MapPropertyCountOffset..]);
        int properties = counts[(int)TilemapTable.Properties];
        if ((long)propertyFirst + propertyCount > properties)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"MapPropertyFirst {propertyFirst} and MapPropertyCount {propertyCount}, expected a range of the {properties} Properties");
        }

        if (propertyCount == 0 && propertyFirst != 0)
        {
            return Fail(ErrorKind.InvalidData, $"MapPropertyFirst {propertyFirst}, expected 0 when MapPropertyCount is 0");
        }

        return new TilemapHeader(counts, offsets)
        {
            IsWorld = isWorld,
            TileWidth = tileWidth,
            TileHeight = tileHeight,
            BackgroundColor = BinaryPrimitives.ReadUInt32LittleEndian(payload[BackgroundColorOffset..]),
            ParallaxOrigin = new Vector2(originX, originY),
            TilesetSource = source,
            MapPropertyFirst = (int)propertyFirst,
            MapPropertyCount = (int)propertyCount,
        };
    }

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("map payload: ", detail.ToString(CultureInfo.InvariantCulture)));

    /// <summary>A number for each table, by its <see cref="TilemapTable"/> value.</summary>
    [InlineArray(TableCount)]
    private struct TableValues
    {
        private int _first;
    }
}
