using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Bitmap_Size</c> (<c>freetype/freetype.h:506-516</c>), mirrored whole: one bitmap strike of a
/// face.
/// </summary>
/// <remarks>
/// <para>
/// <c>FT_Short</c> is C <c>short</c>; <c>FT_Pos</c> is C <c>signed long</c> (<c>freetype/ftimage.h:57</c>), so
/// <see cref="Size"/>, <see cref="XPpem"/> and <see cref="YPpem"/> are <see cref="CLong"/>: the struct is 32 bytes on
/// linux-x64 (LP64) and 16 on win-x64 (LLP64), matching the C layout on each OS (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size).
/// </para>
/// <para>
/// The element type of <c>FT_FaceRec.available_sizes</c>, an array FreeType owns until <c>FT_Done_Face</c>. A plain
/// value: no ownership, and safe on any thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct FtBitmapSize
{
    /// <summary><c>height</c>: the vertical distance between two baselines, in pixels.</summary>
    public short Height;

    /// <summary><c>width</c>: the average glyph width, in pixels.</summary>
    public short Width;

    /// <summary><c>size</c>: the nominal size of the strike, in 26.6 fractional points.</summary>
    public CLong Size;

    /// <summary><c>x_ppem</c>: the horizontal pixels per em, in 26.6 fractional pixels.</summary>
    public CLong XPpem;

    /// <summary><c>y_ppem</c>: the vertical pixels per em, in 26.6 fractional pixels.</summary>
    public CLong YPpem;
}
