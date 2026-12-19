namespace BrutalEngine.Tilemaps;

/// <summary>
/// A position on a tile grid: a cell, or a chunk of cells, by column and row (docs/design/tilemaps.md section 1).
/// </summary>
/// <param name="X">The column. Columns grow to the right; negative columns are valid.</param>
/// <param name="Y">The row. Rows grow downwards, as in the 2D renderer's y-down world; negative rows are valid.</param>
/// <remarks>
/// Every <see cref="int"/> pair is a valid coordinate, and <c>default</c> is the cell <c>(0, 0)</c>. A plain value:
/// immutable and safe to use from any thread. No member allocates, except the generated <c>ToString</c>.
/// </remarks>
public readonly record struct TileCoord(int X, int Y);
