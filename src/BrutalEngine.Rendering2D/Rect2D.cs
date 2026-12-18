using System.Numerics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// An axis-aligned rectangle in world units or pixels, y-down: (<see cref="X"/>, <see cref="Y"/>) is the top-left
/// corner and (<see cref="MaxX"/>, <see cref="MaxY"/>) the bottom-right. Cameras, culling bounds, sprite quads and
/// texture coordinates use it.
/// </summary>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width. Zero or negative makes the rectangle empty.</param>
/// <param name="Height">The height. Zero or negative makes the rectangle empty.</param>
/// <remarks>
/// <para>
/// An immutable value: every member is safe to call from any thread, and none allocates except the
/// compiler-generated <c>ToString</c>. Values are stored as given; nothing is validated.
/// </para>
/// <para>
/// NaN is never rejected. A NaN size isn't <see cref="IsEmpty"/>, because <c>NaN &lt;= 0</c> is false.
/// </para>
/// </remarks>
public readonly record struct Rect2D(float X, float Y, float Width, float Height)
{
    /// <summary>Gets the right edge, <see cref="X"/> + <see cref="Width"/>.</summary>
    /// <value>The sum, rounded to <see cref="float"/>.</value>
    public float MaxX => X + Width;

    /// <summary>Gets the bottom edge, <see cref="Y"/> + <see cref="Height"/>.</summary>
    /// <value>The sum, rounded to <see cref="float"/>.</value>
    public float MaxY => Y + Height;

    /// <summary>Gets a value indicating whether the rectangle has no area: true exactly when
    /// <see cref="Width"/> or <see cref="Height"/> is zero or negative.</summary>
    /// <value><see langword="true"/> when <see cref="Width"/> &lt;= 0 or <see cref="Height"/> &lt;= 0.</value>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>
    /// Builds the rectangle whose top-left corner is <paramref name="min"/> and bottom-right corner is
    /// <paramref name="max"/>.
    /// </summary>
    /// <param name="min">The top-left corner.</param>
    /// <param name="max">The bottom-right corner.</param>
    /// <returns>
    /// The rectangle at <paramref name="min"/> with size <paramref name="max"/> - <paramref name="min"/>. The corners
    /// aren't reordered: a <paramref name="max"/> left of or above <paramref name="min"/> gives a negative size, so
    /// the result is empty.
    /// </returns>
    public static Rect2D FromMinMax(Vector2 min, Vector2 max) => new(min.X, min.Y, max.X - min.X, max.Y - min.Y);
}
