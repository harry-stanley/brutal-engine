namespace BrutalEngine.Tilemaps;

/// <summary>How the cells of a map asset lie beside each other (docs/design/tilemaps.md sections 1 and 10).</summary>
public enum TileOrientation
{
    /// <summary>A grid of rectangles in straight rows and columns. The default value, and the only one there is.</summary>
    Orthogonal = 0,
}
