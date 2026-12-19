using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// The prefix of FreeType's <c>FT_GlyphSlotRec</c> (<c>freetype/freetype.h:2264-2298</c>) up to <c>bitmap_top</c>
/// (<c>freetype/freetype.h:2281</c>): a face's glyph slot, read only through FreeType's pointer.
/// </summary>
/// <remarks>
/// <para>
/// <c>linearHoriAdvance</c> and <c>linearVertAdvance</c> are <c>FT_Fixed</c>, C <c>signed long</c>
/// (<c>freetype/fttypes.h:288</c>), so they are <see cref="CLong"/>, as are the fields of the embedded
/// <see cref="FtGlyphMetrics"/> and <see cref="FtVector"/>: the prefix is 200 bytes on linux-x64 (LP64) and 152 on
/// win-x64 (LLP64), matching the C layout on each OS (docs/design/text.md section 2, "Per-OS struct layouts:
/// <c>CLong</c>", which tables every offset and size). The fields from <c>outline</c> on
/// (<c>freetype/freetype.h:2283</c>) are not mirrored, so this struct is shorter than FreeType's 304 and 248 bytes. It
/// is never allocated or copied by value: Text only reads fields through the <c>FT_FaceRec.glyph</c> pointer.
/// </para>
/// <para>
/// FreeType owns the object. The pointer is valid until <c>FT_Done_Face</c>; its metrics and <see cref="Bitmap"/>
/// are valid until the next <c>FT_Load_Glyph</c> or <c>FT_Render_Glyph</c> on that face. Text reads it on the thread
/// that owns the face, right after the call that filled it, and copies what it keeps (docs/design/text.md section 2,
/// "<c>unsafe</c> soundness", argument 2).
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtGlyphSlotRec
{
    /// <summary><c>library</c>: the owning <c>FT_Library</c>.</summary>
    public nint Library;

    /// <summary><c>face</c>: the parent face.</summary>
    public FtFaceRec* Face;

    /// <summary><c>next</c>: the face's next slot in FreeType's list, declared <see cref="nint"/> because Text never follows it.</summary>
    public nint Next;

    /// <summary><c>glyph_index</c>: the index of the glyph last loaded into the slot.</summary>
    public uint GlyphIndex;

    /// <summary><c>generic</c>: client data, unused by Text.</summary>
    public FtGeneric Generic;

    /// <summary><c>metrics</c>: the loaded glyph's metrics.</summary>
    public FtGlyphMetrics Metrics;

    /// <summary><c>linearHoriAdvance</c>: the unhinted advance width, in 16.16 fractional pixels (font units with <c>FT_LOAD_LINEAR_DESIGN</c>).</summary>
    public CLong LinearHoriAdvance;

    /// <summary><c>linearVertAdvance</c>: the unhinted advance height, in 16.16 fractional pixels (font units with <c>FT_LOAD_LINEAR_DESIGN</c>).</summary>
    public CLong LinearVertAdvance;

    /// <summary><c>advance</c>: the hinted advance, in 26.6 fractional pixels.</summary>
    public FtVector Advance;

    /// <summary>
    /// <c>format</c>: an <c>FT_Glyph_Format</c> value (<c>freetype/ftimage.h:764-774</c>), a C enum whose four-character
    /// tags fit in 32 bits.
    /// </summary>
    public uint Format;

    /// <summary><c>bitmap</c>: the rendered image, when <see cref="Format"/> is <c>FT_GLYPH_FORMAT_BITMAP</c>.</summary>
    public FtBitmap Bitmap;

    /// <summary><c>bitmap_left</c>: the bitmap's left bearing, in whole pixels.</summary>
    public int BitmapLeft;

    /// <summary><c>bitmap_top</c>: the distance from the baseline up to the bitmap's top row (y up), in whole pixels.</summary>
    public int BitmapTop;
}
