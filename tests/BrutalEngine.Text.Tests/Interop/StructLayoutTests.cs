using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Interop;

/// <summary>
/// The FreeType structs Text mirrors, against the design note's layout table (docs/design/text.md section 2,
/// "Per-OS struct layouts: <c>CLong</c>").
/// </summary>
/// <remarks>
/// <para>
/// Every expected value below is written by hand from the note: the C# declarations of its sketch and the offsets and
/// sizes clang measured from the pinned headers for <c>x86_64-pc-linux-gnu</c> and <c>x86_64-pc-windows-msvc</c>.
/// Nothing is generated from the code under test. The layout rows pick the column of the OS they run on:
/// win-x64 (LLP64, C <c>long</c> is 4 bytes) on Windows, linux-x64 (LP64, 8 bytes) everywhere else. CI runs them on
/// both; other OSes (osx-arm64 is LP64 too) are not run.
/// </para>
/// <para>
/// Offsets are measured with <see cref="Marshal.OffsetOf(Type, string)"/>, function-pointer fields included (.NET 11
/// lays them out as pointer-sized fields). Every mirror is blittable (integers, pointers, <see cref="CLong"/>), and the
/// runtime gives a blittable sequential struct the same layout in managed and native memory, so the marshalled offset
/// is the offset FreeType reads. Sizes are <see cref="Unsafe.SizeOf{T}"/>, the size of the managed value itself.
/// </para>
/// <para>
/// <c>FT_FaceRec</c>, <c>FT_GlyphSlotRec</c> and <c>FT_SizeRec</c> are mirrored only up to the last field Text reads,
/// so their size rows pin the prefix (the offset where FreeType's next field starts, or that plus the trailing
/// padding to pointer alignment), never FreeType's full size, which no test can measure from C#.
/// </para>
/// <para>
/// On linux-x64 alignment padding can hide a C <c>long</c> field narrowed to <see cref="int"/> (a 4-byte field before a
/// pointer keeps every later offset), and on win-x64 such a change moves nothing at all, so the field rows pin each
/// field's declared C# type as well as its name and order.
/// </para>
/// </remarks>
public sealed class StructLayoutTests
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Each mirror's instance fields in declaration order, as the note's C# sketch declares them.</summary>
    public static TheoryData<string, string[]> NoteFields => new()
    {
        { nameof(FtVector), ["X: CLong", "Y: CLong"] },
        { nameof(FtBBox), ["XMin: CLong", "YMin: CLong", "XMax: CLong", "YMax: CLong"] },
        { nameof(FtBitmapSize), ["Height: short", "Width: short", "Size: CLong", "XPpem: CLong", "YPpem: CLong"] },
        {
            nameof(FtBitmap),
            [
                "Rows: uint", "Width: uint", "Pitch: int", "Buffer: byte*", "NumGrays: ushort", "PixelMode: byte",
                "PaletteMode: byte", "Palette: void*",
            ]
        },
        { nameof(FtGeneric), ["Data: void*", "Finalizer: nint"] },
        {
            nameof(FtMemoryRec),
            [
                "User: nint",
                "Alloc: delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, void*>",
                "Free: delegate* unmanaged[Cdecl]<FtMemoryRec*, void*, void>",
                "Realloc: delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, CLong, void*, void*>",
            ]
        },
        {
            nameof(FtGlyphMetrics),
            [
                "Width: CLong", "Height: CLong", "HoriBearingX: CLong", "HoriBearingY: CLong", "HoriAdvance: CLong",
                "VertBearingX: CLong", "VertBearingY: CLong", "VertAdvance: CLong",
            ]
        },
        {
            nameof(FtSizeMetrics),
            [
                "XPpem: ushort", "YPpem: ushort", "XScale: CLong", "YScale: CLong", "Ascender: CLong", "Descender: CLong",
                "Height: CLong", "MaxAdvance: CLong",
            ]
        },
        { nameof(FtSizeRec), ["Face: FtFaceRec*", "Generic: FtGeneric", "Metrics: FtSizeMetrics"] },
        {
            nameof(FtFaceRec),
            [
                "NumFaces: CLong", "FaceIndex: CLong", "FaceFlags: CLong", "StyleFlags: CLong", "NumGlyphs: CLong",
                "FamilyName: byte*", "StyleName: byte*", "NumFixedSizes: int", "AvailableSizes: FtBitmapSize*",
                "NumCharmaps: int", "Charmaps: nint", "Generic: FtGeneric", "BBox: FtBBox", "UnitsPerEm: ushort",
                "Ascender: short", "Descender: short", "Height: short", "MaxAdvanceWidth: short",
                "MaxAdvanceHeight: short", "UnderlinePosition: short", "UnderlineThickness: short",
                "Glyph: FtGlyphSlotRec*", "Size: FtSizeRec*", "Charmap: nint",
            ]
        },
        {
            nameof(FtGlyphSlotRec),
            [
                "Library: nint", "Face: FtFaceRec*", "Next: nint", "GlyphIndex: uint", "Generic: FtGeneric",
                "Metrics: FtGlyphMetrics", "LinearHoriAdvance: CLong", "LinearVertAdvance: CLong", "Advance: FtVector",
                "Format: uint", "Bitmap: FtBitmap", "BitmapLeft: int", "BitmapTop: int",
            ]
        },
    };

    /// <summary>The note's table: every field's offset in bytes, linux-x64 then win-x64.</summary>
    public static TheoryData<string, string, int, int> NoteOffsets => new()
    {
        // FT_Vector (freetype/ftimage.h:75-80): x 0/0, y 8/4.
        { nameof(FtVector), "X", 0, 0 },
        { nameof(FtVector), "Y", 8, 4 },

        // FT_BBox (freetype/ftimage.h:118-123): xMin 0/0, yMin 8/4, xMax 16/8, yMax 24/12.
        { nameof(FtBBox), "XMin", 0, 0 },
        { nameof(FtBBox), "YMin", 8, 4 },
        { nameof(FtBBox), "XMax", 16, 8 },
        { nameof(FtBBox), "YMax", 24, 12 },

        // FT_Bitmap_Size (freetype/freetype.h:506-516): height 0=, width 2=, size 8/4, x_ppem 16/8, y_ppem 24/12.
        { nameof(FtBitmapSize), "Height", 0, 0 },
        { nameof(FtBitmapSize), "Width", 2, 2 },
        { nameof(FtBitmapSize), "Size", 8, 4 },
        { nameof(FtBitmapSize), "XPpem", 16, 8 },
        { nameof(FtBitmapSize), "YPpem", 24, 12 },

        // FT_Bitmap (freetype/ftimage.h:275-286): rows 0=, width 4=, pitch 8=, buffer 16=, num_grays 24=,
        // pixel_mode 26=, palette_mode 27=, palette 32=.
        { nameof(FtBitmap), "Rows", 0, 0 },
        { nameof(FtBitmap), "Width", 4, 4 },
        { nameof(FtBitmap), "Pitch", 8, 8 },
        { nameof(FtBitmap), "Buffer", 16, 16 },
        { nameof(FtBitmap), "NumGrays", 24, 24 },
        { nameof(FtBitmap), "PixelMode", 26, 26 },
        { nameof(FtBitmap), "PaletteMode", 27, 27 },
        { nameof(FtBitmap), "Palette", 32, 32 },

        // FT_Generic (freetype/fttypes.h:468-473): data 0=, finalizer 8=.
        { nameof(FtGeneric), "Data", 0, 0 },
        { nameof(FtGeneric), "Finalizer", 8, 8 },

        // struct FT_MemoryRec_ (freetype/ftsystem.h:169-175): user 0=, alloc 8=, free 16=, realloc 24=.
        { nameof(FtMemoryRec), "User", 0, 0 },
        { nameof(FtMemoryRec), "Alloc", 8, 8 },
        { nameof(FtMemoryRec), "Free", 16, 16 },
        { nameof(FtMemoryRec), "Realloc", 24, 24 },

        // FT_Glyph_Metrics (freetype/freetype.h:444-457): width 0/0, height 8/4, horiBearingX 16/8,
        // horiBearingY 24/12, horiAdvance 32/16, vertBearingX 40/20, vertBearingY 48/24, vertAdvance 56/28.
        { nameof(FtGlyphMetrics), "Width", 0, 0 },
        { nameof(FtGlyphMetrics), "Height", 8, 4 },
        { nameof(FtGlyphMetrics), "HoriBearingX", 16, 8 },
        { nameof(FtGlyphMetrics), "HoriBearingY", 24, 12 },
        { nameof(FtGlyphMetrics), "HoriAdvance", 32, 16 },
        { nameof(FtGlyphMetrics), "VertBearingX", 40, 20 },
        { nameof(FtGlyphMetrics), "VertBearingY", 48, 24 },
        { nameof(FtGlyphMetrics), "VertAdvance", 56, 28 },

        // FT_Size_Metrics (freetype/freetype.h:1974-1987): x_ppem 0=, y_ppem 2=, x_scale 8/4, y_scale 16/8,
        // ascender 24/12, descender 32/16, height 40/20, max_advance 48/24.
        { nameof(FtSizeMetrics), "XPpem", 0, 0 },
        { nameof(FtSizeMetrics), "YPpem", 2, 2 },
        { nameof(FtSizeMetrics), "XScale", 8, 4 },
        { nameof(FtSizeMetrics), "YScale", 16, 8 },
        { nameof(FtSizeMetrics), "Ascender", 24, 12 },
        { nameof(FtSizeMetrics), "Descender", 32, 16 },
        { nameof(FtSizeMetrics), "Height", 40, 20 },
        { nameof(FtSizeMetrics), "MaxAdvance", 48, 24 },

        // FT_SizeRec (freetype/freetype.h:2011-2018), prefix: face 0=, generic 8=, metrics 24=.
        { nameof(FtSizeRec), "Face", 0, 0 },
        { nameof(FtSizeRec), "Generic", 8, 8 },
        { nameof(FtSizeRec), "Metrics", 24, 24 },

        // FT_FaceRec (freetype/freetype.h:1229-1283), prefix up to charmap: num_faces 0/0, face_index 8/4,
        // face_flags 16/8, style_flags 24/12, num_glyphs 32/16, family_name 40/24, style_name 48/32,
        // num_fixed_sizes 56/40, available_sizes 64/48, num_charmaps 72/56, charmaps 80/64, generic 88/72,
        // bbox 104/88, units_per_EM 136/104, ascender 138/106, descender 140/108, height 142/110,
        // max_advance_width 144/112, max_advance_height 146/114, underline_position 148/116,
        // underline_thickness 150/118, glyph 152/120, size 160/128, charmap 168/136.
        { nameof(FtFaceRec), "NumFaces", 0, 0 },
        { nameof(FtFaceRec), "FaceIndex", 8, 4 },
        { nameof(FtFaceRec), "FaceFlags", 16, 8 },
        { nameof(FtFaceRec), "StyleFlags", 24, 12 },
        { nameof(FtFaceRec), "NumGlyphs", 32, 16 },
        { nameof(FtFaceRec), "FamilyName", 40, 24 },
        { nameof(FtFaceRec), "StyleName", 48, 32 },
        { nameof(FtFaceRec), "NumFixedSizes", 56, 40 },
        { nameof(FtFaceRec), "AvailableSizes", 64, 48 },
        { nameof(FtFaceRec), "NumCharmaps", 72, 56 },
        { nameof(FtFaceRec), "Charmaps", 80, 64 },
        { nameof(FtFaceRec), "Generic", 88, 72 },
        { nameof(FtFaceRec), "BBox", 104, 88 },
        { nameof(FtFaceRec), "UnitsPerEm", 136, 104 },
        { nameof(FtFaceRec), "Ascender", 138, 106 },
        { nameof(FtFaceRec), "Descender", 140, 108 },
        { nameof(FtFaceRec), "Height", 142, 110 },
        { nameof(FtFaceRec), "MaxAdvanceWidth", 144, 112 },
        { nameof(FtFaceRec), "MaxAdvanceHeight", 146, 114 },
        { nameof(FtFaceRec), "UnderlinePosition", 148, 116 },
        { nameof(FtFaceRec), "UnderlineThickness", 150, 118 },
        { nameof(FtFaceRec), "Glyph", 152, 120 },
        { nameof(FtFaceRec), "Size", 160, 128 },
        { nameof(FtFaceRec), "Charmap", 168, 136 },

        // FT_GlyphSlotRec (freetype/freetype.h:2264-2298), prefix up to bitmap_top: library 0=, face 8=, next 16=,
        // glyph_index 24=, generic 32=, metrics 48=, linearHoriAdvance 112/80, linearVertAdvance 120/84,
        // advance 128/88, format 144/96, bitmap 152/104, bitmap_left 192/144, bitmap_top 196/148.
        { nameof(FtGlyphSlotRec), "Library", 0, 0 },
        { nameof(FtGlyphSlotRec), "Face", 8, 8 },
        { nameof(FtGlyphSlotRec), "Next", 16, 16 },
        { nameof(FtGlyphSlotRec), "GlyphIndex", 24, 24 },
        { nameof(FtGlyphSlotRec), "Generic", 32, 32 },
        { nameof(FtGlyphSlotRec), "Metrics", 48, 48 },
        { nameof(FtGlyphSlotRec), "LinearHoriAdvance", 112, 80 },
        { nameof(FtGlyphSlotRec), "LinearVertAdvance", 120, 84 },
        { nameof(FtGlyphSlotRec), "Advance", 128, 88 },
        { nameof(FtGlyphSlotRec), "Format", 144, 96 },
        { nameof(FtGlyphSlotRec), "Bitmap", 152, 104 },
        { nameof(FtGlyphSlotRec), "BitmapLeft", 192, 144 },
        { nameof(FtGlyphSlotRec), "BitmapTop", 196, 148 },
    };

    /// <summary>
    /// The note's table: every mirror's size in bytes, linux-x64 then win-x64. For the three prefix mirrors it is the
    /// mirrored prefix (the note's "prefix" figure), not FreeType's full struct.
    /// </summary>
    public static TheoryData<string, int, int> NoteSizes => new()
    {
        { nameof(FtVector), 16, 8 },
        { nameof(FtBBox), 32, 16 },
        { nameof(FtBitmapSize), 32, 16 },
        { nameof(FtBitmap), 40, 40 },
        { nameof(FtGeneric), 16, 16 },
        { nameof(FtMemoryRec), 32, 32 },
        { nameof(FtGlyphMetrics), 64, 32 },
        { nameof(FtSizeMetrics), 56, 28 },
        { nameof(FtSizeRec), 80, 56 },
        { nameof(FtFaceRec), 176, 144 },
        { nameof(FtGlyphSlotRec), 200, 152 },
    };

    [Theory]
    [MemberData(nameof(NoteFields))]
    public void Fields_MatchTheNote(string structName, string[] expected)
    {
        Type type = Mirror(structName);

        // Declaration order is metadata order: sorting by token keeps it whatever order reflection returns.
        string[] actual = type.GetFields(InstanceFields)
            .OrderBy(field => field.MetadataToken)
            .Select(field => $"{field.Name}: {CSharpName(field.GetModifiedFieldType())}")
            .ToArray();

        Assert.True(type.IsLayoutSequential, $"{structName} is not LayoutKind.Sequential.");
        Assert.True(type.IsNotPublic, $"{structName} is public.");
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(NoteOffsets))]
    public void Offsets_MatchTheNote_OnThisOs(string structName, string fieldName, int linuxOffset, int windowsOffset)
    {
        int expected = OperatingSystem.IsWindows() ? windowsOffset : linuxOffset;

        nint actual = Marshal.OffsetOf(Mirror(structName), fieldName);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(NoteSizes))]
    public void Sizes_MatchTheNote_OnThisOs(string structName, int linuxSize, int windowsSize)
    {
        int expected = OperatingSystem.IsWindows() ? windowsSize : linuxSize;

        int actual = structName switch
        {
            nameof(FtVector) => Unsafe.SizeOf<FtVector>(),
            nameof(FtBBox) => Unsafe.SizeOf<FtBBox>(),
            nameof(FtBitmapSize) => Unsafe.SizeOf<FtBitmapSize>(),
            nameof(FtBitmap) => Unsafe.SizeOf<FtBitmap>(),
            nameof(FtGeneric) => Unsafe.SizeOf<FtGeneric>(),
            nameof(FtMemoryRec) => Unsafe.SizeOf<FtMemoryRec>(),
            nameof(FtGlyphMetrics) => Unsafe.SizeOf<FtGlyphMetrics>(),
            nameof(FtSizeMetrics) => Unsafe.SizeOf<FtSizeMetrics>(),
            nameof(FtSizeRec) => Unsafe.SizeOf<FtSizeRec>(),
            nameof(FtFaceRec) => Unsafe.SizeOf<FtFaceRec>(),
            nameof(FtGlyphSlotRec) => Unsafe.SizeOf<FtGlyphSlotRec>(),
            _ => throw new ArgumentOutOfRangeException(nameof(structName), structName, "Not a mirrored struct."),
        };

        Assert.Equal(expected, actual);
    }

    private static Type Mirror(string structName)
    {
        Type? type = typeof(FtVector).Assembly.GetType($"{typeof(FtVector).Namespace}.{structName}");
        Assert.NotNull(type);
        Assert.True(type.IsValueType, $"{structName} is not a struct.");
        return type;
    }

    /// <summary>
    /// The C# spelling of a field type: keywords for primitives, <c>*</c> for pointers, and the full
    /// <c>delegate* unmanaged[Cdecl]&lt;...&gt;</c> signature for function pointers (from the modified type, which
    /// carries the calling convention), so a changed callback signature fails here even when the layout is unchanged.
    /// </summary>
    private static string CSharpName(Type type)
    {
        if (type.IsFunctionPointer)
        {
            string conventions = string.Join(", ", type.GetFunctionPointerCallingConventions().Select(c => c.Name.Replace("CallConv", string.Empty, StringComparison.Ordinal)));
            string kind = type.IsUnmanagedFunctionPointer ? $"unmanaged[{conventions}]" : "managed";
            string types = string.Join(", ", type.GetFunctionPointerParameterTypes().Append(type.GetFunctionPointerReturnType()).Select(CSharpName));
            return $"delegate* {kind}<{types}>";
        }

        if (type.IsPointer)
        {
            return CSharpName(type.GetElementType()!) + "*";
        }

        Type plain = type.UnderlyingSystemType;
        return plain == typeof(void) ? "void"
            : plain == typeof(byte) ? "byte"
            : plain == typeof(short) ? "short"
            : plain == typeof(ushort) ? "ushort"
            : plain == typeof(int) ? "int"
            : plain == typeof(uint) ? "uint"
            : plain == typeof(long) ? "long"
            : plain == typeof(ulong) ? "ulong"
            : plain == typeof(nint) ? "nint"
            : plain == typeof(nuint) ? "nuint"
            : plain.Name;
    }
}
