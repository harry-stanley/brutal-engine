using BrutalEngine.Platform;

namespace SpriteStress;

/// <summary>
/// The rectangle the sprites move in, in view units: from (0, 0) to (<see cref="Width"/>, <see cref="Height"/>), edges
/// included. One view unit is one content unit of the main window (<see cref="FromContentSize"/>).
/// </summary>
/// <param name="Width">The width; positive.</param>
/// <param name="Height">The height; positive.</param>
internal readonly record struct SceneBounds(float Width, float Height)
{
    /// <summary>The bounds of a view the size of the main window's content area.</summary>
    /// <param name="size">The window's content size (each side 1 to 16384, as the window options require).</param>
    /// <returns>Bounds of the same width and height.</returns>
    public static SceneBounds FromContentSize(WindowSize size) => new(size.Width, size.Height);
}
