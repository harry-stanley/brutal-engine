namespace BrutalEngine.Tilemaps.Payload;

/// <summary>
/// The tables of a cooked map payload, in the order in which they and their counts stand in it
/// (docs/design/tilemaps.md, section 7).
/// </summary>
internal enum TilemapTable
{
    /// <summary>The map's tilesets, none in an LDtk level.</summary>
    Tilesets = 0,

    /// <summary>What the tilesets say about single tiles.</summary>
    TileInfos,

    /// <summary>The tilesets' Wang sets.</summary>
    WangSets,

    /// <summary>The Wang sets' tiles.</summary>
    WangTiles,

    /// <summary>The frames of animated tiles.</summary>
    Frames,

    /// <summary>The map's layers.</summary>
    Layers,

    /// <summary>The layers' chunks of 32 x 32 cells, none in an LDtk world.</summary>
    Chunks,

    /// <summary>An LDtk world's levels, none in any other map.</summary>
    Levels,

    /// <summary>The layers' objects and the tiles' collision shapes.</summary>
    Objects,

    /// <summary>The points of polygons and polylines.</summary>
    Points,

    /// <summary>Every owner's properties.</summary>
    Properties,

    /// <summary>The bytes of the texts, UTF-8. A record is one byte.</summary>
    Strings,
}
