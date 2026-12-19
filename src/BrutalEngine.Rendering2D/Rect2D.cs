using System;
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
/// NaN is never rejected, and every comparison with it is false: a rectangle with a NaN position or size, or a NaN
/// point, gives <see langword="false"/> from <see cref="Contains"/> and <see cref="Intersects"/>. A NaN size isn't
/// <see cref="IsEmpty"/>, because <c>NaN &lt;= 0</c> is false.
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

    /// <summary>
    /// Tests whether <paramref name="point"/> lies inside the rectangle. The left and top edges are inside and the
    /// right and bottom edges outside, so rectangles that tile a plane never share a point.
    /// </summary>
    /// <param name="point">The point, in the rectangle's space.</param>
    /// <returns>
    /// <see langword="true"/> when <see cref="X"/> &lt;= <c>point.X</c> &lt; <see cref="MaxX"/> and
    /// <see cref="Y"/> &lt;= <c>point.Y</c> &lt; <see cref="MaxY"/>. An empty rectangle contains no point.
    /// </returns>
    public bool Contains(Vector2 point) =>
        // Every comparison is written so that a NaN operand makes it false. An empty rectangle fails one of them,
        // because its max edge is at or before its min edge.
        point.X >= X && point.X < MaxX && point.Y >= Y && point.Y < MaxY;

    /// <summary>Tests whether the two rectangles overlap with a non-zero area.</summary>
    /// <param name="other">The other rectangle.</param>
    /// <returns>
    /// <see langword="true"/> when the interiors overlap. Rectangles that only touch along an edge or at a corner
    /// don't intersect, an empty rectangle intersects nothing (itself included), and the result is
    /// <see langword="false"/> when any compared value (either rectangle's <see cref="X"/>, <see cref="Y"/>,
    /// <see cref="MaxX"/> or <see cref="MaxY"/>) is NaN. The result is the same in both orders.
    /// </returns>
    public bool Intersects(in Rect2D other) =>
        // The emptiness checks come first: a zero or negative size inside the other rectangle would otherwise pass
        // the edge tests. The strict comparisons are false for touching edges and for every NaN operand, and each
        // pair is tested in both directions, so swapping the operands gives the same result.
        !IsEmpty && !other.IsEmpty
        && X < other.MaxX && other.X < MaxX
        && Y < other.MaxY && other.Y < MaxY;

    /// <summary>
    /// Transforms the four corners of <paramref name="rect"/> by <paramref name="matrix"/> and returns their
    /// axis-aligned bounds.
    /// </summary>
    /// <param name="rect">The rectangle to transform.</param>
    /// <param name="matrix">
    /// The transform, in the <see cref="System.Numerics"/> row-vector convention (<see cref="Vector2.Transform(Vector2, Matrix3x2)"/>).
    /// </param>
    /// <returns>
    /// The smallest rectangle holding every transformed corner: its position is the smallest corner coordinates and
    /// its size the largest minus the smallest, so the far edges (<see cref="MaxX"/> and <see cref="MaxY"/>, recomputed
    /// as <see cref="X"/> + <see cref="Width"/> and <see cref="Y"/> + <see cref="Height"/>) can differ from the
    /// largest transformed corner by float rounding. The corners of an empty rectangle are transformed like any
    /// other, so a rotated zero-width rectangle has non-empty bounds. A NaN reaches the bounds on each axis it feeds:
    /// a NaN in any field of the rectangle makes all four fields NaN, a NaN in <c>M11</c>, <c>M21</c> or <c>M31</c>
    /// makes <see cref="X"/> and <see cref="Width"/> NaN, and a NaN in <c>M12</c>, <c>M22</c> or <c>M32</c> makes
    /// <see cref="Y"/> and <see cref="Height"/> NaN. Either way the bounds intersect nothing.
    /// </returns>
    public static Rect2D Transform(in Rect2D rect, in Matrix3x2 matrix)
    {
        var topLeft = Vector2.Transform(new Vector2(rect.X, rect.Y), matrix);
        var topRight = Vector2.Transform(new Vector2(rect.MaxX, rect.Y), matrix);
        var bottomLeft = Vector2.Transform(new Vector2(rect.X, rect.MaxY), matrix);
        var bottomRight = Vector2.Transform(new Vector2(rect.MaxX, rect.MaxY), matrix);

        // MathF.Min and MathF.Max return NaN when either operand is NaN, so a NaN corner makes the bounds NaN
        // rather than being skipped.
        Vector2 min = new(
            MathF.Min(MathF.Min(topLeft.X, topRight.X), MathF.Min(bottomLeft.X, bottomRight.X)),
            MathF.Min(MathF.Min(topLeft.Y, topRight.Y), MathF.Min(bottomLeft.Y, bottomRight.Y)));
        Vector2 max = new(
            MathF.Max(MathF.Max(topLeft.X, topRight.X), MathF.Max(bottomLeft.X, bottomRight.X)),
            MathF.Max(MathF.Max(topLeft.Y, topRight.Y), MathF.Max(bottomLeft.Y, bottomRight.Y)));
        return FromMinMax(min, max);
    }
}
