using System;

namespace BrutalEngine.Tilemaps;

/// <summary>How a cell's tile is flipped or rotated when drawn, combined with <c>|</c> (docs/design/tilemaps.md section 1).</summary>
/// <remarks>
/// <para>
/// The three flags are Tiled's horizontal, vertical and diagonal flip bits. Combined, they give the eight ways a square
/// tile can be rotated by a multiple of 90 degrees, with or without a mirror. The member values are part of the public
/// contract and never change.
/// </para>
/// <para>A plain value: immutable and safe to use from any thread.</para>
/// </remarks>
[Flags]
public enum TileTransform : byte
{
    /// <summary>The tile is drawn as it is in its tileset.</summary>
    None = 0,

    /// <summary>The tile is mirrored horizontally.</summary>
    FlipX = 1,

    /// <summary>The tile is mirrored vertically.</summary>
    FlipY = 2,

    /// <summary>The tile's x and y axes are swapped (a mirror along its top-left to bottom-right diagonal).</summary>
    Diagonal = 4,
}
