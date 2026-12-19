using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Glyph_Metrics</c> (<c>freetype/freetype.h:444-457</c>), mirrored whole: the metrics of the glyph
/// last loaded into a slot.
/// </summary>
/// <remarks>
/// <para>
/// Every field is <c>FT_Pos</c>, C <c>signed long</c> (<c>freetype/ftimage.h:57</c>), so all eight are
/// <see cref="CLong"/>: the struct is 64 bytes on linux-x64 (LP64) and 32 on win-x64 (LLP64), matching the C layout on
/// each OS (docs/design/text.md section 2, "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size).
/// The values are 26.6 fractional pixels for a scaled load and font units for <c>FT_LOAD_NO_SCALE</c>.
/// </para>
/// <para>
/// Embedded in <c>FT_GlyphSlotRec</c> (its <c>metrics</c>) and read through the slot pointer, on the thread that owns
/// the face, before the next load on that face overwrites it. A plain value: no ownership, and a copy is safe on any
/// thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct FtGlyphMetrics
{
    /// <summary><c>width</c>: the glyph's width.</summary>
    public CLong Width;

    /// <summary><c>height</c>: the glyph's height.</summary>
    public CLong Height;

    /// <summary><c>horiBearingX</c>: the left side bearing for horizontal layout.</summary>
    public CLong HoriBearingX;

    /// <summary><c>horiBearingY</c>: the top side bearing for horizontal layout.</summary>
    public CLong HoriBearingY;

    /// <summary><c>horiAdvance</c>: the advance width for horizontal layout.</summary>
    public CLong HoriAdvance;

    /// <summary><c>vertBearingX</c>: the left side bearing for vertical layout.</summary>
    public CLong VertBearingX;

    /// <summary><c>vertBearingY</c>: the top side bearing for vertical layout.</summary>
    public CLong VertBearingY;

    /// <summary><c>vertAdvance</c>: the advance height for vertical layout.</summary>
    public CLong VertAdvance;
}
