namespace BrutalEngine.Tilemaps;

/// <summary>What a tile layer holds (docs/design/tilemaps.md sections 1 and 3).</summary>
public enum TileLayerKind
{
    /// <summary>Tiles of the map's tilesets. The default value.</summary>
    Tiles = 0,

    /// <summary>One whole number for each cell, such as LDtk's IntGrid; 0 is an empty cell.</summary>
    IntGrid = 1,

    /// <summary>Objects at free positions, and no cells. Only map assets have such layers: code can't add one.</summary>
    Objects = 2,
}
