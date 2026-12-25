namespace BrutalEngine.Tilemaps;

/// <summary>One edit of a tile layer: a cell and the value to give it (docs/design/tilemaps.md section 4).</summary>
/// <param name="Cell">The cell.</param>
/// <param name="Value">The cell's new value; <see cref="TileCell.Empty"/> empties it.</param>
/// <remarks>
/// It takes any cell and any value, because it doesn't know which layer it is for. <c>default</c> empties the cell
/// <c>(0, 0)</c>. A plain value of 12 bytes: immutable and safe to use from any thread. No member allocates, except the
/// generated <c>ToString</c>.
/// </remarks>
public readonly record struct TileChange(TileCoord Cell, TileCell Value);
