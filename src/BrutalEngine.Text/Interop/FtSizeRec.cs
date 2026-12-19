using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// The prefix of FreeType's <c>FT_SizeRec</c> (<c>freetype/freetype.h:2011-2018</c>) up to <c>metrics</c>
/// (<c>freetype/freetype.h:2015</c>): a face's active size, read only through FreeType's pointer.
/// </summary>
/// <remarks>
/// <para>
/// The private <c>internal</c> field (<c>freetype/freetype.h:2016</c>) is not mirrored, so this struct is shorter than
/// FreeType's: 80 bytes on linux-x64 and 56 on win-x64 against FreeType's 88 and 64 (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size). It is never allocated or copied by
/// value: Text only reads fields through the <c>FT_FaceRec.size</c> pointer.
/// </para>
/// <para>
/// FreeType owns the object. The pointer is valid until <c>FT_Done_Face</c>, and <see cref="Metrics"/> changes with
/// each call that sets the face's size; Text reads it on the thread that owns the face, right after that call, and
/// copies what it keeps (docs/design/text.md section 2, "<c>unsafe</c> soundness", argument 2).
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtSizeRec
{
    /// <summary><c>face</c>: the parent face.</summary>
    public FtFaceRec* Face;

    /// <summary><c>generic</c>: client data, unused by Text.</summary>
    public FtGeneric Generic;

    /// <summary><c>metrics</c>: the scaled metrics of this size.</summary>
    public FtSizeMetrics Metrics;
}
