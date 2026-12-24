using System.Collections.Generic;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// What a tileset knows about one of its tiles beyond its image: a class, animation frames, collision shapes and custom
/// properties (docs/design/tilemaps.md section 2). A tile with none of them needs no definition.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is checked here: <see cref="Tileset.Create"/> checks a definition when it makes a tileset with it, all but the
/// shapes in <see cref="Collision"/> and the <see cref="Properties"/>.
/// </para>
/// <para>
/// An immutable record. The lists are kept as given, not copied, so don't change a list after giving it to a definition. A
/// tileset has definitions of its own, whose lists are copies.
/// Equality is the compiler's record equality, which compares the lists by reference, not by their items, and
/// <see cref="Properties"/> as the view itself: equal when both have the same property table, start and count. So two
/// definitions without properties can be unequal, when their empty views differ in table or start.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the lists it holds. Creating a definition, with a
/// <see langword="with"/> expression too, allocates the record, and comparing, hashing and formatting one may allocate;
/// reading its properties doesn't.
/// </para>
/// </remarks>
public sealed record TileDefinition
{
    /// <summary>The local id of the tile this describes, in the tileset that holds the definition.</summary>
    public required int Tile { get; init; }

    /// <summary>
    /// The tile's class: Tiled's class, or LDtk's enum tag. Empty, the default, for a tile without one.
    /// </summary>
    public string Class { get; init; } = string.Empty;

    /// <summary>
    /// The frames of an animated tile, in the order they're shown; each shows a tile of the same tileset. Empty, the
    /// default, for a tile that isn't animated.
    /// </summary>
    public IReadOnlyList<TileFrame> Frames { get; init; } = [];

    /// <summary>
    /// The tile's collision shapes, in texels from the tile's top-left corner; the <see cref="TileObject.Layer"/> of each
    /// is -1. Empty, the default, for a tile without any. In practice the tilemap loader fills it, for cooked tilesets:
    /// code can set it too, but only the loader makes a <see cref="TileObject"/> with values of its own. The engine only
    /// stores the shapes: nothing collides with them.
    /// </summary>
    public IReadOnlyList<TileObject> Collision { get; init; } = [];

    /// <summary>
    /// The tile's custom properties, sorted by name. None, the default, for a tile without any. In practice the tilemap
    /// loader fills it, for cooked tilesets: code can set it too, but only the loader makes <see cref="TileProperties"/>
    /// that hold any.
    /// </summary>
    public TileProperties Properties { get; init; }
}
