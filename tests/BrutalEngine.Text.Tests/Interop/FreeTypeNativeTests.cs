using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Interop;

/// <summary>
/// The FreeType imports: their declarations against the design note's table (docs/design/text.md section 2,
/// "Imports").
/// </summary>
public sealed class FreeTypeNativeTests
{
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
