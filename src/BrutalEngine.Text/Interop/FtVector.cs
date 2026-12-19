using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Vector</c> (<c>freetype/ftimage.h:75-80</c>), mirrored whole: a 2D vector in <c>FT_Pos</c> units
/// (26.6 fixed point or font units, depending on the call that fills it).
/// </summary>
/// <remarks>
/// <para>
/// <c>FT_Pos</c> is C <c>signed long</c> (<c>freetype/ftimage.h:57</c>), so both fields are <see cref="CLong"/>: the
/// struct is 16 bytes on linux-x64 (LP64) and 8 on win-x64 (LLP64), matching the C layout on each OS
/// (docs/design/text.md section 2, "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size).
/// </para>
/// <para>
/// The output of <c>FT_Get_Kerning</c>, and embedded in <c>FT_GlyphSlotRec</c> (its <c>advance</c>). A plain value: no
/// ownership, and safe on any thread.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct FtVector
{
    /// <summary><c>x</c>: the horizontal component.</summary>
    public CLong X;

    /// <summary><c>y</c>: the vertical component.</summary>
    public CLong Y;
}
