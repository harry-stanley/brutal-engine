using System;
using System.Collections.Generic;

namespace BrutalEngine.Text.Tests.Fonts;

/// <summary>
/// The shape of one <see cref="TestFontBuilder"/> glyph, in font units with y up: a box, a triangle or nothing. A shape
/// is one closed contour of on-curve points in clockwise order, which TrueType fills.
/// </summary>
internal sealed class TestFontOutline
{
    private TestFontOutline(int xMin, int yMin, int xMax, int yMax, IReadOnlyList<(int X, int Y)> points)
    {
        XMin = xMin;
        YMin = yMin;
        XMax = xMax;
        YMax = yMax;
        Points = points;
    }

    /// <summary>Gets the outline without a contour, such as a space's.</summary>
    public static TestFontOutline Empty { get; } = new(0, 0, 0, 0, []);

    /// <summary>Gets the left edge; 0 for <see cref="Empty"/>, as are the other edges.</summary>
    public int XMin { get; }

    /// <summary>Gets the bottom edge.</summary>
    public int YMin { get; }

    /// <summary>Gets the right edge.</summary>
    public int XMax { get; }

    /// <summary>Gets the top edge.</summary>
    public int YMax { get; }

    /// <summary>Gets the contour's points in clockwise order; none for <see cref="Empty"/>.</summary>
    public IReadOnlyList<(int X, int Y)> Points { get; }

    /// <summary>Creates a filled box with the given edges.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The box has no width or no height.</exception>
    public static TestFontOutline Box(int xMin, int yMin, int xMax, int yMax)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(xMin, xMax);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(yMin, yMax);
        return new(xMin, yMin, xMax, yMax, [(xMin, yMin), (xMin, yMax), (xMax, yMax), (xMax, yMin)]);
    }

    /// <summary>Creates a filled triangle with the given bounds: a flat base, and the apex over its middle.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The bounds have no width or no height.</exception>
    public static TestFontOutline Triangle(int xMin, int yMin, int xMax, int yMax)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(xMin, xMax);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(yMin, yMax);
        return new(xMin, yMin, xMax, yMax, [(xMin, yMin), ((xMin + xMax) / 2, yMax), (xMax, yMin)]);
    }
}
