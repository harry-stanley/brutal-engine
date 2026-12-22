using System;
using System.Numerics;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// One object of a map's object layer, or one collision shape of a tile: a shape with a place, a name, a class and
/// custom properties (docs/design/tilemaps.md section 8).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Shape"/> says which members describe the object: <see cref="Size"/> for rectangles, ellipses and tiles,
/// <see cref="Points"/> for polygons and polylines, and <see cref="Tile"/> for tiles. A game reads a map's objects and
/// spawns its own entities from them, by <see cref="Class"/> and <see cref="Properties"/>.
/// </para>
/// <para>
/// The ranges and per-shape rules given on the members are the cooked map format's. The value itself holds what it's
/// given, without checking them.
/// </para>
/// <para>
/// <c>default(TileObject)</c> is a rectangle of size 0 at <c>(0, 0)</c>, not visible, with an empty
/// <see cref="Name"/> and <see cref="Class"/>, no tile, no points and no properties.
/// </para>
/// <para>
/// The tilemap loader makes objects. <see cref="Points"/> and <see cref="Properties"/> are views of the loaded asset's
/// arrays, not copies, so an object is valid as long as its asset is. A plain value: immutable and safe to use from any
/// thread. No getter allocates.
/// </para>
/// </remarks>
public readonly struct TileObject
{
    private readonly string? _name;
    private readonly string? _class;
    private readonly Vector2[]? _points;
    private readonly int _firstPoint;
    private readonly int _pointCount;

    // For the loader and the tests. The object's points are points[firstPoint..firstPoint+pointCount]; the store isn't
    // copied, so the caller never changes it. Only the slice and the references are checked here; the other values'
    // rules are the map's payload reader's.
    internal TileObject(
        int id,
        int layer,
        string name,
        string className,
        TileObjectShape shape,
        Vector2 position,
        Vector2 size,
        float rotation,
        bool visible,
        TileCell tile,
        Vector2[] points,
        int firstPoint,
        int pointCount,
        TileProperties properties)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(className);
        ArgumentNullException.ThrowIfNull(points);

        // The uint casts send negative values above the limits too, so one comparison checks each range.
        if ((uint)firstPoint > (uint)points.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(firstPoint),
                firstPoint,
                "The first point must be within the store.");
        }

        if ((uint)pointCount > (uint)(points.Length - firstPoint))
        {
            throw new ArgumentOutOfRangeException(
                nameof(pointCount),
                pointCount,
                "The points must end within the store.");
        }

        Id = id;
        Layer = layer;
        _name = name;
        _class = className;
        Shape = shape;
        Position = position;
        Size = size;
        Rotation = rotation;
        Visible = visible;
        Tile = tile;
        _points = points;
        _firstPoint = firstPoint;
        _pointCount = pointCount;
        Properties = properties;
    }

    /// <summary>Gets the object's id in its source file.</summary>
    /// <value>
    /// Tiled's object id, or for LDtk the entity's position in its layer, from 1. Not an index into the asset's objects,
    /// which is what <see cref="TileProperty.GetObject"/> gives.
    /// </value>
    public int Id { get; }

    /// <summary>Gets the index of the object's layer in its map's layers.</summary>
    /// <value>0 or more, or -1 for a tile's collision shape, which is on no layer.</value>
    public int Layer { get; }

    /// <summary>Gets the object's name, as its source gives it. Names needn't be unique.</summary>
    /// <value>The name; the empty string for an object without one and for <c>default(TileObject)</c>.</value>
    public string Name => _name ?? string.Empty;

    /// <summary>Gets the object's class: Tiled's class, or LDtk's entity identifier.</summary>
    /// <value>The class; the empty string for an object without one and for <c>default(TileObject)</c>.</value>
    public string Class => _class ?? string.Empty;

    /// <summary>Gets the object's shape, which says which other members describe it.</summary>
    /// <value>
    /// One of the six <see cref="TileObjectShape"/> values; <see cref="TileObjectShape.Rectangle"/> by default.
    /// </value>
    public TileObjectShape Shape { get; }

    /// <summary>Gets the object's position, in texels: from its layer's origin, or for a collision shape its tile's.</summary>
    /// <value>
    /// The top-left corner of a rectangle or an ellipse, the point itself, the origin of a polygon's or polyline's
    /// <see cref="Points"/>, or the bottom-left corner of a tile. X grows to the right and Y down.
    /// </value>
    public Vector2 Position { get; }

    /// <summary>Gets the object's width and height, in texels.</summary>
    /// <value>0 or more each; <c>(0, 0)</c> for points, polygons and polylines.</value>
    public Vector2 Size { get; }

    /// <summary>Gets the object's rotation about <see cref="Position"/>.</summary>
    /// <value>The angle in radians, clockwise on screen; 0 for an object that isn't rotated.</value>
    public float Rotation { get; }

    /// <summary>Gets whether the object is marked visible in its source.</summary>
    /// <value><see langword="true"/> when it is; <see langword="false"/> for <c>default(TileObject)</c>.</value>
    public bool Visible { get; }

    /// <summary>Gets the tile that a <see cref="TileObjectShape.Tile"/> object shows.</summary>
    /// <value>The tile, with its flips; <see cref="TileCell.Empty"/> for every other shape.</value>
    public TileCell Tile { get; }

    /// <summary>Gets the points of a polygon or a polyline, in order.</summary>
    /// <value>
    /// 3 to 4,096 points for a <see cref="TileObjectShape.Polygon"/> and 2 to 4,096 for a
    /// <see cref="TileObjectShape.Polyline"/>, in texels from <see cref="Position"/> and before
    /// <see cref="Rotation"/>; empty for every other shape and for <c>default(TileObject)</c>. A view, not a copy.
    /// </value>
    public ReadOnlySpan<Vector2> Points => new(_points, _firstPoint, _pointCount);

    /// <summary>Gets the object's custom properties, sorted by name.</summary>
    /// <value>The properties; none (a <see cref="TileProperties.Count"/> of 0) for <c>default(TileObject)</c>.</value>
    public TileProperties Properties { get; }
}
