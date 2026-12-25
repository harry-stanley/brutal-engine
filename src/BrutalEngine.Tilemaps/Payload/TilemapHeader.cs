using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Assets;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps.Payload;

/// <summary>
/// The checked fields of a cooked map payload's fixed part, kind <c>TMAP</c> version 1 (docs/design/tilemaps.md,
/// section 7), but for its counts and the map's properties.
/// </summary>
/// <remarks>
/// The payload is little-endian, whatever the machine is. The payload's length, its counts and its tables aren't checked
/// here, nor whether the tileset source is one of the asset's dependencies. Immutable; any thread may use it.
/// </remarks>
internal readonly struct TilemapHeader
{
    /// <summary>The size of the fixed part in bytes.</summary>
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
    private const int ReservedLongOffset = 104;

    private const int SupportedVersion = 1;
    private const int WorldFlag = 1;
    private const int LastReservedOrientation = 3;
    private const int ChunkShift = 5;
    private const int MaxTileSize = 4_096;

    /// <summary>Whether the payload is an LDtk world.</summary>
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

    /// <summary>Checks the fields of a payload's fixed part and reads them.</summary>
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
    /// </list>
    /// </returns>
    /// <remarks>
    /// Success allocates nothing; a failure allocates its message, which quotes no text from the payload, only numbers.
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

        return new TilemapHeader
        {
            IsWorld = (flags & WorldFlag) != 0,
            TileWidth = tileWidth,
            TileHeight = tileHeight,
            BackgroundColor = BinaryPrimitives.ReadUInt32LittleEndian(payload[BackgroundColorOffset..]),
            ParallaxOrigin = new Vector2(originX, originY),
            TilesetSource = AssetId.ReadBytes(payload[TilesetSourceOffset..]),
        };
    }

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("map payload: ", detail.ToString(CultureInfo.InvariantCulture)));
}
