using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// FreeType's <c>FT_Bitmap</c> (<c>freetype/ftimage.h:275-286</c>), mirrored whole: a rendered glyph image or a
/// converted copy of one.
/// </summary>
/// <remarks>
/// <para>
/// It holds no C <c>long</c>, so its layout is the same on linux-x64 and win-x64: 40 bytes, with padding after
/// <see cref="Pitch"/> and after <see cref="PaletteMode"/> to align the pointers (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>", which tables every offset and size).
/// </para>
/// <para>
/// The caller allocates it for <c>FT_Bitmap_Init</c>, <c>FT_Bitmap_Convert</c> and <c>FT_Bitmap_Done</c>, and it is
/// embedded in <c>FT_GlyphSlotRec</c>. <see cref="Buffer"/> belongs to FreeType: a slot's buffer is valid until the
/// next load or render on that face, a converted one until <c>FT_Bitmap_Done</c>. Used on the thread that owns the
/// library that filled it.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct FtBitmap
{
    /// <summary><c>rows</c>: the number of pixel rows.</summary>
    public uint Rows;

    /// <summary><c>width</c>: the number of pixels per row.</summary>
    public uint Width;

    /// <summary><c>pitch</c>: the bytes from one row to the next; negative when the rows run bottom-up.</summary>
    public int Pitch;

    /// <summary><c>buffer</c>: the pixel bytes, owned by FreeType.</summary>
    public byte* Buffer;

    /// <summary><c>num_grays</c>: the number of gray levels, for <c>FT_PIXEL_MODE_GRAY</c> only.</summary>
    public ushort NumGrays;

    /// <summary><c>pixel_mode</c>: an <c>FT_Pixel_Mode</c> value.</summary>
    public byte PixelMode;

    /// <summary><c>palette_mode</c>: unused by FreeType.</summary>
    public byte PaletteMode;

    /// <summary><c>palette</c>: unused by FreeType.</summary>
    public void* Palette;
}
