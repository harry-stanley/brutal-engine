namespace BrutalEngine.Text.Interop;

/// <summary>FreeType's <c>FT_GlyphSlotRec</c> (<c>freetype/freetype.h:2264-2298</c>), used only through pointers.</summary>
/// <remarks>
/// Opaque until the per-OS struct layouts give it its fields (docs/design/text.md section 14, rows T2 and T3). Nothing
/// dereferences it or takes its size before then.
/// </remarks>
internal struct FtGlyphSlotRec;
