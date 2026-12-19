using System.Runtime.InteropServices;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// The FreeType functions Text calls, declared from the pinned headers of <c>Ahwoo.Brutal.FreeType</c> 2026.10.2
/// (FreeType 2.14.3), which ships no C# bindings (docs/design/text.md section 2, "Imports", with the C declaration and
/// header line of each).
/// </summary>
/// <remarks>
/// <para>
/// Every signature is blittable (pointers, <see cref="int"/>, <see cref="uint"/>, <see cref="CLong"/>,
/// <see cref="CULong"/>) and the assembly disables runtime marshalling, so each import compiles to a direct call with
/// nothing marshalled. <c>FT_Error</c>, <c>FT_Int</c>, <c>FT_Int32</c> and the C enums <c>FT_Encoding</c> and
/// <c>FT_Render_Mode</c> are <see cref="int"/> or <see cref="uint"/>; <c>FT_Long</c> and <c>FT_ULong</c> are C
/// <c>long</c>, whose size differs per OS, hence <see cref="CLong"/> and <see cref="CULong"/>. <c>FT_Library</c> is an
/// opaque handle (<see cref="nint"/>).
/// </para>
/// <para>
/// <c>"freetype"</c> resolves through the runtime's default probing (<c>freetype.dll</c> on win-x64,
/// <c>libfreetype.so</c> on linux-x64), and its dependencies load from the same folder. No
/// <see cref="NativeLibrary.SetDllImportResolver"/> is registered, so Text adds no process-global state. Each import is
/// bound on its first call, on the JIT and in NativeAOT alike.
/// </para>
/// <para>
/// <c>FT_Init_FreeType</c> is deliberately absent: it reads the <c>FREETYPE_PROPERTIES</c> environment variable, so
/// Text creates its library with <c>FT_New_Library</c> and <c>FT_Add_Default_Modules</c> instead.
/// </para>
/// <para>
/// Thread safety: FreeType's own rules apply; a library and its faces are used from one thread at a time.
/// </para>
/// </remarks>
internal static unsafe partial class FreeTypeNative
{
    private const string Library = "freetype";

    [LibraryImport(Library, EntryPoint = "FT_New_Library")]
    internal static partial int NewLibrary(FtMemoryRec* memory, nint* library);

    [LibraryImport(Library, EntryPoint = "FT_Add_Default_Modules")]
    internal static partial void AddDefaultModules(nint library);

    [LibraryImport(Library, EntryPoint = "FT_Done_Library")]
    internal static partial int DoneLibrary(nint library);

    [LibraryImport(Library, EntryPoint = "FT_Library_Version")]
    internal static partial void LibraryVersion(nint library, int* major, int* minor, int* patch);

    [LibraryImport(Library, EntryPoint = "FT_Property_Set")]
    internal static partial int PropertySet(nint library, byte* module, byte* property, void* value);

    [LibraryImport(Library, EntryPoint = "FT_New_Memory_Face")]
    internal static partial int NewMemoryFace(nint library, byte* fileBase, CLong fileSize, CLong faceIndex, FtFaceRec** face);

    [LibraryImport(Library, EntryPoint = "FT_Done_Face")]
    internal static partial int DoneFace(FtFaceRec* face);

    [LibraryImport(Library, EntryPoint = "FT_Get_Font_Format")]
    internal static partial byte* GetFontFormat(FtFaceRec* face);

    [LibraryImport(Library, EntryPoint = "FT_Select_Charmap")]
    internal static partial int SelectCharmap(FtFaceRec* face, uint encoding);

    [LibraryImport(Library, EntryPoint = "FT_Set_Pixel_Sizes")]
    internal static partial int SetPixelSizes(FtFaceRec* face, uint width, uint height);

    [LibraryImport(Library, EntryPoint = "FT_Select_Size")]
    internal static partial int SelectSize(FtFaceRec* face, int strikeIndex);

    [LibraryImport(Library, EntryPoint = "FT_Get_Char_Index")]
    internal static partial uint GetCharIndex(FtFaceRec* face, CULong charCode);

    [LibraryImport(Library, EntryPoint = "FT_Load_Glyph")]
    internal static partial int LoadGlyph(FtFaceRec* face, uint glyphIndex, int loadFlags);

    [LibraryImport(Library, EntryPoint = "FT_Render_Glyph")]
    internal static partial int RenderGlyph(FtGlyphSlotRec* slot, int renderMode);

    [LibraryImport(Library, EntryPoint = "FT_Get_Kerning")]
    internal static partial int GetKerning(FtFaceRec* face, uint left, uint right, uint kernMode, FtVector* kerning);

    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Init")]
    internal static partial void BitmapInit(FtBitmap* bitmap);

    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Convert")]
    internal static partial int BitmapConvert(nint library, FtBitmap* source, FtBitmap* target, int alignment);

    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Done")]
    internal static partial int BitmapDone(nint library, FtBitmap* bitmap);
}
