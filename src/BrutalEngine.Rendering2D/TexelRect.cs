namespace BrutalEngine.Rendering2D;

/// <summary>
/// An axis-aligned rectangle in whole texels, y-down: (<see cref="X"/>, <see cref="Y"/>) is the top-left texel.
/// Atlas regions and nine-slice centres use it.
/// </summary>
/// <param name="X">The left edge, in texels.</param>
/// <param name="Y">The top edge, in texels.</param>
/// <param name="Width">The width, in texels. Zero or negative makes the rectangle empty.</param>
/// <param name="Height">The height, in texels. Zero or negative makes the rectangle empty.</param>
/// <remarks>
/// An immutable value: every member is safe to call from any thread, and none allocates except the
/// compiler-generated <c>ToString</c>. Values are stored as given; nothing is validated.
/// </remarks>
public readonly record struct TexelRect(int X, int Y, int Width, int Height)
{
    /// <summary>Gets a value indicating whether the rectangle has no area: true exactly when
    /// <see cref="Width"/> or <see cref="Height"/> is zero or negative.</summary>
    /// <value><see langword="true"/> when <see cref="Width"/> &lt;= 0 or <see cref="Height"/> &lt;= 0.</value>
    public bool IsEmpty => Width <= 0 || Height <= 0;
}
