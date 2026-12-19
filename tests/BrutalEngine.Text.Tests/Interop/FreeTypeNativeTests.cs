using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Interop;

/// <summary>
/// The FreeType imports: their declarations against the design note's table, and the native boundary on the CI OSes
/// (docs/design/text.md section 2, "Imports").
/// </summary>
/// <remarks>
/// The native rows pass null handles that FreeType rejects before reading them, with the error codes the note's
/// probe recorded on linux-x64. A row passing proves the library and its dependencies (libpng, zlib) load from the test
/// output on that OS and that the import binds to the named export.
/// </remarks>
public sealed class FreeTypeNativeTests
{
    // FreeType error codes (freetype/fterrdef.h in Ahwoo.Brutal.FreeType 2026.10.2: lines 71, 111 and 115).
    private const int InvalidArgument = 0x06;
    private const int InvalidLibraryHandle = 0x21;
    private const int InvalidFaceHandle = 0x23;

    // FT_ENCODING_UNICODE, FT_ENC_TAG('u', 'n', 'i', 'c') (freetype/freetype.h:932).
    private const uint EncodingUnicode = 0x756E6963;

    /// <summary>
    /// Written by hand from the note's C declaration table (docs/design/text.md section 2): the C# method, the exported
    /// symbol it binds to, and the C# signature that matches the C declaration.
    /// </summary>
    private static readonly string[] _noteTable =
    [
        "AddDefaultModules -> FT_Add_Default_Modules: void (nint)",
        "BitmapConvert -> FT_Bitmap_Convert: int (nint, FtBitmap*, FtBitmap*, int)",
        "BitmapDone -> FT_Bitmap_Done: int (nint, FtBitmap*)",
        "BitmapInit -> FT_Bitmap_Init: void (FtBitmap*)",
        "DoneFace -> FT_Done_Face: int (FtFaceRec*)",
        "DoneLibrary -> FT_Done_Library: int (nint)",
        "GetCharIndex -> FT_Get_Char_Index: uint (FtFaceRec*, CULong)",
        "GetFontFormat -> FT_Get_Font_Format: byte* (FtFaceRec*)",
        "GetKerning -> FT_Get_Kerning: int (FtFaceRec*, uint, uint, uint, FtVector*)",
        "LibraryVersion -> FT_Library_Version: void (nint, int*, int*, int*)",
        "LoadGlyph -> FT_Load_Glyph: int (FtFaceRec*, uint, int)",
        "NewLibrary -> FT_New_Library: int (FtMemoryRec*, nint*)",
        "NewMemoryFace -> FT_New_Memory_Face: int (nint, byte*, CLong, CLong, FtFaceRec**)",
        "PropertySet -> FT_Property_Set: int (nint, byte*, byte*, void*)",
        "RenderGlyph -> FT_Render_Glyph: int (FtGlyphSlotRec*, int)",
        "SelectCharmap -> FT_Select_Charmap: int (FtFaceRec*, uint)",
        "SelectSize -> FT_Select_Size: int (FtFaceRec*, int)",
        "SetPixelSizes -> FT_Set_Pixel_Sizes: int (FtFaceRec*, uint, uint)",
    ];

    [Fact]
    public void Imports_MatchTheNoteTable()
    {
        const BindingFlags Declared = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MethodInfo[] methods = typeof(FreeTypeNative).GetMethods(Declared);
        List<string> actual = [];
        foreach (MethodInfo method in methods)
        {
            LibraryImportAttribute? import = method.GetCustomAttribute<LibraryImportAttribute>();
            if (import is null)
            {
                continue;
            }

            Assert.Equal("freetype", import.LibraryName);
            string parameters = string.Join(", ", method.GetParameters().Select(p => TypeName(p.ParameterType)));
            actual.Add($"{method.Name} -> {import.EntryPoint}: {TypeName(method.ReturnType)} ({parameters})");
        }

        actual.Sort(StringComparer.Ordinal);
        Assert.Equal(_noteTable, actual);
    }

    [Theory]
    [InlineData("FT_Set_Pixel_Sizes")]
    [InlineData("FT_Select_Size")]
    [InlineData("FT_Load_Glyph")]
    [InlineData("FT_Get_Kerning")]
    [InlineData("FT_Done_Face")]
    [InlineData("FT_Select_Charmap")]
    public void NullFace_FaceFunctions_ReturnInvalidFaceHandle(string function)
    {
        Assert.Equal(InvalidFaceHandle, CallWithNullFace(function));
    }

    [Fact]
    public unsafe void RenderGlyph_NullSlot_ReturnsInvalidArgument()
    {
        // Sound: FT_Render_Glyph returns Invalid_Argument for a null slot before reading it (the note's probe).
        Assert.Equal(InvalidArgument, FreeTypeNative.RenderGlyph(null, 0));
    }

    [Fact]
    public unsafe void GetCharIndex_NullFace_ReturnsZero()
    {
        // Sound: FT_Get_Char_Index returns 0 for a null face without reading it (the note's probe).
        Assert.Equal(0u, FreeTypeNative.GetCharIndex(null, new CULong('A')));
    }

    [Fact]
    public unsafe void GetFontFormat_NullFace_ReturnsNull()
    {
        // Sound: FT_Get_Font_Format returns null for a null face without reading it (the note's probe), and the
        // returned pointer is only compared, never read.
        Assert.Equal(nint.Zero, (nint)FreeTypeNative.GetFontFormat(null));
    }

    [Fact]
    public void DoneLibrary_Null_ReturnsInvalidLibraryHandle()
    {
        Assert.Equal(InvalidLibraryHandle, FreeTypeNative.DoneLibrary(0));
    }

    // Sound: every call passes a null face, which each of these functions rejects with Invalid_Face_Handle before
    // reading it (the note's probe); FT_Get_Kerning also gets a null output vector, so nothing is written.
    private static unsafe int CallWithNullFace(string function) => function switch
    {
        "FT_Set_Pixel_Sizes" => FreeTypeNative.SetPixelSizes(null, 16, 24),
        "FT_Select_Size" => FreeTypeNative.SelectSize(null, 0),
        "FT_Load_Glyph" => FreeTypeNative.LoadGlyph(null, 1, 0),
        "FT_Get_Kerning" => FreeTypeNative.GetKerning(null, 1, 2, 0, null),
        "FT_Done_Face" => FreeTypeNative.DoneFace(null),
        "FT_Select_Charmap" => FreeTypeNative.SelectCharmap(null, EncodingUnicode),
        _ => throw new ArgumentOutOfRangeException(nameof(function), function, "Not a face function of the note's probe."),
    };

    private static string TypeName(Type type)
    {
        if (type.IsPointer)
        {
            return TypeName(type.GetElementType()!) + "*";
        }

        return type == typeof(void) ? "void"
            : type == typeof(int) ? "int"
            : type == typeof(uint) ? "uint"
            : type == typeof(byte) ? "byte"
            : type == typeof(nint) ? "nint"
            : type.Name;
    }
}
