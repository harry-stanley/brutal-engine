using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// The prefix of FreeType's <c>FT_FaceRec</c> (<c>freetype/freetype.h:1229-1283</c>) up to <c>charmap</c>
/// (<c>freetype/freetype.h:1268</c>): a loaded face, read only through FreeType's pointer.
/// </summary>
/// <remarks>
/// <para>
/// The <c>FT_Long</c> fields are C <c>signed long</c> (<c>freetype/fttypes.h:243</c>), so they are <see cref="CLong"/>
/// and the prefix is 176 bytes on linux-x64 (LP64) and 144 on win-x64 (LLP64), matching the C layout on each OS
/// (docs/design/text.md section 2, "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size). The
/// private fields from <c>driver</c> on (<c>freetype/freetype.h:1272</c>) are not mirrored, so this struct is shorter
/// than FreeType's 248 and 216 bytes. It is never allocated or copied by value: Text only reads fields through the
/// pointer <c>FT_New_Memory_Face</c> returns.
/// </para>
/// <para>
/// FreeType owns the object, and it and its <see cref="Glyph"/> and <see cref="Size"/> are valid until
/// <c>FT_Done_Face</c>. Text reads it on the thread that owns the face, right after the call that filled it, and
/// copies what it keeps (docs/design/text.md section 2, "<c>unsafe</c> soundness", argument 2).
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtFaceRec
{
    /// <summary><c>num_faces</c>: the number of faces in the font file.</summary>
    public CLong NumFaces;

    /// <summary><c>face_index</c>: this face's index in the file, with the named instance in bits 16-30.</summary>
    public CLong FaceIndex;

    /// <summary><c>face_flags</c>: the <c>FT_FACE_FLAG_XXX</c> bits.</summary>
    public CLong FaceFlags;

    /// <summary><c>style_flags</c>: the <c>FT_STYLE_FLAG_XXX</c> bits, with the named instance count in bits 16-30.</summary>
    public CLong StyleFlags;

    /// <summary><c>num_glyphs</c>: the number of glyphs in the face.</summary>
    public CLong NumGlyphs;

    /// <summary><c>family_name</c>: the NUL-terminated family name, or null; owned by FreeType.</summary>
    public byte* FamilyName;

    /// <summary><c>style_name</c>: the NUL-terminated style name, or null; owned by FreeType.</summary>
    public byte* StyleName;

    /// <summary><c>num_fixed_sizes</c>: the number of entries in <see cref="AvailableSizes"/>.</summary>
    public int NumFixedSizes;

    /// <summary><c>available_sizes</c>: the bitmap strikes, or null when there are none; owned by FreeType.</summary>
    public FtBitmapSize* AvailableSizes;

    /// <summary><c>num_charmaps</c>: the number of entries in <see cref="Charmaps"/>.</summary>
    public int NumCharmaps;

    /// <summary><c>charmaps</c>: the <c>FT_CharMap</c> array, declared <see cref="nint"/> because Text never reads it.</summary>
    public nint Charmaps;

    /// <summary><c>generic</c>: client data, unused by Text.</summary>
    public FtGeneric Generic;

    /// <summary><c>bbox</c>: the bounding box of all glyphs, in font units; scalable faces only.</summary>
    public FtBBox BBox;

    /// <summary><c>units_per_EM</c>: the font units per em; scalable faces only.</summary>
    public ushort UnitsPerEm;

    /// <summary><c>ascender</c>: the typographic ascender, in font units; scalable faces only.</summary>
    public short Ascender;

    /// <summary><c>descender</c>: the typographic descender (negative below the baseline), in font units.</summary>
    public short Descender;

    /// <summary><c>height</c>: the distance between two baselines, in font units; scalable faces only.</summary>
    public short Height;

    /// <summary><c>max_advance_width</c>: the largest advance width, in font units; scalable faces only.</summary>
    public short MaxAdvanceWidth;

    /// <summary><c>max_advance_height</c>: the largest advance height, in font units; scalable faces only.</summary>
    public short MaxAdvanceHeight;

    /// <summary><c>underline_position</c>: the underline's centre relative to the baseline, in font units.</summary>
    public short UnderlinePosition;

    /// <summary><c>underline_thickness</c>: the underline's thickness, in font units.</summary>
    public short UnderlineThickness;

    /// <summary><c>glyph</c>: the face's glyph slot.</summary>
    public FtGlyphSlotRec* Glyph;

    /// <summary><c>size</c>: the face's active size.</summary>
    public FtSizeRec* Size;

    /// <summary><c>charmap</c>: the active <c>FT_CharMap</c>, declared <see cref="nint"/> because Text never reads it.</summary>
    public nint Charmap;
}
