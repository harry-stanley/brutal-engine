namespace BrutalEngine.Tilemaps;

/// <summary>
/// A rectangle of cells on a tile grid, given by its top-left cell and its size in cells (docs/design/tilemaps.md
/// section 1).
/// </summary>
/// <param name="X">The column of the top-left cell.</param>
/// <param name="Y">The row of the top-left cell.</param>
/// <param name="Width">The number of columns. Zero or negative gives an empty rectangle.</param>
/// <param name="Height">The number of rows. Zero or negative gives an empty rectangle.</param>
/// <remarks>
/// The rectangle covers the columns <c>X</c> to <c>X + Width - 1</c> and the rows <c>Y</c> to <c>Y + Height - 1</c>:
/// the min edges are inside, the max edges outside. Any four <see cref="int"/> values are accepted; the max edges may
/// lie beyond <see cref="int.MaxValue"/>, and <see cref="Contains"/> still answers correctly there. <c>default</c> is
/// the empty rectangle at <c>(0, 0)</c>. A plain value: immutable and safe to use from any thread. No member
/// allocates, except the generated <c>ToString</c>.
/// </remarks>
public readonly record struct TileRect(int X, int Y, int Width, int Height)
{
    /// <summary>Gets whether the rectangle holds no cell.</summary>
    /// <value>
    /// <see langword="true"/> exactly when <see cref="Width"/> or <see cref="Height"/> is zero or negative.
    /// </value>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Tells whether a cell lies inside the rectangle.</summary>
    /// <param name="cell">The cell to test.</param>
    /// <returns>
    /// <see langword="true"/> when <c>X &lt;= cell.X &lt; X + Width</c> and <c>Y &lt;= cell.Y &lt; Y + Height</c>, with
    /// the sums taken without overflow; always <see langword="false"/> for an empty rectangle.
    /// </returns>
    public bool Contains(TileCoord cell)
    {
        // The offsets from the min edges in long, which holds any difference of two ints, so neither the offset nor
        // the max edge can overflow. A zero or negative size rejects every offset, since the offset must be >= 0.
        long dx = (long)cell.X - X;
        long dy = (long)cell.Y - Y;
        return dx >= 0 && dx < Width && dy >= 0 && dy < Height;
    }
}
