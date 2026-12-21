namespace BrutalEngine.Tilemaps;

/// <summary>
/// The shape of a <see cref="TileObject"/>, which says which of its members describe it (docs/design/tilemaps.md
/// sections 1 and 8).
/// </summary>
/// <remarks>
/// <para>
/// The six shapes are Tiled's object shapes. The member values are the cooked format's shape byte, part of the public
/// contract, and never change.
/// </para>
/// <para>A plain value: immutable and safe to use from any thread.</para>
/// </remarks>
public enum TileObjectShape
{
    /// <summary>
    /// A rectangle of <see cref="TileObject.Size"/> whose top-left corner is <see cref="TileObject.Position"/>. The
    /// default value.
    /// </summary>
    Rectangle = 0,

    /// <summary>A single point, <see cref="TileObject.Position"/>.</summary>
    Point = 1,

    /// <summary>
    /// An ellipse that fills the rectangle of <see cref="TileObject.Size"/> whose top-left corner is
    /// <see cref="TileObject.Position"/>.
    /// </summary>
    Ellipse = 2,

    /// <summary>A closed polygon through <see cref="TileObject.Points"/>, whose last point joins its first.</summary>
    Polygon = 3,

    /// <summary>An open line through <see cref="TileObject.Points"/>, in order.</summary>
    Polyline = 4,

    /// <summary>
    /// The tile <see cref="TileObject.Tile"/> drawn at <see cref="TileObject.Size"/>, whose bottom-left corner is
    /// <see cref="TileObject.Position"/>.
    /// </summary>
    Tile = 5,
}
