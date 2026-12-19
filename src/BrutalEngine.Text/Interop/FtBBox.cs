using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_BBox</c> (<c>freetype/ftimage.h:118-123</c>), mirrored whole: a bounding box in <c>FT_Pos</c>
/// units, with the minimum and maximum corners.
/// </summary>
/// <remarks>
/// <para>
/// <c>FT_Pos</c> is C <c>signed long</c> (<c>freetype/ftimage.h:57</c>), so every field is <see cref="CLong"/>: the
/// struct is 32 bytes on linux-x64 (LP64) and 16 on win-x64 (LLP64), matching the C layout on each OS
/// (docs/design/text.md section 2, "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size).
/// </para>
/// <para>
/// Embedded in <c>FT_FaceRec</c> (its <c>bbox</c>). A plain value: no ownership, and safe on any thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct FtBBox
{
    /// <summary><c>xMin</c>: the left edge.</summary>
    public CLong XMin;

    /// <summary><c>yMin</c>: the bottom edge.</summary>
    public CLong YMin;

    /// <summary><c>xMax</c>: the right edge.</summary>
    public CLong XMax;

    /// <summary><c>yMax</c>: the top edge.</summary>
    public CLong YMax;
}
