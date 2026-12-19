using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Size_Metrics</c> (<c>freetype/freetype.h:1974-1987</c>), mirrored whole: the scaled metrics of a
/// face's active size.
/// </summary>
/// <remarks>
/// <para>
/// <c>x_ppem</c> and <c>y_ppem</c> are <c>FT_UShort</c> (<c>freetype/fttypes.h:210</c>); the scales are <c>FT_Fixed</c>
/// (<c>freetype/fttypes.h:288</c>) and the rest <c>FT_Pos</c> (<c>freetype/ftimage.h:57</c>), both C
/// <c>signed long</c>, so those six are <see cref="CLong"/>: the struct is 56 bytes on linux-x64 (LP64) and 28 on win-x64
/// (LLP64), matching the C layout on each OS (docs/design/text.md section 2, "Per-OS struct layouts: <c>CLong</c>",
/// which tables every offset and size).
/// </para>
/// <para>
/// Embedded in <c>FT_SizeRec</c> (its <c>metrics</c>) and read through the face's size pointer, on the thread that owns
/// the face, after the call that set the size. A plain value: no ownership, and a copy is safe on any thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct FtSizeMetrics
{
    /// <summary><c>x_ppem</c>: the horizontal pixels per em.</summary>
    public ushort XPpem;

    /// <summary><c>y_ppem</c>: the vertical pixels per em.</summary>
    public ushort YPpem;

    /// <summary><c>x_scale</c>: the 16.16 scale from horizontal font units to 26.6 fractional pixels.</summary>
    public CLong XScale;

    /// <summary><c>y_scale</c>: the 16.16 scale from vertical font units to 26.6 fractional pixels.</summary>
    public CLong YScale;

    /// <summary><c>ascender</c>: the ascender, in 26.6 fractional pixels.</summary>
    public CLong Ascender;

    /// <summary><c>descender</c>: the descender (negative below the baseline), in 26.6 fractional pixels.</summary>
    public CLong Descender;

    /// <summary><c>height</c>: the distance between two baselines, in 26.6 fractional pixels.</summary>
    public CLong Height;

    /// <summary><c>max_advance</c>: the largest horizontal advance, in 26.6 fractional pixels.</summary>
    public CLong MaxAdvance;
}
