using System.Numerics;

namespace BrutalEngine.Tilemaps.Internal;

/// <summary>What a <see cref="TilemapAsset"/> is made from (docs/design/tilemaps.md section 7).</summary>
/// <remarks>
/// The values are checked already: the asset checks none of them. It takes the arrays over instead of copying them, because
/// a large map has millions of objects. So whoever makes one neither changes an array afterwards nor keeps it for something
/// else, and the same goes for the arrays behind <see cref="Properties"/> and the objects. The asset shows them to any
/// thread. The tilesets themselves are immutable, and other assets can have them too.
/// </remarks>
internal sealed record TilemapAssetData
{
    /// <summary>How the map's cells lie.</summary>
    public required TileOrientation Orientation { get; init; }

    /// <summary>How wide a cell is, 1 to 4,096 texels.</summary>
    public required int TileWidth { get; init; }

    /// <summary>How high a cell is, 1 to 4,096 texels.</summary>
    public required int TileHeight { get; init; }

    /// <summary>The background colour, <c>0xRRGGBBAA</c>; 0 for none.</summary>
    public required uint BackgroundColor { get; init; }

    /// <summary>The parallax origin in texels, finite.</summary>
    public required Vector2 ParallaxOrigin { get; init; }

    /// <summary>Whether the map is an LDtk world.</summary>
    public required bool IsWorld { get; init; }

    /// <summary>The tilesets by index, at most 256 and none of them null. A level has those of its world.</summary>
    public required Tileset[] Tilesets { get; init; }

    /// <summary>Every object: the tiles' collision shapes, then the layers' objects.</summary>
    public required TileObject[] Objects { get; init; }

    /// <summary>The map's own properties.</summary>
    public required TileProperties Properties { get; init; }

    /// <summary>The SHA-256 hash of the map's cooked payload, 32 bytes.</summary>
    public required byte[] ContentHash { get; init; }
}
