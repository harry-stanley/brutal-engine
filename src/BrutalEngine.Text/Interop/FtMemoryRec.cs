namespace BrutalEngine.Text.Interop;

/// <summary>FreeType's <c>FT_MemoryRec_</c> (<c>freetype/ftsystem.h:169</c>), used only through pointers.</summary>
/// <remarks>
/// Opaque until the per-OS struct layouts give it its fields (docs/design/text.md section 14, rows T2 and T3). Nothing
/// dereferences it or takes its size before then.
/// </remarks>
internal struct FtMemoryRec;
