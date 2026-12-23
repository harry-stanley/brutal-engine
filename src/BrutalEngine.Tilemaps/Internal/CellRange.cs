namespace BrutalEngine.Tilemaps.Internal;

/// <summary>
/// The cells a tile layer can have: from <see cref="Min"/> to <see cref="Max"/> on both axes, so that a cell's position
/// stays exact in a <see cref="float"/> (docs/design/tilemaps.md section 3). Stateless, thread-safe and allocation-free.
/// </summary>
internal static class CellRange
{
    /// <summary>The lowest column and row: -2^20.</summary>
    internal const int Min = -1_048_576;

    /// <summary>The highest column and row: 2^20 - 1.</summary>
    internal const int Max = 1_048_575;

    /// <summary>Tells whether a cell is in the range.</summary>
    /// <param name="cell">The cell.</param>
    /// <returns><see langword="true"/> when both its column and its row are.</returns>
    internal static bool Contains(TileCoord cell) => cell.X is >= Min and <= Max && cell.Y is >= Min and <= Max;

    /// <summary>Tells whether every cell of a rectangle is in the range.</summary>
    /// <param name="cells">The rectangle, of any position and size.</param>
    /// <returns>
    /// <see langword="true"/> when no cell of it is outside, so always for an empty rectangle, wherever it is.
    /// </returns>
    internal static bool Contains(TileRect cells) =>
        cells.IsEmpty || (ContainsRun(cells.X, cells.Width) && ContainsRun(cells.Y, cells.Height));

    // One axis of a rectangle that isn't empty. In long, because the sum of two ints can overflow one.
    private static bool ContainsRun(long first, long count) => first >= Min && first + count - 1 <= Max;
}
