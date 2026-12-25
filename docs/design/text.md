# Design: text (`BrutalEngine.Text`)

## Purpose

`BrutalEngine.Text` loads fonts with FreeType, rasterises glyphs as coverage bitmaps or signed distance fields into CPU-side glyph atlases, lays out lines (line breaking, alignment, kerning, fallback fonts, rich-text styles and inline icons), answers the caret, hit-test and selection queries text editing needs, and bakes and loads the cooked font asset ([Architecture 3.12](../03-architecture.md#312-text-brutalenginetext); [roadmap M2](../09-roadmap.md#m2-2d-essentials-03)). It is an L3 library (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:28`). This note is the API sketch for the Text code issues (section 14). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)).

**The contract with the 2D renderer** (fixed for this note and the materials and text-drawing note, #293): **Text references no Graphics type.** It produces CPU-side atlas pages (`R8Unorm` texels, a dirty region and a version per page, section 5) and positioned glyphs (section 6) carrying rich-text colours and inline-icon ids. Rendering2D owns the GPU textures that mirror the pages, uploads their dirty regions, resolves icon ids, and draws bitmap and SDF text with outlines and shadows. Rendering2D already references Text through the listed edge Rendering2D → Text (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:62`), so Text never references Rendering2D. Reason: the cooker bakes fonts through Text with no GPU device, and Text's tests need none. Neither the 2D renderer note (#289) nor #293 has a draft on GitHub as this note is written; #293 adopts this section and section 5 unchanged or reports a mismatch.

- Decision (maintainer, 2026-11-27): **asset layering.** Text provides the font loader (kind `FONT`, reserved by the [assets note](assets.md#1-identity)) through the listed same-layer edge `Text -> Assets`, added by the issue that adds the loader (section 14); Assets never references Text. Fonts are referenced from saved data as `AssetRef<Font>` ([assets note](assets.md#references-from-scenes-and-code)).
- Decision (maintainer, 2026-11-27): **host-agnostic.** Text never references Runtime. Its one per-frame call is `TextSystem.BeginFrame` (section 10); until the Runtime installs Text by default, a game calls it from its own `EngineModule`.
- Decision (maintainer, 2026-11-27): **`R8Unorm` atlases in M2**; colour (emoji) glyphs are out of scope.
- The coordinator's clarification on #290 (comment 7837529621): Text designs its side of the UI core's text editing ([ADR-0024](../adr/0024-ui-core.md)): carets, hit-testing, selections, IME composition display and high-DPI quality (sections 4 and 6).

**The project (ADR-0016).** `src/BrutalEngine.Text/BrutalEngine.Text.csproj` declares exactly `<BrutalEngineMilestone>2</BrutalEngineMilestone>` and never sets `IsPackable` or `BrutalEngineReleaseMilestone` ([ADR-0016](../adr/0016-trunk-based-milestones.md), decision 3); the release milestone is 2 (`src/Directory.Build.props:30`), so Text ships in 0.3.0. Its CHANGELOG entries go under `## [Unreleased]` (`CHANGELOG.md:10`). It references Core and Assets and one package, `Ahwoo.Brutal.FreeType` 2026.10.2 ([Tech stack](../02-tech-stack.md#brutal-packages-used)), whose central version the first code issue adds to `Directory.Packages.props`. That package depends on `Ahwoo.BRUTAL.Core` 2026.10.4, the version the releasing projects already resolve (`src/BrutalEngine.Platform.Sdl3/packages.lock.json:45-47`), and on `Ahwoo.BRUTAL.ZLib` 2026.10.2, which no project resolves yet; transitive pinning (`Directory.Packages.props:5`) therefore changes no existing graph. The first code issue also adds `Text` to `FULL_TIER_PATHS` (`.github/scripts/ci-tier.sh:16`) with a case in `ci-tier-test.sh`, because Text loads natives.

## 1. Public types

```csharp
namespace BrutalEngine.Text;

public sealed class TextSystem : IDisposable                       // owner thread: every member checks it
{
    public static Result<TextSystem> Create(TextSystemOptions options);
    public TextSystemOptions Options { get; }
    public string FreeTypeVersion { get; }                         // "2.14.3", read once at Create
    public GlyphAtlas BitmapAtlas { get; }                         // section 5
    public GlyphAtlas SdfAtlas { get; }
    public TextStatistics Statistics { get; }
    public Result<Font> LoadFont(ReadOnlySpan<byte> data, in FontOptions options);   // copies data (section 3)
    public void Layout(ReadOnlySpan<char> text, in TextLayoutOptions options, TextLayout destination);
    public void Layout(RichTextBuffer text, in TextLayoutOptions options, TextLayout destination);
    public TextMeasurement Measure(ReadOnlySpan<char> text, in TextLayoutOptions options);
    public void BeginFrame();                                      // section 10
    public void Dispose();
}

public sealed record TextSystemOptions
{
    public required INativeAllocator Allocator { get; init; }      // FreeType's memory, font bytes, pages; the caller owns it
    public Logger? Logger { get; init; }                           // category "Text"; null logs nothing
    public int AtlasPageSize { get; init; } = 1024;                // texels per side: a power of two, 256 to 4,096
    public int MaxDynamicPages { get; init; } = 4;                 // per atlas, 1 to 64
    public int MaxCachedGlyphs { get; init; } = 16384;             // per atlas, and the metrics cache's size; 256 to 1,048,576
    public long MaxFontBytes { get; init; } = 64L * 1024 * 1024;   // per LoadFont, 1 to 256 MiB
}

public sealed class Font : IDisposable                             // owner thread of its TextSystem
{
    public FontId Id { get; }                                      // unique in its system, never reused; counts from 1, by the loads that succeed
    public string FamilyName { get; }                              // FT_FaceRec.family_name; "" when the font has none
    public string StyleName { get; }
    public string Name { get; }                                    // FontOptions.Name, else made of the file's names (section 3)
    public FontFormat Format { get; }
    public bool IsScalable { get; }                                // outlines; false for bitmap-only fonts
    public bool HasKerning { get; }                                // a `kern` table FreeType reads (section 6)
    public int UnitsPerEm { get; }
    public int GlyphCount { get; }
    public FontOptions Options { get; }
    public ReadOnlySpan<int> BakedSizes { get; }                   // from a cooked payload (section 9); empty otherwise
    public bool IsDisposed { get; }
    public bool HasGlyph(int codePoint);                           // ArgumentOutOfRangeException outside 0..0x10FFFF
    public void Dispose();                                         // idempotent
}

public readonly record struct FontId(uint Value);

public readonly record struct FontOptions
{
    public int FaceIndex { get; init; }                            // in a collection; 0 to 65,535, and below num_faces
    public FontRenderMode DefaultMode { get; init; }               // a hint for UI defaults; layout takes the mode per call
    public FontHinting Hinting { get; init; }                      // bitmap mode only
    public int SdfSpread { get; init; } = 8;                       // pixels at the raster size, 2 to 32 (section 4)
    public int SdfRasterSize { get; init; } = 48;                  // pixels, 8 to 256; used when BakedSizes is empty
    public string? Name { get; init; }                             // for messages and debug names; 1 to 256 characters
}

public enum FontRenderMode { Bitmap = 0, Sdf }
public enum FontHinting { Normal = 0, Light, None, Mono }          // Mono: pixel fonts, exact pixel output
public enum FontFormat { TrueType = 1, Cff }

public readonly record struct GlyphKey(FontId Font, uint GlyphIndex, int PixelSize, FontRenderMode Mode, FontHinting Hinting);

public readonly record struct TextStatistics
{
    public int FontCount { get; init; }
    public int CachedGlyphs { get; init; }                         // both atlases
    public int PagesInUse { get; init; }
    public long PageBytes { get; init; }                           // native bytes held by pages
    public long GlyphsRasterised { get; init; }                    // since Create
    public long PagesEvicted { get; init; }
    public long AtlasOverflows { get; init; }                      // glyphs left non-resident (section 5)
    public long MetricsCacheClears { get; init; }
}
```

The layout types (`TextLayoutOptions`, `TextLayout`, `PositionedGlyph`, `TextLine` and the query results) are in section 6, the atlas types in section 5, the rich-text types in section 7, the asset types in section 9. No signature in this note names a binding type or a Graphics type; `BindingSurfaceRule` ([architecture tests](architecture-tests.md#rules)) enforces the first, and the project not referencing Graphics enforces the second. Positions and sizes are `System.Numerics.Vector2` in **content units** (section 4).

## 2. FreeType interop

**BRUTAL ships no FreeType bindings.** The package's `lib/net10.0/Brutal.FreeType.dll` (5 KB) declares no types, and its README says "There are currently no C# bindings in this package, as it is only used by other BRUTAL packages"; the BRUTAL source folder `Brutal.FreeType/` holds only `LICENSES/`. Text declares its own imports. What the package ships (`Ahwoo.Brutal.FreeType` 2026.10.2, checked by unpacking it): FreeType 2.14.3 (`freetype/freetype.h:5170-5172`), `runtimes/win-x64/native/freetype.dll` and `png18.dll`, `runtimes/linux-x64/native/libfreetype.so` (with identical copies named `.so.6` and `.so.6.20.6`: SONAME `libfreetype.so.6`, RUNPATH `$ORIGIN`, needing `libpng18.so.18` and `libzlib.so.1`, the latter from `Ahwoo.BRUTAL.ZLib`), the public C headers under `build/natives/include/`, and `LICENSES/`. Header cites below are paths under `build/natives/include/` of that package.

### Imports

```csharp
namespace BrutalEngine.Text.Interop;                               // internal; [assembly: DisableRuntimeMarshalling]

internal static unsafe partial class FreeTypeNative
{
    private const string Library = "freetype";
    [LibraryImport(Library, EntryPoint = "FT_New_Library")] internal static partial int NewLibrary(FtMemoryRec* memory, nint* library);
    [LibraryImport(Library, EntryPoint = "FT_Add_Default_Modules")] internal static partial void AddDefaultModules(nint library);
    [LibraryImport(Library, EntryPoint = "FT_Done_Library")] internal static partial int DoneLibrary(nint library);
    [LibraryImport(Library, EntryPoint = "FT_Library_Version")] internal static partial void LibraryVersion(nint library, int* major, int* minor, int* patch);
    [LibraryImport(Library, EntryPoint = "FT_Property_Set")] internal static partial int PropertySet(nint library, byte* module, byte* property, void* value);
    [LibraryImport(Library, EntryPoint = "FT_New_Memory_Face")] internal static partial int NewMemoryFace(nint library, byte* fileBase, CLong fileSize, CLong faceIndex, FtFaceRec** face);
    [LibraryImport(Library, EntryPoint = "FT_Done_Face")] internal static partial int DoneFace(FtFaceRec* face);
    [LibraryImport(Library, EntryPoint = "FT_Get_Font_Format")] internal static partial byte* GetFontFormat(FtFaceRec* face);
    [LibraryImport(Library, EntryPoint = "FT_Select_Charmap")] internal static partial int SelectCharmap(FtFaceRec* face, uint encoding);
    [LibraryImport(Library, EntryPoint = "FT_Set_Pixel_Sizes")] internal static partial int SetPixelSizes(FtFaceRec* face, uint width, uint height);
    [LibraryImport(Library, EntryPoint = "FT_Select_Size")] internal static partial int SelectSize(FtFaceRec* face, int strikeIndex);
    [LibraryImport(Library, EntryPoint = "FT_Get_Char_Index")] internal static partial uint GetCharIndex(FtFaceRec* face, CULong charCode);
    [LibraryImport(Library, EntryPoint = "FT_Load_Glyph")] internal static partial int LoadGlyph(FtFaceRec* face, uint glyphIndex, int loadFlags);
    [LibraryImport(Library, EntryPoint = "FT_Render_Glyph")] internal static partial int RenderGlyph(FtGlyphSlotRec* slot, int renderMode);
    [LibraryImport(Library, EntryPoint = "FT_Get_Kerning")] internal static partial int GetKerning(FtFaceRec* face, uint left, uint right, uint kernMode, FtVector* kerning);
    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Init")] internal static partial void BitmapInit(FtBitmap* bitmap);
    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Convert")] internal static partial int BitmapConvert(nint library, FtBitmap* source, FtBitmap* target, int alignment);
    [LibraryImport(Library, EntryPoint = "FT_Bitmap_Done")] internal static partial int BitmapDone(nint library, FtBitmap* bitmap);
}
```

| C declaration (pinned headers) | Cite |
|-----------------|------|
| `FT_Error FT_New_Library(FT_Memory memory, FT_Library *alibrary)` | `freetype/ftmodapi.h:590-591` |
| `void FT_Add_Default_Modules(FT_Library library)` | `freetype/ftmodapi.h:719` |
| `FT_Error FT_Done_Library(FT_Library library)` | `freetype/ftmodapi.h:615` |
| `void FT_Library_Version(FT_Library, FT_Int *amajor, FT_Int *aminor, FT_Int *apatch)` | `freetype/freetype.h:5208-5211` |
| `FT_Error FT_Property_Set(FT_Library, const FT_String *module_name, const FT_String *property_name, const void *value)` | `freetype/ftmodapi.h:413-416` |
| `FT_Error FT_New_Memory_Face(FT_Library, const FT_Byte *file_base, FT_Long file_size, FT_Long face_index, FT_Face *aface)` | `freetype/freetype.h:2614-2618` |
| `FT_Error FT_Done_Face(FT_Face face)` | `freetype/freetype.h:2879` |
| `const char* FT_Get_Font_Format(FT_Face face)` | `freetype/ftfntfmt.h:77` |
| `FT_Error FT_Select_Charmap(FT_Face, FT_Encoding encoding)` with `FT_ENCODING_UNICODE` (`'u','n','i','c'`) | `freetype/freetype.h:4110-4111`, `freetype/freetype.h:932` |
| `FT_Error FT_Set_Pixel_Sizes(FT_Face, FT_UInt pixel_width, FT_UInt pixel_height)` | `freetype/freetype.h:3176-3178` |
| `FT_Error FT_Select_Size(FT_Face, FT_Int strike_index)` | `freetype/freetype.h:2926-2927` |
| `FT_UInt FT_Get_Char_Index(FT_Face, FT_ULong charcode)` | `freetype/freetype.h:4198-4199` |
| `FT_Error FT_Load_Glyph(FT_Face, FT_UInt glyph_index, FT_Int32 load_flags)` | `freetype/freetype.h:3231-3233` |
| `FT_Error FT_Render_Glyph(FT_GlyphSlot slot, FT_Render_Mode render_mode)` | `freetype/freetype.h:3915-3916` |
| `FT_Error FT_Get_Kerning(FT_Face, FT_UInt left_glyph, FT_UInt right_glyph, FT_UInt kern_mode, FT_Vector *akerning)` | `freetype/freetype.h:4022-4026` |
| `void FT_Bitmap_Init(FT_Bitmap *abitmap)` | `freetype/ftbitmap.h:77` |
| `FT_Error FT_Bitmap_Convert(FT_Library, const FT_Bitmap *source, FT_Bitmap *target, FT_Int alignment)` | `freetype/ftbitmap.h:204-207` |
| `FT_Error FT_Bitmap_Done(FT_Library, FT_Bitmap *bitmap)` | `freetype/ftbitmap.h:317-318` |

Every one is exported by the Linux library (`nm -D --defined-only`). Scalar types: `FT_Error` is `int` (`freetype/fttypes.h:300`), `FT_Int` `signed int` (`:221`), `FT_UInt` `unsigned int` (`:232`), `FT_Short` and `FT_UShort` 16-bit (`:199`, `:210`); `FT_Int32` is a 32-bit integer; `FT_Encoding` and `FT_Render_Mode` are C enums (`int`). Flags and enum values used: `FT_LOAD_DEFAULT`, `FT_LOAD_NO_HINTING`, `FT_LOAD_NO_BITMAP` (`freetype/freetype.h:3500-3504`), `FT_LOAD_TARGET_(x)` (`freetype/freetype.h:3616`) with `FT_LOAD_TARGET_NORMAL`, `_LIGHT` and `_MONO` (`:3618-3620`), `FT_LOAD_COLOR` never set (`:3517`); `FT_RENDER_MODE_NORMAL`, `_LIGHT`, `_MONO` and `_SDF` (`freetype/freetype.h:3789-3800`); `FT_KERNING_DEFAULT` and `FT_KERNING_UNFITTED` (`freetype/freetype.h:3947-3953`); `FT_PIXEL_MODE_MONO` and `_GRAY` (`freetype/ftimage.h:182-189`); the face flags `SCALABLE`, `FIXED_SIZES`, `KERNING` and `COLOR` (`freetype/freetype.h:1413-1430`).

**Not imported.** `FT_Init_FreeType` (`freetype/freetype.h:2351`) also runs `FT_Set_Default_Properties`, which reads the `FREETYPE_PROPERTIES` environment variable (`freetype/freetype.h:2346`; the option is on in the packaged `freetype/config/ftoption.h:112`), so a user's environment could change hinting and the baked bytes. Text calls `FT_New_Library` and `FT_Add_Default_Modules` instead and never calls `FT_Set_Default_Properties` (`freetype/ftmodapi.h:523`). `FT_Add_Default_Modules` returns nothing and leaves out a module it couldn't allocate, so `Create` asks the library's allocator afterwards whether it refused an allocation, and fails with `OutOfMemory` if it did. `FT_Error_String` (`freetype/fterrors.h:282`) returns null in the pinned build (probe below), so it isn't imported either.

**Library name.** `"freetype"` resolves through the runtime's default probing: `freetype.dll` on win-x64, `libfreetype.so` on linux-x64 (the package ships that name as a full copy), from the application directory in NativeAOT and RID-specific output and from `runtimes/<rid>/native/` in RID-agnostic test output, where both packages' natives land in one folder. Its dependencies `png18.dll`/`libpng18.so.18` and `zlib.dll`/`libzlib.so.1` load from the same folder: on Linux through RUNPATH `$ORIGIN` (observed: the probe below linked against a copy of that folder), on Windows through the DLL search of the loaded library's directory (cited, not observed: the first code issue's native-boundary row on Windows CI proves it). No `DllImportResolver` is registered, so Text adds no process-global state. A missing library fails `Create` with `Unavailable` ("FreeType library missing: " and the runtime's message).

**NativeAOT and trimming.** `LibraryImport` with `DisableRuntimeMarshalling` generates direct calls over blittable types only (pointers, `int`, `uint`, `CLong`, `CULong`), so nothing is marshalled at run time and nothing needs trimming roots. NativeAOT binds imports lazily on first call (nothing configures `DirectPInvoke`), as the Vulkan backend's note records for VMA ([graphics-vulkan, Memory](graphics-vulkan.md#6-memory)); on the JIT the first call's binding allocates. So `Create` binds every import used after creation by calling it once in a form that does nothing. The probe ran each of these on linux-x64: `FT_Set_Pixel_Sizes`, `FT_Select_Size`, `FT_Load_Glyph`, `FT_Get_Kerning`, `FT_Done_Face` and `FT_Select_Charmap` with a null face return `Invalid_Face_Handle` (0x23); `FT_Render_Glyph` with a null slot and `FT_Bitmap_Convert` with a null source return `Invalid_Argument` (0x06); `FT_Get_Char_Index` with a null face returns 0 and `FT_Get_Font_Format` null; `FT_Bitmap_Init` on a local struct zeroes it and `FT_Bitmap_Done` on that empty bitmap returns 0; `FT_New_Memory_Face` with a null buffer and size 0 returns `Invalid_Argument` without writing its face out-parameter; `FT_Property_Set` with an unknown module name returns `Missing_Module` (0x0B); `FT_Done_Library` with a null library returns `Invalid_Library_Handle` (0x21). `FT_New_Library`, `FT_Add_Default_Modules` and `FT_Library_Version` are called by `Create` itself. None of these was probed on Windows; a binding failure (`EntryPointNotFoundException`) fails `Create` with `Unavailable`. The AOT smoke harness gains a `text` path (section 13).

### Per-OS struct layouts: `CLong`

`FT_Long`, `FT_ULong`, `FT_Fixed`, `FT_F26Dot6` and `FT_Pos` are C `signed long`/`unsigned long` (`freetype/fttypes.h:243`, `:254`, `:288`, `:276`; `freetype/ftimage.h:57`): 32-bit on win-x64 (LLP64), 64-bit on linux-x64 (LP64). **Decision: mirror the structs Text reads with `System.Runtime.InteropServices.CLong` and `CULong` for every `long` field**, which are 4 bytes on Windows and 8 on Unix, so one C# declaration has the C layout on both OSes. FreeType has no accessor functions for these fields, so reading by mirrored struct is the only option besides hand-computed offsets per OS, which would duplicate this table in code. Structs FreeType allocates (`FT_FaceRec`, `FT_GlyphSlotRec`, `FT_SizeRec`) are mirrored only up to the last field read and are only ever read through FreeType's pointers; structs Text allocates (`FT_Bitmap`, `FT_Vector`, `FT_MemoryRec_`) are mirrored whole.

```csharp
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtFaceRec      // freetype.h FT_FaceRec, prefix up to charmap
{
    public CLong NumFaces, FaceIndex, FaceFlags, StyleFlags, NumGlyphs;
    public byte* FamilyName; public byte* StyleName;
    public int NumFixedSizes; public FtBitmapSize* AvailableSizes;
    public int NumCharmaps; public nint Charmaps;
    public FtGeneric Generic; public FtBBox BBox;
    public ushort UnitsPerEm; public short Ascender, Descender, Height, MaxAdvanceWidth, MaxAdvanceHeight, UnderlinePosition, UnderlineThickness;
    public FtGlyphSlotRec* Glyph; public FtSizeRec* Size; public nint Charmap;
}
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtGlyphSlotRec // prefix up to bitmap_top
{
    public nint Library; public FtFaceRec* Face; public nint Next; public uint GlyphIndex; public FtGeneric Generic;
    public FtGlyphMetrics Metrics; public CLong LinearHoriAdvance, LinearVertAdvance; public FtVector Advance;
    public uint Format; public FtBitmap Bitmap; public int BitmapLeft, BitmapTop;
}
[StructLayout(LayoutKind.Sequential)] internal struct FtGlyphMetrics { public CLong Width, Height, HoriBearingX, HoriBearingY, HoriAdvance, VertBearingX, VertBearingY, VertAdvance; }
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtSizeRec { public FtFaceRec* Face; public FtGeneric Generic; public FtSizeMetrics Metrics; }   // prefix
[StructLayout(LayoutKind.Sequential)] internal struct FtSizeMetrics { public ushort XPpem, YPpem; public CLong XScale, YScale, Ascender, Descender, Height, MaxAdvance; }
[StructLayout(LayoutKind.Sequential)] internal struct FtBitmapSize { public short Height, Width; public CLong Size, XPpem, YPpem; }
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtBitmap { public uint Rows, Width; public int Pitch; public byte* Buffer; public ushort NumGrays; public byte PixelMode, PaletteMode; public void* Palette; }
[StructLayout(LayoutKind.Sequential)] internal struct FtVector { public CLong X, Y; }
[StructLayout(LayoutKind.Sequential)] internal struct FtBBox { public CLong XMin, YMin, XMax, YMax; }
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtGeneric { public void* Data; public nint Finalizer; }
[StructLayout(LayoutKind.Sequential)] internal unsafe struct FtMemoryRec    // struct FT_MemoryRec_, allocated by Text
{
    public nint User;                                                   // GCHandle of the TextSystem's allocator
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, void*> Alloc;
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, void*, void> Free;
    public delegate* unmanaged[Cdecl]<FtMemoryRec*, CLong, CLong, void*, void*> Realloc;
}
```

Offsets in bytes, linux-x64 / win-x64, computed by clang from the pinned headers (`offsetof` and `sizeof` for `x86_64-pc-linux-gnu` and `x86_64-pc-windows-msvc`); "=" marks a field at the same offset on both:

| Struct (header lines) | Fields read: offset linux / windows | Size linux / windows |
|--------|--------|------|
| `FT_FaceRec` (`freetype/freetype.h:1229-1283`) | `num_faces` 0/0, `face_index` 8/4, `face_flags` 16/8, `style_flags` 24/12, `num_glyphs` 32/16, `family_name` 40/24, `style_name` 48/32, `num_fixed_sizes` 56/40, `available_sizes` 64/48, `num_charmaps` 72/56, `charmaps` 80/64, `generic` 88/72, `bbox` 104/88, `units_per_EM` 136/104, `ascender` 138/106, `descender` 140/108, `height` 142/110, `max_advance_width` 144/112, `max_advance_height` 146/114, `underline_position` 148/116, `underline_thickness` 150/118, `glyph` 152/120, `size` 160/128, `charmap` 168/136 | 248/216 (prefix mirrored: 176/144) |
| `FT_GlyphSlotRec` (`freetype/freetype.h:2264-2298`) | `library` 0=, `face` 8=, `next` 16=, `glyph_index` 24=, `generic` 32=, `metrics` 48=, `linearHoriAdvance` 112/80, `linearVertAdvance` 120/84, `advance` 128/88, `format` 144/96, `bitmap` 152/104, `bitmap_left` 192/144, `bitmap_top` 196/148 | 304/248 (prefix: 200/152) |
| `FT_Glyph_Metrics` (`freetype/freetype.h:444-457`) | `width` 0/0, `height` 8/4, `horiBearingX` 16/8, `horiBearingY` 24/12, `horiAdvance` 32/16, `vertBearingX` 40/20, `vertBearingY` 48/24, `vertAdvance` 56/28 | 64/32 |
| `FT_SizeRec` (`freetype/freetype.h:2011-2018`) | `face` 0=, `generic` 8=, `metrics` 24= | 88/64 (prefix: 80/56) |
| `FT_Size_Metrics` (`freetype/freetype.h:1974-1987`) | `x_ppem` 0=, `y_ppem` 2=, `x_scale` 8/4, `y_scale` 16/8, `ascender` 24/12, `descender` 32/16, `height` 40/20, `max_advance` 48/24 | 56/28 |
| `FT_Bitmap_Size` (`freetype/freetype.h:506-516`) | `height` 0=, `width` 2=, `size` 8/4, `x_ppem` 16/8, `y_ppem` 24/12 | 32/16 |
| `FT_Bitmap` (`freetype/ftimage.h:275-286`) | `rows` 0=, `width` 4=, `pitch` 8=, `buffer` 16=, `num_grays` 24=, `pixel_mode` 26=, `palette_mode` 27=, `palette` 32= | 40/40 |
| `FT_Vector` (`freetype/ftimage.h:75-80`) | `x` 0/0, `y` 8/4 | 16/8 |
| `FT_BBox` (`freetype/ftimage.h:118-123`) | `xMin` 0/0, `yMin` 8/4, `xMax` 16/8, `yMax` 24/12 | 32/16 |
| `FT_Generic` (`freetype/fttypes.h:468-473`) | `data` 0=, `finalizer` 8= | 16/16 |
| `struct FT_MemoryRec_` (`freetype/ftsystem.h:169-175`) | `user` 0=, `alloc` 8=, `free` 16=, `realloc` 24= | 32/32 |

A test (section 13) asserts `Marshal.OffsetOf` of every mirrored field and `sizeof` of every mirror on each CI OS against this table, so a wrong mirror fails on the OS it breaks.

### Memory: FreeType through `INativeAllocator`

`FT_New_Library` takes an `FT_Memory` (`freetype/ftsystem.h:169-175`): `alloc(memory, long size)`, `free(memory, block)` and `realloc(memory, long cur_size, long new_size, block)` (`freetype/ftsystem.h:87-88`, `:108-109`, `:141-144`). Text allocates the `FtMemoryRec` from `TextSystemOptions.Allocator`, stores a `GCHandle` to the allocator in `User`, and points the three callbacks at static `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` methods that call `Allocate(size, 16)`, `Free`, and for `realloc` allocate, copy, free. **The copy is `min(cur_size, new_size)` bytes**, because FreeType also shrinks blocks: `ps_table_done` reallocates a Type 1 or CID parse table down to its cursor, "no problem if shrinking fails" (FreeType 2.14.3's `psaux/psobjs.c:227-230`), through `ft_mem_qrealloc` (`base/ftutil.c:113`), which passes both sizes to `memory->realloc` unchanged (`:156`); that path runs inside `FT_New_Memory_Face` before Text's format check rejects the font. When the new allocation fails, the callback returns null and the old block stays valid and untouched, as the contract requires ("In case of error, the old block must still be available", `freetype/ftsystem.h:137`); it is freed only after a successful copy. So every byte FreeType allocates is tracked, and a `TrackingAllocator` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:212-222`) proves `Dispose` freed it. The callbacks never throw: `INativeAllocator.Allocate` throws `OutOfMemoryException` on failure (`src/BrutalEngine.Core/Memory/INativeAllocator.cs:33`), which the callback catches and turns into a null return (FreeType then reports `Out_Of_Memory`); a non-positive size returns null without calling the allocator. A reverse call per FreeType allocation costs a transition, not managed memory.

### Status checks: `FtCheck`

```csharp
internal static class FtCheck
{
    public static Result Check(int error, string call);    // 0 is success; otherwise Error(error, call)
    public static EngineError Error(int error, string call);   // "FT_New_Memory_Face failed: Unknown_File_Format (0x02)"
    public static string Name(int error);                   // the fterrdef.h name; "0x.." for unknown codes
}
```

- **Every status goes through it** ([Coding standards, native interop](../07-coding-standards.md#native-interop-rules-engine-side)). `BE1001` sees only `Result` and `VkResult`, so an unchecked `int` status is a review item, as in Platform.Sdl3.
- **Its own name table.** `FT_Error_String` returns null in the pinned build (`FT_CONFIG_OPTION_ERROR_STRINGS` is commented out in the packaged `freetype/config/ftoption.h:597`, and the probe confirms the binary agrees), so `Name` reads a table of the 94 errors of `freetype/fterrdef.h` (from `Cannot_Open_Resource` 0x01, `freetype/fterrdef.h:61`, to `Corrupted_Font_Glyphs` 0xBA, `freetype/fterrdef.h:277`), written as a `switch` and checked by a test against a literal table of the header's codes and names, so no copy of the header's lines is committed.
- **Kinds:** `Unknown_File_Format` (0x02) is `Unsupported`; `Out_Of_Memory` (0x40) is `OutOfMemory`; the font-data families (0x03-0x04, 0x08-0x0A, 0x10-0x18 glyph errors, 0x51-0x58 stream errors, 0x80-0x9E TrueType and SFNT, 0xA0-0xA4 CFF, 0xB0-0xBA BDF) are `InvalidData`; every other code (argument, handle, module, raster and cache errors) is `EngineError.Native(code, message)`, an engine bug or a broken native build. The message is built only on failure.

### Threads and the library

FreeType's rules (`freetype/freetype.h:547-550`, `freetype/freetype.h:630-635`): a face is used by one thread at a time, and faces of one library are created and destroyed by one thread at a time. **Decision: one `FT_Library` per `TextSystem`, and a `TextSystem` is owner-thread only**: `Create` records `ThreadAffinity.CurrentThread()` and every member calls `ThrowIfNotCurrentThread` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:258`) in every build, throwing `WrongThreadException`. Worker threads that need FreeType (the cooker) use their own system or `FontBaker` (section 9), which creates one per call. Nothing is shared between libraries.

### `unsafe` soundness

Each `unsafe` block's comment states one of these arguments:

1. **Font bytes.** `FT_New_Memory_Face` doesn't copy its buffer ("You must not deallocate the memory before calling FT_Done_Face", `freetype/freetype.h:2611`). The `Font` owns the native copy and frees it only after `FT_Done_Face` returned (section 3).
2. **Reading FreeType's structs.** `FtFaceRec*`, its `Glyph` and `Size` are valid until `FT_Done_Face`; the slot's bitmap is valid until the next `FT_Load_Glyph` or `FT_Render_Glyph` on that face. Text reads them on the owner thread immediately after the call that filled them and copies what it keeps.
3. **Copying a bitmap into a page.** The copy is bounded by the region the packer returned (width and rows checked against the region before the copy, which was sized from them) and by `rows × |pitch|` of the source; a negative pitch (bottom-up rows) is read from the last row.
4. **Memory callbacks.** `User` holds a `GCHandle` that is freed only after `FT_Done_Library` returned; the callbacks are static `UnmanagedCallersOnly` methods (fixed entry points) and catch every exception. `realloc` copies `min(cur_size, new_size)` bytes, which both blocks hold (the old one has `cur_size` bytes, the new one `new_size`), so a shrinking reallocation never writes past the new block; the old block is freed only after the copy, and left untouched when the allocation fails.
5. **Property names** are UTF-8 literals (`"sdf"u8`, `"spread"u8`), which live in the assembly's data and need no pinning; the property value is a local `int` whose address FreeType reads during the call only.

## 3. Faces from memory

- **Ownership.** `LoadFont(data, options)` checks the options, then `data.Length` against `MaxFontBytes` (`InvalidData` above it, `InvalidData` for an empty span), refuses a file that doesn't start as a font does (Formats, below), allocates `data.Length` bytes from `TextSystemOptions.Allocator`, copies, and calls `FT_New_Memory_Face`. The `Font` owns that memory for its lifetime; `Dispose` calls `FT_Done_Face` and then frees it. If any step after the copy fails or throws, the face (if created) and then the copy are released first, so a failed load holds nothing.
- **Memory that runs out.** FreeType goes on without some allocations: it opens a face without its names or its character map, and reports success. So `LoadFont` asks the allocator after each FreeType call whether it refused one during this load. An `OutOfMemoryException` becomes `OutOfMemory`; any other exception of the allocator is thrown again once everything is released. **Not covered:** FreeType 2.14.3 itself crashes (`tt_done_blend`) when it is refused the block for the axes of a variable CFF2 font, and the process ends.
- **Face index.** `FontOptions.FaceIndex` selects a face in a collection (TTC/OTC). It is validated as 0 to 65,535 before FreeType is called (`ArgumentOutOfRangeException`), because `FT_New_Memory_Face` reads a negative index as a query and bits 16-30 as a named-instance index, so 65,536 would silently select a variable-font instance. An index past the end fails in `FT_New_Memory_Face` with `Invalid_Argument`, which `LoadFont` reports as `InvalidData` naming the index and the number of faces, read from face 0 (not `FtCheck`'s default `Native`). If face 0 can't be opened either, its error is the result: the file is wrong, not the index. The font importer accepts single fonts only (#283); code-first users may load collections.
- **Formats.** **Decision: TrueType outlines and OpenType CFF only**: `FT_Get_Font_Format` must return `"TrueType"` or `"CFF"`, and the face must have the OpenType tables (`FT_FACE_FLAG_SFNT`), which a bare CFF file doesn't; anything else FreeType can open (Type 1, CID-keyed Type 1, BDF, PCF, Windows FNT, PFR) is `Unsupported`, so the engine's test matrix covers every accepted format. **The first four bytes decide first, before the copy:** a file is `Unsupported` unless it starts as a TrueType font (`00 01 00 00` or `true`), an OpenType CFF font (`OTTO`) or a collection (`ttcf`) does. So FreeType never gets a WOFF file, which it calls `"TrueType"` and unpacks past `MaxFontBytes` (49,384 bytes to 50 MB in a probe); a Mac resource file (`.dfont`), whose fonts, WOFF files too, it opens as `"TrueType"` with a face index past the end taken for one of the others; or a BDF file, whose reader crashes when an allocation is refused. A file can be made to start as a font and still be read as a Mac resource file, so during a load FreeType gets no block over 16 MiB plus 16 times the file (`OutOfMemory`). **Variable fonts are accepted at their default instance** (no axis API in M2; most current open-source families ship variable). Bitmap-only TrueType (embedded strikes, no outlines) is accepted for bitmap mode at its strike sizes (section 4).
- **Required:** a Unicode character map (`FT_Select_Charmap(FT_ENCODING_UNICODE)`; failure is `Unsupported`, "no Unicode character map") and 1 to 65,536 glyphs (`num_glyphs`, else `InvalidData`). Colour-only fonts (`FT_FACE_FLAG_COLOR` with no outlines) are `Unsupported`, and a face with neither outlines nor strikes is `InvalidData`. The checks run in the order of these two points, the format first, and the first failure is the result.
- **A corrupt font** fails with FreeType's status mapped by `FtCheck` (`InvalidData` or `Unsupported`, with FreeType's error name). `Invalid_Argument`, which FreeType also gives for a damaged CFF table, and `Cannot_Open_Resource`, for a damaged file that it takes for a Mac resource file, are `InvalidData` here, not `FtCheck`'s `Native`. FreeType opens a file that lacks only tables it can do without, such as one cut off behind its glyphs, and so does `LoadFont`. Corruption FreeType only finds when loading a glyph surfaces later as a missing glyph (section 6), logged once per font at `Warning`.
- **Names.** `FamilyName` and `StyleName` are read once into managed strings, as Latin-1 and up to 256 bytes; a missing one is empty. FreeType gives `?` for most of what isn't printable ASCII, but U+007F comes through, and so do all bytes of the names in a CFF table, which it takes when there is no `head` table. `Name` is `FontOptions.Name`, else the two with a space between them, the one that exists, or `face <index>`. They allocate at load only. Messages and the log show a name escaped and cut at 64 characters.

## 4. Rasterisation

**Bitmap mode.** Glyphs are rasterised at the exact pixel size `p = round(Size × RasterScale)`, 1 to 1,024 (section 6's options; above 1,024 the glyph is laid out but never resident). Per `FontHinting`:

| Hinting | Load flags | Render mode | Output |
|---------|-----------|-------------|--------|
| `Normal` | `FT_LOAD_TARGET_NORMAL` | `FT_RENDER_MODE_NORMAL` | 8-bit coverage |
| `Light` | `FT_LOAD_TARGET_LIGHT` | `FT_RENDER_MODE_LIGHT` | 8-bit coverage, vertical-only hinting |
| `None` | `FT_LOAD_NO_HINTING` | `FT_RENDER_MODE_NORMAL` | 8-bit coverage, unhinted |
| `Mono` | `FT_LOAD_TARGET_MONO` | `FT_RENDER_MODE_MONO` | 1-bit, converted by `FT_Bitmap_Convert` to 8-bit (0 or 1) and scaled to 0 or 255 |

`Mono` is the pixel-font mode: exact pixel output with no anti-aliasing. Its glyphs are drawn at whole-pixel positions (section 6) and sampled with nearest filtering by Rendering2D (#293). Pixel fonts are sized at multiples of their design size; that is the game's choice, not enforced. **Embedded bitmap strikes:** in bitmap mode `FT_LOAD_NO_BITMAP` is not set, so FreeType uses a strike whose size equals `p` when the font has one; a bitmap-only font is set with `FT_Select_Size` to the strike whose `y_ppem` (26.6) equals `p` × 64, and a size it lacks leaves those glyphs non-resident and flagged `Missing` (layout still uses the nearest strike's metrics, scaled). A bitmap whose `pixel_mode` isn't `MONO` or `GRAY` (colour strikes) is refused: the glyph is `Missing`.

**SDF mode.** Glyphs load with `FT_LOAD_NO_HINTING | FT_LOAD_NO_BITMAP` at the SDF raster size and render with `FT_RENDER_MODE_SDF` (`freetype/freetype.h:3796`), FreeType's `sdf` module: 8-bit values where 128 is the outline and `128 * (distance / spread + 1)` clamps to 0-255 (`freetype/ftdriver.h:824-834`). `spread` is a **library-wide** property, so before rendering an SDF glyph Text sets `FT_Property_Set(library, "sdf", "spread", &spread)` to the font's `SdfSpread` whenever it differs from the value last set. The probe found the module accepts 2 to 32 and rejects 0, 1, 33 and 64 with `Invalid_Argument`; `FontOptions` and `FontBakeOptions` validate the same range, as does the asset pipeline note's `sdfSpread` setting. **Raster size versus displayed size:** an SDF glyph is rendered once at a raster size and scaled when drawn. The raster size is the font's smallest baked size at or above the displayed pixel size (largest if none), and baked sizes serve as SDF raster sizes only for an SDF payload (a font whose cooked payload was baked in SDF mode); every other font, including one baked in bitmap mode, uses `SdfRasterSize`, so one atlas entry serves every displayed size. Bitmap-only fonts in SDF mode leave every glyph `Missing`.

**Metrics and units.** FreeType reports glyph metrics and advances in 26.6 fixed point (1/64 pixel) at the size set; face metrics through `FT_Size_Metrics` (ascender, descender, height, 26.6). Text converts to content units once, when a glyph's metrics enter the cache: bitmap mode divides pixels by `RasterScale`; SDF mode multiplies unhinted raster-size pixels by `Size / rasterSize`. Atlas bearings and regions stay in texels (section 5); `PositionedGlyph.Scale` converts them (section 6).

### Display scale and high-DPI

Text lays out in **content units**, the Platform's unit for UI and gameplay (`ContentSize`; [platform note](platform.md#window-coordinates-pixels-and-content-units)). `TextLayoutOptions.RasterScale` is the target window's `DisplayScale`: pixels per content unit, never `Size` or `PixelDensity`, so scaling happens once, from pixels, on every OS. A bitmap glyph's pixel size is part of its `GlyphKey`, so text laid out for a window at 1.5 and another at 2.0 rasterises two entries, each crisp; when a window's scale changes (`WindowDisplayScaleChanged`), its next layout uses new keys and the old entries age out of the atlas (section 5). The editor's mixed-DPI monitors therefore need no Text call beyond laying out with each window's scale. SDF text is scale-independent by construction.

**Determinism across OSes.** Windows and Linux load the same FreeType version, built by BRUTAL from one source revision (the package notices name `VER-2-14-3-55-g7e0e56f84`), but compiled by different toolchains with build options the headers don't show (section 6, kerning). Byte-identical glyph bitmaps are therefore **expected but not verified**: a test rasterises a fixed glyph set of each committed test font in every mode at fixed sizes and compares CRC-32s of the bitmaps with one committed expectation file on both CI OSes (section 13). If they differ, the expectation becomes per-OS, and the cooker's determinism is stated per OS (#283).

## 5. Dynamic atlases

```csharp
public sealed class GlyphAtlas                                     // owner thread
{
    public FontRenderMode Mode { get; }
    public int PageSize { get; }                                   // texels per side
    public int PageCount { get; }                                  // page slots, in use or free
    public long Version { get; }                                   // + 1 on any page change
    public AtlasPage GetPage(int index);                           // ArgumentOutOfRangeException
    public int Resolve(ReadOnlySpan<PositionedGlyph> glyphs, Span<AtlasGlyph> destination);   // rasterises misses
    public bool TryGet(in GlyphKey key, out AtlasGlyph glyph);     // never rasterises
}

public sealed class AtlasPage                                      // owner thread
{
    public int Index { get; }
    public bool IsInUse { get; }
    public bool IsPinned { get; }                                  // a cooked font's baked page (section 9)
    public long Version { get; }                                   // + 1 per texel change or reset; 0 never written
    public ReadOnlySpan<byte> Texels { get; }                      // R8Unorm, PageSize x PageSize, rows top to bottom; empty when not in use
    public bool TryTakeDirtyRegion(out AtlasRegion region);        // the union of changes since the last take; clears it
}

public readonly record struct AtlasRegion(int X, int Y, int Width, int Height);   // texels

public readonly record struct AtlasGlyph
{
    public bool IsResident { get; init; }                          // false: draw nothing (Missing, icon, overflow)
    public int Page { get; init; }
    public AtlasRegion Region { get; init; }                       // the bitmap, padding excluded
    public int BearingX { get; init; }                             // FT bitmap_left, texels
    public int BearingY { get; init; }                             // FT bitmap_top, texels, up from the baseline
}
```

- **Two atlases per system**, one per render mode, because Rendering2D samples them differently (nearest or linear coverage versus distance). Each has up to `MaxDynamicPages` dynamic pages plus the pinned pages of loaded cooked fonts. Pages are `PageSize × PageSize` bytes of `R8Unorm` texels in `TextSystemOptions.Allocator` memory, allocated when first needed and zeroed; pinned pages are copied from the font payload at load. **Memory bound:** `(MaxDynamicPages × 2 + pinned pages) × PageSize²` bytes: 8 MiB with the defaults, plus the managed glyph table (`MaxCachedGlyphs` entries per atlas, allocated at `Create`).
- **The packer: skyline, bottom-left.** Decision: a skyline packer per dynamic page (the position with the lowest top, then the leftmost), deterministic for a given insertion order, with good density for the mixed glyph heights several sizes produce; a whole page resets on eviction, so no free-list is needed. **Padding:** 1 texel on every side of each glyph in both modes, so linear filtering never reads a neighbour; SDF bitmaps already carry the spread around the outline. A glyph larger than a page (with padding) is never resident and counted as an overflow.
- **The glyph cache key** is `GlyphKey`: the font, the glyph index, the pixel size (bitmap: `p`; SDF: the raster size), the mode and the hinting. Each atlas keeps an open-addressing table of `MaxCachedGlyphs` entries.
- **`Resolve`** writes one `AtlasGlyph` per input glyph (destination at least as long, else `ArgumentException`) and returns the number resident. A cache hit touches the entry's page with the current frame stamp. A miss rasterises the glyph (section 4), packs it into a dynamic page and copies the bitmap in, growing the page's dirty region and `Version`. Icons and `Missing` glyphs are not resident.
- **Eviction is per page, least recently used, never this frame's.** When no dynamic page has room: a new page if fewer than `MaxDynamicPages` are in use, else the dynamic page with the oldest frame stamp **older than the current frame** is reset (its glyph entries removed, texels zeroed, the whole page dirty, `Version` + 1). If every dynamic page was used in the current frame, the glyph is left non-resident for this frame, `AtlasOverflows` grows, and a `Warning` is logged once per system ("glyph atlas full: raise MaxDynamicPages or AtlasPageSize"). So an `AtlasGlyph` resolved in a frame stays valid until the next `BeginFrame`. The cache table filling up evicts the same way.
- **Glyph runs and evicted glyphs.** Layout output never holds atlas positions: `PositionedGlyph` holds a `GlyphKey` (section 6), and a renderer resolves keys each frame it draws. An evicted glyph is therefore rasterised again at its next `Resolve`, at the cost of the rasterisation; no laid-out text is ever stale. Glyphs of a disposed font are removed from the table at `Font.Dispose`; their texels are reclaimed when their page is evicted.
- **Rendering2D's mirror (the contract with #293).** One mirror per atlas: Rendering2D creates one `R8Unorm` texture per page in use, and once per frame, after its `Resolve` calls and before drawing, takes each page's dirty region and uploads those texels from `Texels`. A page that stopped being in use, or whose `Version` it hasn't seen after device recreation, is uploaded whole. A `Texels` span stays valid until its page is freed (a pinned page's font disposed, or the system disposed), and its contents change at the next `Resolve` or eviction, so it is read immediately. A second consumer of the same atlas (a second device) can't share the dirty regions and uploads whole pages whenever their `Version` changes.
- **Pre-baked pages.** A cooked font's pages (section 9) join its mode's atlas as pinned pages: never packed into, never evicted, removed at `Font.Dispose` (the slot becomes free, `Version` + 1). Their glyphs enter the cache table at load, so text in baked sizes never rasterises.

## 6. Layout

```csharp
public readonly record struct TextLayoutOptions
{
    public ReadOnlyMemory<Font> Fonts { get; init; }               // the fallback chain, primary first; at least one
    public float Size { get; init; }                               // em size, content units, > 0 and <= 4,096
    public FontRenderMode Mode { get; init; }
    public float RasterScale { get; init; } = 1;                   // pixels per content unit (section 4), 0.25 to 8
    public float MaxWidth { get; init; } = float.PositiveInfinity; // content units; infinity: lines end only at newlines
    public TextWrap Wrap { get; init; } = TextWrap.Words;
    public TextAlignment Alignment { get; init; }
    public float LineSpacing { get; init; } = 1;                   // multiplies the face's line height, 0.5 to 4
    public int TabSize { get; init; } = 4;                         // in space advances of the primary font, 1 to 32
    public TextColor Color { get; init; } = TextColor.White;       // where no span sets a colour
    public IInlineIconSource? Icons { get; init; }                 // section 7; null: icons are MissingIcon
}

public enum TextWrap { None = 0, Words, WordsAndGraphemes }
public enum TextAlignment { Left = 0, Center, Right }

public sealed class TextLayout                                     // caller-owned output; one thread at a time
{
    public TextLayout(int glyphCapacity = 256, int lineCapacity = 16);
    public ReadOnlySpan<PositionedGlyph> Glyphs { get; }
    public ReadOnlySpan<TextLine> Lines { get; }
    public ReadOnlySpan<TextUnderline> Underlines { get; }         // section 7
    public Vector2 Size { get; }                                   // widest line without trailing spaces, total height
    public int TextLength { get; }                                 // UTF-16 code units laid out
    public int MissingGlyphCount { get; }
    public CaretPosition GetCaret(int index, CaretAffinity affinity);
    public TextHit HitTest(Vector2 point);
    public int GetSelectionRects(int start, int end, Span<TextRect> destination);   // one per line touched
    public int NextCaretStop(int index);
    public int PreviousCaretStop(int index);
    public int NextWordStop(int index);
    public int PreviousWordStop(int index);
    public void Clear();
}

public readonly record struct PositionedGlyph
{
    public GlyphKey Key { get; init; }
    public Vector2 Origin { get; init; }                           // pen position on the baseline, content units
    public float Scale { get; init; }                              // content units per atlas texel
    public TextColor Color { get; init; }
    public int Cluster { get; init; }                              // UTF-16 index of its grapheme cluster
    public int Line { get; init; }
    public uint IconId { get; init; }                              // Icon glyphs only
    public Vector2 IconSize { get; init; }                         // Icon glyphs only; the box sits on the baseline
    public GlyphFlags Flags { get; init; }
}

[Flags] public enum GlyphFlags { None = 0, Missing = 1, Fallback = 2, Icon = 4, MissingIcon = 8 }

public readonly record struct TextLine
{
    public int Start { get; init; }                                // UTF-16 index
    public int Length { get; init; }                               // including its trailing spaces and newline
    public int FirstGlyph { get; init; }
    public int GlyphCount { get; init; }
    public float Top { get; init; }                                // content units, from the layout's top
    public float Baseline { get; init; }
    public float Height { get; init; }
    public float Left { get; init; }                               // the alignment offset
    public float Width { get; init; }                              // without trailing spaces
}

public readonly record struct TextMeasurement(Vector2 Size, int LineCount);
```

**Coordinates.** Layout space has its origin at the top-left of the layout box, x right, y down, in content units. A renderer draws a resident glyph as the quad from `Origin + (BearingX, -BearingY) × Scale` with size `Region.Width × Scale` by `Region.Height × Scale`. `Scale` is `1 / RasterScale` in bitmap mode and `Size / rasterSize` in SDF mode. In bitmap mode `Origin × RasterScale` is a whole number (pen positions snap to pixels), so a renderer that maps content units to pixels by `RasterScale` with a whole-pixel translation draws each texel on one pixel: exact pixel output. Rendering2D (#293) states that camera rule.

**The algorithm.** Layout walks the text once, by grapheme cluster:

1. **Decoding.** UTF-16 is decoded to code points (`Rune.DecodeFromUtf16`); an unpaired surrogate becomes U+FFFD. Clusters are extended grapheme clusters from `StringInfo.GetNextTextElementLength(ReadOnlySpan<char>)` (UAX #29, as the .NET runtime implements it).
2. **Font choice (fallback).** Per code point, the first font in `Fonts` whose character map has it (`FT_Get_Char_Index` ≠ 0). Each font caches the answers in a **direct-mapped** table of 4,096 entries (slot = code point mod 4,096, the code point stored beside its glyph index), allocated once at `LoadFont` with every slot's code point set to `uint.MaxValue`, which no code point equals, so an unfilled slot is never a hit: a miss calls `FT_Get_Char_Index` and overwrites its slot, so there is no eviction policy and a miss allocates nothing; a combining mark stays in its base's font when that font has it. A glyph from a font after the first is flagged `Fallback`. A code point no font has gets the primary font's glyph 0 (`.notdef`) and the `Missing` flag, and `MissingGlyphCount` grows: **missing glyphs are data, not errors.**
3. **Metrics** come from the metrics cache (one table of `MaxCachedGlyphs` entries per system, keyed by `GlyphKey`); a miss calls `FT_Set_Pixel_Sizes` and `FT_Load_Glyph` (no render) on the owner thread. A full metrics cache is cleared (`MetricsCacheClears`) rather than grown. A glyph whose load fails is `Missing`, with its font's error logged once.
4. **Kerning** applies between consecutive glyphs of the same font, size and span: `FT_Get_Kerning` with `FT_KERNING_DEFAULT` (whole pixels) in hinted bitmap modes and `FT_KERNING_UNFITTED` otherwise, only when `Font.HasKerning`. **Probe result:** `FT_Get_Kerning` reads the legacy `kern` table only. GPOS pair kerning (`TT_CONFIG_OPTION_GPOS_KERNING`, commented out in the packaged `freetype/config/ftoption.h:822`) is **off in the pinned linux-x64 binary**: Bitstream Vera (a `kern` table) returned non-zero kerning for all 8 test pairs, and Noto Sans Regular (GPOS with pair-adjustment lookups, no `kern` table) reported no kerning flag and 0 for all 8. Windows is not probed. So fonts that carry kerning only in GPOS (most current fonts) lay out unkerned in M2; GPOS kerning arrives with shaping (section 8).
5. **Whitespace and controls.** Spaces, tabs, line separators, controls (`Cc`) and default-ignorable format characters (U+200B-U+200D, U+2060, U+FEFF) produce no `PositionedGlyph`; spaces advance by their glyph's advance; a tab advances to the next multiple of `TabSize` space advances from the line start. CR, LF, CR LF, NEL, U+2028 and U+2029 end the line (mandatory breaks, the UAX #14 classes BK, CR, LF and NL).
6. **Line breaking.** Break opportunities come from the UAX #14 subset below. With `Wrap = Words`, a line ends at the last opportunity whose text fits `MaxWidth`; trailing spaces hang past the width and don't count toward `Width` or alignment. A single unbreakable run wider than `MaxWidth` overflows its line with `Words` and is broken at grapheme-cluster boundaries with `WordsAndGraphemes` (UAX #14's emergency mode, keeping clusters whole). `None` ends lines only at mandatory breaks.
7. **Lines.** A line's ascent and descent are the maxima over the fonts and sizes on it (face `FT_Size_Metrics` ascender and descender); its height is `(ascent + descent) × LineSpacing` or the face's line height times `LineSpacing`, whichever is larger; empty lines take the primary font's. Baselines are snapped to whole pixels in bitmap mode.
8. **Alignment** offsets each line by `0`, `(MaxWidth - Width) / 2` or `MaxWidth - Width`; with infinite `MaxWidth`, by the same against the widest line.

**Measuring without laying out.** `Measure` runs steps 1-8 and returns the size and line count without writing glyphs. **Output into caller buffers.** `Layout` clears and fills `destination`; its arrays grow (allocating) only when the text needs more than their capacity, so a reused `TextLayout` lays out the same or shorter text with no allocation. Invalid options are `ArgumentException`/`ArgumentOutOfRangeException` (an empty `Fonts`; a font loaded by another `TextSystem`, which would alias this system's `FontId`s and use another library's face from this thread: `ArgumentException`, because each `Font` knows its system; a disposed font: `ObjectDisposedException`); layout itself has no expected failure, so it returns `void`.

### The UAX #14 subset

- **Rules:** UAX #14 revision 57 (Unicode 18.0.0), rules LB2 to LB31 **except LB28a** (orthographic syllables of Brahmic scripts, which need shaping anyway), with LB1's default resolution: AI, SG and XX resolve to AL; SA resolves to CM when its General_Category is Mn or Mc and to AL otherwise (no dictionary breaking for Thai, Lao, Khmer or Myanmar); CJ resolves to NS. The five Brahmic classes that only LB28a reads resolve to what their characters were before the classes existed: AK, AP and AS to AL; VF and VI to CM when the General_Category is Mn or Mc and to AL otherwise. No tailoring. The classes the subset reads are therefore every other Line_Break value, plus the East Asian Width property (F, W, H) for LB19a and LB30, the General_Category values Pi and Pf for LB15a, LB15b and LB19, and Extended_Pictographic for LB30b.
- **The table** is generated by a file-based C# program, `tools/unicode/make-line-break-table.cs`, from the Unicode 18.0.0 files `LineBreak.txt`, `EastAsianWidth.txt`, `DerivedGeneralCategory.txt` and `emoji-data.txt`, downloaded from `https://www.unicode.org/Public/18.0.0/ucd/` (the last two from its `extracted/` and `emoji/` folders) and checked against SHA-256 values written in the program. It writes one binary file, `src/BrutalEngine.Text/Unicode/LineBreak.bin` (committed, an embedded resource), and its `--check` mode compares that file with what it would write. CI doesn't run the program, because it needs the network: whoever changes the file runs `--check`. `Create` copies it into native memory once, before FreeType is started. It checks the header and the length before the copy, and the CRC and the block numbers in the copy; a fault fails `Create` with `InvalidData`, which only a broken build can cause. Binary keeps tens of kilobytes of generated data out of the C# sources.
- **The file's layout,** little-endian: a header of 16 bytes (`BELB`, a `u16` format number, 1, three bytes of the Unicode version and a 0, a `u16` count of blocks, a `u32` CRC-32 of everything behind the header); 8,704 block numbers of one byte, one for each 128 code points; then the blocks, 128 bytes each. Equal blocks are stored once. Unicode 18.0.0 gives 215 of them, of at most 256, so the file has 36,240 bytes.
- **A code point's byte** holds its class in bits 0-5, East Asian Width F, W or H in bit 6, and in bit 7 whether it's an unassigned Extended_Pictographic code point. The 41 classes, numbered from 0 in this order: AL, B2, BA, BB, BK, CB, CL, CM, CP, CR, EB, EM, EX, GL, H2, H3, HH, HL, HY, ID, IN, IS, JL, JT, JV, LF, NL, NS, NU, OP, PO, PR, QU, QuInitial, QuFinal, RI, SP, SY, WJ, ZW, ZWJ. QuInitial and QuFinal are the QU characters whose General_Category is Pi and Pf, so the byte needs no bit for the category. `LineBreakTable.Get` finds the byte with two reads and no branch, and doesn't check the code point, which its caller does.
- **Licence.** The Unicode data files are under the Unicode License V3, which permits use, modification and distribution provided that its copyright and permission notice appears with all copies of the data files or in associated documentation. The maintainer has approved shipping data made from the files under that licence (#979). The generated file carries no text, so the notice is in a file of its own in the Text package, `LICENSES/UNICODE-THIRD-PARTY-NOTICES.txt`: the licence text unchanged, below one line that names the file made from the data. The engine's `NOTICE.txt` stays BRUTAL's own, byte for byte, because a game ships it as BRUTAL's notice. The credit line is in section 11.

### Carets, hit-testing and selection

For the UI core's text editing ([ADR-0024](../adr/0024-ui-core.md)), `TextLayout` keeps one record per grapheme cluster (start, length, x, advance, line, whether a break opportunity precedes it), so the queries below allocate nothing:

```csharp
public enum CaretAffinity { Downstream = 0, Upstream }             // at a soft line break: start of the next line, or end of this one
public readonly record struct CaretPosition(Vector2 Top, float Height, int Line);           // content units
public readonly record struct TextHit(int Index, CaretAffinity Affinity, int Line, bool IsInside);
public readonly record struct TextRect(float X, float Y, float Width, float Height);         // content units
```

- **Indices are UTF-16 offsets at grapheme-cluster boundaries.** Every query moves an index inside a cluster to that cluster's start, so a caret never splits a surrogate pair, a combining sequence or an emoji sequence. `NextCaretStop`/`PreviousCaretStop` step by cluster; `NextWordStop`/`PreviousWordStop` step to the next or previous UAX #14 break opportunity (a stand-in for word boundaries until the UI core needs UAX #29 word segmentation, which the runtime doesn't expose).
- **`GetCaret`** returns the caret's top point and height (the line's) for an index. At a soft break the index is both the end of one line and the start of the next: `Downstream` (the default) places it at the start of the next line, `Upstream` at the end of the previous one. Indices outside `0..TextLength` throw `ArgumentOutOfRangeException`.
- **`HitTest`** maps a point to the nearest caret position: the line whose vertical band contains `point.Y` (clamped to the first or last line), then the cluster boundary nearest `point.X` (the left or right half of a cluster). `IsInside` says whether the point was inside the line's text box; a point past a soft-wrapped line's end returns `Upstream`.
- **`GetSelectionRects(start, end, destination)`** writes one rectangle per line between the two indices (in either order), covering whole clusters, with a selected newline drawn as one space advance; it returns the count, and throws `ArgumentException` when `destination` is shorter than the lines touched.
- **Bidirectional text is not supported** (section 8), so every line runs left to right in logical order and each index has exactly one caret position per affinity.

### IME composition display

The Platform delivers only committed text in M1 (`TextInput`; IME editing events are ignored, [platform note](platform.md#input-related-window-state)). Text's side of composition is display: the UI core lays out the committed text with the uncommitted composition string inserted at the caret as its own span, styled with `TextSpanFields.Underline` (section 7), and draws the composition's own cursor or selection with `GetCaret` and `GetSelectionRects` over that span's indices. The underline geometry comes from `TextLayout.Underlines`. What the Platform must add for the UI core (M3, the platform note's revision, not this note): a `TextEditing` event carrying SDL's composition text, start and length (`SdlTextEditingEvent`, `Brutal.Sdl/Generated/Sdl.Structs.gen.cs:319-329`), and a call to place the OS candidate window at the caret (`SDL_SetTextInputArea`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9151-9152`), whose rectangle the UI core converts from `GetCaret` into window coordinates. The candidate list is drawn by the OS.

## 7. Rich text

```csharp
public readonly record struct TextColor(byte R, byte G, byte B, byte A)   // sRGB, straight alpha
{
    public static TextColor White { get; }                         // computed on each read
}

[Flags] public enum TextSpanFields { None = 0, Color = 1, Size = 2, Underline = 4, Icon = 8 }

public readonly record struct TextStyle
{
    public TextSpanFields Fields { get; init; }                    // which of the values below apply
    public TextColor Color { get; init; }
    public float Size { get; init; }                               // content units, or a factor when SizeIsRelative
    public bool SizeIsRelative { get; init; }
}

public readonly record struct TextStyleSpan
{
    public int Start { get; init; }                                // UTF-16 index into RichTextBuffer.Text
    public int Length { get; init; }
    public TextStyle Style { get; init; }                          // fully resolved: nesting already applied
    public int IconNameStart { get; init; }                        // Icon spans: the name's start in the buffer's icon-name store
    public int IconNameLength { get; init; }                       // Icon spans: the name's length, 1 to 64
}

public sealed class RichTextBuffer                                 // caller-owned; one thread at a time
{
    public RichTextBuffer(int charCapacity = 256, int spanCapacity = 16);
    public ReadOnlySpan<char> Text { get; }                        // the plain text, tags removed; one U+FFFC per icon
    public ReadOnlySpan<TextStyleSpan> Spans { get; }              // ascending, non-overlapping
    public ReadOnlySpan<char> GetIconName(in TextStyleSpan span);  // the name store's [IconNameStart, + IconNameLength); ArgumentException for a non-icon span
    public void Append(ReadOnlySpan<char> text);
    public void Append(ReadOnlySpan<char> text, in TextStyle style);
    public void AppendIcon(ReadOnlySpan<char> name);              // one U+FFFC and one icon span; ArgumentException for an invalid name
    public void Clear();
}

public static class RichText
{
    public static RichTextResult Parse(ReadOnlySpan<char> markup, RichTextBuffer destination);   // clears destination first
}

public readonly record struct RichTextResult(int ErrorCount, int FirstErrorIndex);   // FirstErrorIndex -1 when none

public interface IInlineIconSource                                 // a level-3 extension point (Levels of control)
{
    bool TryGetIcon(ReadOnlySpan<char> name, out InlineIcon icon); // called during Layout, on its thread; must not allocate
}

public readonly record struct InlineIcon(uint Id, float AspectRatio);   // width / height
```

**Grammar.** Tags are `<color=#RRGGBB>` or `<color=#RRGGBBAA>` (hexadecimal, either case) closed by `</color>`; `<size=N>` (content units, 1 to 4,096) or `<size=N%>` (1 to 1,000 percent of the enclosing size) closed by `</size>`; `<u>` closed by `</u>`; and the self-closing `<icon=NAME/>`, where NAME is 1 to 64 characters of `[A-Za-z0-9_.-]`. Tags nest up to 16 deep and close in order. `<<` is a literal `<`; a `>` outside a tag is literal. Nothing else is a tag: a `<` that doesn't begin one of the tag names above (`color=`, `/color>`, `size=`, `/size>`, `u>`, `/u>`, `icon=`), as in `a < b` or `<3`, is literal text and not an error, so ordinary text needs no escaping. A `<` that begins one of those names but doesn't complete a valid tag (`<size=abc>`, `<color=#12>` or an unterminated `<icon=x`) is a malformed tag.

**Error recovery.** Parsing never fails. A malformed tag (a known tag name with a bad remainder, a bad value, a close that doesn't match the innermost open tag, nesting past 16) is kept as literal text, character for character, and counted in `ErrorCount`, with `FirstErrorIndex` the markup offset of the first; tags still open at the end close there without an error. So a localiser's typo shows up on screen instead of hiding text. **Parsing allocates nothing** once `destination` has the capacity: the buffer's arrays grow only when needed, and icon names are stored as character ranges in the buffer.

**Icons in the plain text.** Each icon, from `<icon=NAME/>` or `AppendIcon`, puts exactly one U+FFFC OBJECT REPLACEMENT CHARACTER into `Text` and one span whose `Fields` are `Icon` plus the enclosing tags' fields, with `Start` the index of that U+FFFC and `Length` 1; its other style values are those of the enclosing tags. The name goes into a **separate character store** in the buffer (not into `Text`), addressed by the span's `IconNameStart` and `IconNameLength`, and `GetIconName` returns that slice. So an icon is one character of the text: it counts 1 toward `TextLength`, it is its own grapheme cluster (U+FFFC is General_Category So; combining marks right after it would join its cluster, as UAX #29 says), it is one caret stop on each side and can be selected like a letter, and UAX #14 gives U+FFFC class CB, so line breaks are allowed before and after it (LB20). A U+FFFC that isn't covered by an icon span (in plain-text `Layout`, or typed into the text) is an ordinary character drawn with the font's glyph for it. The icon's `PositionedGlyph`: its `Cluster` is the index of its U+FFFC, its `Key` is default and it is never resident in an atlas.

**Spans in layout.** `Layout(RichTextBuffer, ...)` applies each span's resolved style: colour into `PositionedGlyph.Color`; size (absolute, or relative to `TextLayoutOptions.Size`) per glyph, with line heights taking the maximum on each line; underline as `TextUnderline` entries per line segment, at the face's `underline_position` and `underline_thickness` (`FT_FaceRec`, scaled), in the span's colour; an icon as one `PositionedGlyph` with `GlyphFlags.Icon`, `IconId` from `Icons.TryGetIcon`, and a box whose height is the span's ascent and width that times `AspectRatio`, sitting on the baseline and advancing by its width. An icon the source doesn't know (or with no source) is laid out as a zero-width `MissingIcon` glyph and counted in no error.

```csharp
public readonly record struct TextUnderline(TextRect Rect, TextColor Color);
```

Icon ids are opaque to Text: Rendering2D's implementation of `IInlineIconSource` (#293) maps names to sprite regions and resolves the id when drawing.

## 8. Scripts and Unicode

- **Left to right only until spike S8.** [docs/10, R7](../10-risks.md) records complex-script shaping (HarfBuzz) as a risk with the wording "Until resolved, document LTR-only support", and [Architecture 3.12](../03-architecture.md#312-text-brutalenginetext) says v1 supports "left-to-right scripts without complex shaping"; S8's research recommends our own HarfBuzz bindings ([spikes, S8](../spikes/README.md#s8-complex-script-text-shaping-research-nothing-executed)), decided by an ADR in M5. This note relies on exactly that wording: M2 lays out every script left to right, one glyph per code point from the character map, with no shaping, no bidirectional reordering, no ligatures and no mark positioning.
- **What other input does.** Right-to-left text (Hebrew, Arabic) is laid out **in logical order, left to right**, unjoined: Arabic shows isolated forms in reversed visual order. Indic, Southeast Asian and other complex scripts render their code points in sequence without reordering or conjuncts. Nothing fails or is replaced; the result is wrong for those languages, and the Text package's README says so.
- **Grapheme handling (M2 rule).** Layout, carets and selections never split an extended grapheme cluster (section 6). Combining marks are drawn at their base's pen position with their own advance (usually 0 in fonts) and no GPOS mark positioning, so precomposed (NFC) text renders best; Text doesn't normalise (normalisation allocates), and the localisation pipeline is where NFC belongs. Surrogate pairs decode to one code point; unpaired surrogates become U+FFFD.
- **Unicode versions.** Line breaking uses Unicode 18.0.0 data (section 6); grapheme clusters use the .NET runtime's own data. A version gap only affects characters newer than the runtime's data, which then form single-code-point clusters.

## 9. The font asset

**Model.** The loaded object is `Font` itself: `AssetRef<Font>` in components and scripts, `AssetHandle<Font>` from the database ([assets note](assets.md#1-identity)), the kind `FONT`. A cooked font carries its face bytes, so it can rasterise any glyph at run time, plus pre-baked pages for its declared sizes, so common text never rasterises. Its fallback chain is not part of the asset: a UI style or the game lists fonts in `TextLayoutOptions.Fonts`.

**Cooked payload (kind `FONT`, payload version 1)**, little-endian, every offset aligned as stated:

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 1 | Mode | 0 bitmap, 1 SDF; other values `InvalidData` |
| 3 | 1 | Hinting | a `FontHinting` value (0-3); `InvalidData` otherwise |
| 4 | 1 | SdfSpread | 0 in bitmap mode, 2-32 in SDF mode |
| 5 | 1 | SizeCount | 1-16 |
| 6 | 2 | PageCount | 0-16 |
| 8 | 2 | PageSize | a power of two, 256-4,096 (0 when PageCount is 0) |
| 10 | 2 | Reserved | 0 |
| 12 | 4 | FaceLength | `u32`, 1 to 67,108,864 (64 MiB) |
| 16 | 4 | GlyphCount | `u32`, the total over all sizes, at most 65,536 per size |
| 20 | 4 | Reserved | 0 |
| 24 | FaceLength | Face | the font file, a single face (index 0) |
| then, padded with zeros to a multiple of 4 | 24 × SizeCount | Sizes | per size: `u16` PixelSize (4-512, ascending, unique), `u16` reserved 0, `i32` Ascender, `i32` Descender, `i32` LineHeight (26.6, from `FT_Size_Metrics`), `u32` FirstGlyph, `u32` GlyphCount (FirstGlyph values contiguous in size order) |
| then | 24 × GlyphCount | Glyphs | per glyph: `u32` CodePoint (ascending within its size, unique, at most 0x10FFFF, no surrogates), `u32` GlyphIndex (below the face's glyph count), `i32` Advance (26.6), `i16` BearingX, `i16` BearingY (texels), `u16` Page (below PageCount), `u16` X, `u16` Y (the region's top-left), `u16` Width, `u16` Height, `u16` reserved 0 |
| then | PageSize² × PageCount | Pages | `R8Unorm` texels, rows top to bottom; the payload ends exactly here |

A region lies inside its page with 1 texel of padding to the page edges; a glyph with no pixels (a space) has Width, Height, X, Y and Page 0. Kerning isn't stored: the face is in the payload, and `FT_Get_Kerning` reads it at run time.

**The reader** checks, in order: the length is at least 24; Version; Mode, Hinting, SdfSpread for the mode, SizeCount, PageCount and PageSize ranges; both reserved fields; FaceLength against the remaining length; the size table (ranges, order, contiguous glyph ranges summing to GlyphCount); every glyph record; the exact total length. The first failure is `InvalidData` naming the field ("FONT payload: Sizes[2].PixelSize 3 is below 4"). Then the face goes through section 3's checks with face index 0 and `FontOptions` built from the payload: `DefaultMode` its mode, `Hinting` its hinting, and `SdfSpread` its spread in an SDF payload; a bitmap payload's spread 0 isn't passed through `FontOptions`' 2-32 check but maps to the default (8), which only matters if the font is later laid out in SDF mode. `BakedSizes` holds the payload's sizes in either mode; they are SDF raster sizes only for an SDF payload (section 4).

```csharp
namespace BrutalEngine.Text;                                       // uses BrutalEngine.Assets through Text -> Assets

public sealed class FontLoader : IAssetLoader<Font>                // owner thread of its TextSystem
{
    public FontLoader(TextSystem system);                          // the system the fonts load into; doesn't own it
    public AssetKind Kind { get; }                                 // FONT, computed on each read
    public AssetLoaderTraits Traits { get; }                       // OwnerThread, Bytes; no device-loss recreation
    public Result<Font> Load(in AssetLoadContext context);
    public void Release(Font asset, AssetReleaseReason reason);    // Dispose; DeviceLost never arrives (no GPU objects)
}
```

- **Loading** ([loader contract](assets.md#4-the-loader-contract-and-the-import-seam)): `OwnerThread`, because FreeType faces are created by the system's thread (section 2); the database reads and checks the bytes on a worker and calls `Load` in `ProcessCompletions` or `LoadNow`. `Load` reads the payload, loads the face (a copy into the system's allocator), and adds the pinned pages and their glyphs to the mode's atlas. A font has no dependencies. The host or game registers the loader: `assets.RegisterLoader(new FontLoader(text))`. **The database's owner thread must be the `TextSystem`'s owner thread** (both are the main thread in a host): the database calls `OwnerThread` loaders on its own owner thread, and every `TextSystem` member checks its own. If they differ, each `Load` throws `WrongThreadException` from that check, which the database turns into a `Failed` asset (`ErrorKind.Unspecified` with the exception's message, logged at `Error` with the stack, as the loader contract says); `Release` would throw the same way, so a host must not pair them.
- **Hot reload.** A reimported font is a new `Font` (new `FontId`) swapped in by the database, and the old one is released with `Replaced` and disposed: its cache entries go, its pinned pages free. Code that reads the font through its handle each frame (the assets note's rule) lays out with the new one at its next layout; a layout made with the old one draws nothing for its glyphs (they are no longer resolvable) until laid out again.
- **The baking entry point** (the asset pipeline note's font importer calls it):

```csharp
public static class FontBaker
{
    public static Result<FontBakeOutput> Bake(ReadOnlySpan<byte> font, FontBakeOptions options);   // any thread, concurrently
}

public sealed record FontBakeOptions
{
    public required INativeAllocator Allocator { get; init; }
    public required IReadOnlyList<int> Sizes { get; init; }        // pixel sizes, 1-16 of 4-512
    public required IReadOnlyList<CodePointRange> Characters { get; init; }
    public FontRenderMode Mode { get; init; }
    public FontHinting Hinting { get; init; }
    public int SdfSpread { get; init; } = 8;                       // 2 to 32; SDF mode only
    public int PageSize { get; init; } = 1024;                     // a power of two, 256 to 4,096
    public int MaxPages { get; init; } = 16;                       // 1 to 16
}

public readonly record struct CodePointRange(int First, int Last); // inclusive

public sealed record FontBakeOutput
{
    public required byte[] Payload { get; init; }                  // the FONT payload above
    public required IReadOnlyList<int> MissingCodePoints { get; init; }   // ascending; the importer's BEC2401 warning
}
```

`Bake` creates its own FreeType library through an internal `TextSystem` on the calling thread and disposes it before returning, so the cooker calls it from any number of workers at once with no shared state; it needs no GPU. It is **deterministic**: sizes ascending, code points ascending within each size, the skyline packer of section 5 fed in that order (glyph order, not area order), so equal inputs and the same FreeType binary give equal bytes. Characters the font lacks are skipped and listed. Glyphs that don't fit `MaxPages` fail the bake with `Unsupported` ("16 pages of 1024 texels hold 3,210 of 4,000 glyphs"). This note defines the payload and its writer. The [asset pipeline note's font importer](asset-pipeline.md#3-importers) (its Fonts paragraph, `docs/design/asset-pipeline.md:418`) is one call to `FontBaker.Bake`: it maps its settings onto `FontBakeOptions` (`sizes`, `mode`, `characters`, `sdfSpread` 2-32 with default 8 in SDF mode, `hinting` with `mono` in bitmap mode, `pageSize` 256-4,096 with default 1,024) and keeps `MaxPages` at 16; it reports `MissingCodePoints` as `BEC2401` and a bake that doesn't fit 16 pages as `BEC2402`. The pages live inside the `FONT` payload and are no sub-assets of their own, because they are CPU data that join Text's atlas (section 5), whereas a `TXTR` loads straight into a GPU texture.

## 10. Host integration, threading, ownership and allocation

**The per-frame call.** `TextSystem.BeginFrame()` advances the atlases' frame stamp, which makes pages untouched in the previous frame evictable (section 5). Call it once per frame before any `Resolve`: in a host, from a module's `BeginFrame` ([runtime note, the frame loop](runtime.md#4-the-frame-loop)), which the Runtime also calls on minimised frames. A host that never calls it is safe: no page ever becomes evictable, the atlas fills, and further new glyphs stay non-resident with the overflow logged once. Rendering2D's resolve and upload run in its own frame phases (#293). Nothing else runs per frame; until the Runtime installs Text by default, the game's own `EngineModule` creates the system in `Start`, calls `BeginFrame`, and disposes it in `Stop`, after Rendering2D's mirror.

**The cooker on worker threads.** Decision: **one system per thread** (section 2), never a thread-safe system. `FontBaker` makes that automatic; tools that lay out on workers create a system per worker.

| Type or member | Threads | Ownership | Managed allocation |
|------|---------|-----------|------------|
| `TextSystem` | owner thread, checked on every member | the creator; `Dispose` disposes the fonts that are left, the newest first, frees the pages and the line-break table, calls `FT_Done_Library`, then frees the memory record and the `GCHandle` | `Create`, `LoadFont` (the `Font`, its names) |
| `Font` | its system's owner thread | the caller of `LoadFont`, or the database through `FontLoader`; must be disposed before its system (its system disposes leftovers and logs a `Warning` for each, in every build) | none after load |
| `GlyphAtlas`, `AtlasPage` | owner thread | the system's | none: the glyph table is sized at `Create`, pages are native |
| `TextLayout`, `RichTextBuffer` | one thread at a time; no affinity | the caller's | growth past their capacity only |
| `RichText.Parse` | any thread (pure) | none | none beyond the buffer's growth |
| `FontBaker.Bake` | any thread, concurrently | its own library per call | the payload and its lists |
| `FontLoader` | `Load` and `Release` on the system's owner thread | the caller's; the database holds it | at load |
| Option records, value types, `IInlineIconSource` | any (immutable) / the layout's thread | the caller's; Text keeps no reference to an icon source after the call | none |

**When something fails at the end.** `Font.Dispose` closes the face, then frees the copy of the file, and logs last: if `FT_Done_Face` fails, that is an `Error` in the log, and the copy is freed all the same. `TextSystem.Dispose` goes on in the same way: a font, the library or the record that can't be released doesn't keep the rest, and a free that the allocator refuses is logged once, at the system's end. A logger lets nothing out of a sink but an `OutOfMemoryException`; the first one is thrown again once everything is released.

**Allocation per member.** **Zero managed bytes:** `Layout` and `Measure` of text whose code points and glyph metrics are cached, into a `TextLayout` with enough capacity; every `TextLayout` query; `Resolve` of resident glyphs, and of new glyphs too (rasterising uses FreeType's memory and the pages, both native, and a cache table sized at `Create`); `TryGet`; `TryTakeDirtyRegion`; `BeginFrame`; `Statistics`; `RichText.Parse` into a buffer with capacity; `HasGlyph`. **Native only:** rasterising (FreeType through the allocator), a page's first use. **Managed allocation (load-time work; Runtime's `MarkFrameNonSteady`):** `Create`, `LoadFont` and `FontLoader.Load`, a `TextLayout` or `RichTextBuffer` growing, `FontBaker.Bake`, failures (their messages) and the first-time log lines. JIT import binding happens in `Create` (section 2).

## 11. Licence duties

- **FreeType, under the FreeType License (FTL).** The package distributes FreeType under the FTL, not the GPL (`LICENSES/BRUTAL-FREETYPE-THIRD-PARTY-NOTICES.txt:23-27`). The FTL requires binary distributions to state "that the software is based in part of the work of the FreeType Team, in the distribution documentation" (`LICENSES/FTL.txt:116-118`), and any use to acknowledge it "somewhere in your documentation" (`LICENSES/FTL.txt:35-38`). The package's notices give the credit text (`LICENSES/BRUTAL-FREETYPE-THIRD-PARTY-NOTICES.txt:35-38`): "Portions of this software are copyright © 2026 The FreeType Project (https://freetype.org). All rights reserved." and "This software is based in part of the work of the FreeType Team."
- **The same package's other components:** libpng (libpng License 2.0) and FreeType's BDF and PCF drivers (MIT), each with its licence in `LICENSES/BRUTAL-FREETYPE-THIRD-PARTY-NOTICES.txt`; zlib (Zlib licence) in `Ahwoo.BRUTAL.ZLib`'s `LICENSES/BRUTAL-ZLIB-THIRD-PARTY-NOTICES.txt`. Both packages also carry BRUTAL's `LICENSE.txt` and `NOTICE.txt`.
- **The Unicode data, under the Unicode License V3** (section 6): the licence text in the Text package's `LICENSES/UNICODE-THIRD-PARTY-NOTICES.txt` goes wherever the package's code goes, and the credits hold the line "Contains data derived from the Unicode Character Database, copyright 1991-2026 Unicode, Inc., under the Unicode License V3."
- **What the publish step must do** (the publishing note, #292, per [Architecture 3.23](../03-architecture.md#323-brutal-licence-compliance-features)): for a game that ships `BrutalEngine.Text`, copy both packages' `LICENSES/` folders and `NOTICE.txt`, and Text's own `LICENSES/` folder, into the build output, and print the FreeType and Unicode credit lines above into the generated `CREDITS.txt`; the Credits API lists FreeType, libpng, zlib and the Unicode data (section 6) with those texts. A test in #292's issues checks the output for a game that uses Text.
- **Test fonts** committed for Text's tests (section 13) are test data, never shipped; each file's licence is recorded beside it.

## 12. Failure modes

| Failure | Result |
|---------|--------|
| FreeType library or an export missing | `Create` fails `Unavailable`, naming the library or export |
| `FT_New_Library` fails, or the line-break data is missing or damaged | `Create` fails (`OutOfMemory` or `Native`; `InvalidData`); nothing left allocated |
| Font bytes empty or over `MaxFontBytes` | `LoadFont` fails `InvalidData` |
| Unknown or unaccepted format, a WOFF, bare CFF or Mac resource file; no Unicode character map; colour-only font | `Unsupported`, with FreeType's error name or the format |
| Corrupt font, face index past the file's last face, no glyphs, nothing to draw | `InvalidData` (FreeType's error name, or what was expected) |
| A glyph fails to load or render; a code point no font has; a colour bitmap | Data: the glyph is `Missing` (`.notdef` or nothing), `MissingGlyphCount` counts it, a `Warning` once per font |
| Atlas full in the current frame; glyph larger than a page | Data: not resident this frame, `AtlasOverflows`, a `Warning` once per system |
| Malformed rich text | Data: the tag is literal text, `ErrorCount` counts it |
| Unknown icon name, or no icon source | Data: a zero-width `MissingIcon` glyph |
| Corrupt `FONT` payload; newer payload version | `FontLoader.Load` fails `InvalidData` naming the field; `Unsupported` with the versions |
| A bake that doesn't fit `MaxPages`; invalid bake settings | `Unsupported`; `ArgumentException` |
| Allocator out of memory inside FreeType | `OutOfMemory` from `LoadFont`, also when FreeType went on without the memory (section 3); or the glyph `Missing` |
| A `Font` of another `TextSystem` passed to `Layout` or `Measure` | `ArgumentException` |
| Wrong thread; a disposed system or font; invalid options or indices; a short destination span | `WrongThreadException`; `ObjectDisposedException`; `ArgumentException` or `ArgumentOutOfRangeException`; `ArgumentException` |
| A load after the system's last font id, 4,294,967,295 | `InvalidOperationException` |

## 13. Testing

All in `tests/BrutalEngine.Text.Tests`, on Windows and Linux CI, with no GPU, every system over a `TrackingAllocator` that must report no leak after `Dispose` (`ThrowIfLeaks`).

- **Native boundary:** `Create` and `Dispose` on both runners; the bound imports; the struct layout table of section 2, field by field, with `Marshal.OffsetOf` and `sizeof` per OS; the memory callbacks under a failing allocator (FreeType sees null; `LoadFont` returns `OutOfMemory`); a shrinking realloc row that calls the callback directly with `new_size` below `cur_size` over blocks from a test allocator with a canary after each block (the first `new_size` bytes copied, no canary touched), a growing row, and a failing row (null returned, the old block's bytes unchanged and still freeable); a Type 1 font loaded through `LoadFont` (FreeType's `ps_table_done` shrinks its tables) leaves no canary touched before the format check rejects it; `FREETYPE_PROPERTIES` set in the test process's environment changes nothing (bitmaps identical with and without it); `FtCheck`'s table against a committed copy of `fterrdef.h`'s lines.
- **Faces:** every rejection of section 3 (empty, over the limit, a Type 1 or BDF file, a font without a Unicode map, a truncated TrueType file, a face index past the end) and the cleanup after each (the tracking allocator holds nothing); `FaceIndex` -1 and 65,536 refused with `ArgumentOutOfRangeException` before FreeType is called, and one past the last face `InvalidData`; a collection's second face; `Layout` and `Measure` with a font from another system throw `ArgumentException`, and `Layout` leaves its destination cleared; a variable font at its default instance.
- **Rasterisation:** each hinting row of section 4 and SDF, with fixed expected dimensions and bearings for chosen glyphs; mono output only 0 and 255; the spread range 2-32 and its edges; spread switching between two fonts; embedded strikes; **cross-OS checksums**: CRC-32s of a fixed glyph set per font, mode and size compared with one committed file on both OSes (section 4).
- **Atlas:** the skyline packer against a model (no overlaps, padding kept, inside the page, CsCheck sequences); eviction order by frame stamp, pages used this frame never evicted, overflow when all are, a full cache table; dirty-region unions and `Version`; pinned pages added and removed with their font; a growth row that fills `MaxDynamicPages` pages and resolves every glyph again afterwards.
- **Line breaking:** the rows of Unicode's `LineBreakTest.txt` 18.0.0 that involve none of AK, AP, AS, VF and VI (16,680 of 19,346 rows, counted by a scratch script), committed gzip-compressed with the Unicode licence notice; every row must match.
- **Layout:** wrapping, emergency breaks, hanging spaces, newlines of every kind, tabs, alignment, line heights with mixed sizes and fallback fonts, bitmap-mode pixel snapping, kerning with a `kern` font and none with a GPOS-only font, fallback order and `Missing`. **Property tests:** no line is wider than `MaxWidth` unless it is one unbreakable cluster run (`Words`) or one cluster (`WordsAndGraphemes`); layout is deterministic (same input, same output); `Measure` equals `Layout`'s size.
- **Queries:** carets at every cluster boundary of strings with surrogates, combining marks and emoji sequences; both affinities at soft breaks; hit-tests above, below, left and right of the text; selection rectangles across lines, reversed ranges and newlines; word stops. **With an icon** (a `RichTextBuffer` holding `ab<icon=coin/>cd`): carets at index 2 (before the U+FFFC) and 3 (after it) are on each side of the icon box, `NextCaretStop(2)` is 3, hit-tests on the left and right halves of the icon box return 2 and 3, a selection of 2..3 gives one rectangle exactly over the icon box, `TextLength` is 5, and the same with a missing icon (zero-width box, both carets at one x).
- **Rich text:** every tag and value edge, nesting to 16 and past it, each malformed form kept literal with its error index, `<<`, unclosed tags, `a < b` and `<3` kept literal with no error, one U+FFFC and one name-store entry per icon with `GetIconName` returning the name; the parsed spans laid out with colours, sizes, underlines and icons (a test icon source, and none).
- **Allocation** (`GC.GetAllocatedBytesForCurrentThread`, background GC off in the project): 1,000 frames of `BeginFrame`, laying out cached text into a reused layout, the four queries, `Resolve` and `TryTakeDirtyRegion` allocate 0 bytes; so does a frame that rasterises new glyphs.
- **The font payload:** every reader check of section 9, one row per field and per side of each limit; round trips of `FontBaker.Bake` output through the reader; bake determinism (twice, byte-equal) and its missing-character list. **Fuzz targets** (SharpFuzz, nightly, docs/05's fuzz tier, when SharpFuzz is approved as a dependency by the assets work): the payload reader and `RichText.Parse`.
- **NativeAOT smoke:** a `text` path in `tests/BrutalEngine.Aot.Smoke` that creates a system over a tracking allocator, loads a committed font, lays out and resolves text in both modes, checks a glyph checksum and leaks nothing; run in the JIT and NativeAOT steps of the smoke jobs on both OSes. The harness is shared with M1 work, so the issue that adds the path edits it after any open harness change has merged.
- **Generated test fonts:** `TestFontBuilder` writes small TrueType fonts and collections in memory, with outlines, a `kern` table and names of the test's choice, and the broken forms of them, so most rows need no font file. It can't show CFF, colour, bitmap-only or variable fonts: the check of a face's format and flags is a function of its own, tested by table.
- **Test fonts** from others, committed under `tests/BrutalEngine.Text.Tests/Fonts/` with a README recording each file's licence: a TrueType font with a `kern` table (Bitstream Vera Sans, Bitstream Vera licence), a GPOS-only font (Noto Sans Regular, SIL OFL 1.1), a CFF font and a pixel font under the OFL, and a variable font; the issue that commits them names the files and versions.
- **Architecture:** Text joins `tests/BrutalEngine.Architecture.Tests` (layering with the `Text -> Assets` edge, binding surface, static state, the ship gate).

Mutation self-checks, for example: read `FT_Long` fields as `int` (the Linux layout row fails); evict a page used this frame; drop the hanging-space rule; let a caret stop inside a cluster.

## Levels of control

Every design note names what each level of control offers ([ADR-0019](../adr/0019-levels-of-control.md); [docs/08](../08-workflow.md), rule 2). For text:

- **Use.** Fonts as assets (`AssetRef<Font>`, picked in the editor), text drawn by Rendering2D's text API (#293) and the UI's labels and fields (M3); rich-text markup in strings. Defaults throughout.
- **Configure.** `TextSystemOptions` (atlas page size and count, cache size, font size limit); the font importer's settings (sizes, mode, spread, hinting, characters, page size; the asset pipeline note) and `FontOptions` for code-loaded fonts; `TextLayoutOptions` per text (fallback chain, size, mode, wrapping, alignment, line spacing, tab size, colour).
- **Extend.** These are the level-3 extension points: public API under semver, documented with their contracts, covered by section 13's tests.
  - **Inline icons:** `IInlineIconSource` (section 7). Called during layout, possibly every frame, on the layout's thread; it must not allocate (ADR-0019 decision 6) and must return the same answer for the same name within a frame.
  - **Font sources:** `LoadFont` takes bytes from anywhere (the VFS, generated data, the network), so custom font sources need no interface.
  - **Shapers: none in M2, deliberately.** A shaping seam would be shaped by HarfBuzz's needs (clusters, GPOS positions, bidi runs), which S8's ADR (M5) settles; making one public now would freeze an API before its only real implementation exists.
- **Replace.** Use Text without Rendering2D: lay out, `Resolve`, and draw the pages with your own renderer (the pages are plain `R8Unorm` texels). Use `FontBaker` and the payload in your own tools. Or skip Text and draw your own glyph quads with Rendering2D's sprite API. Every test in section 13 drives a system without a host, so this level is tested by construction.

## Editor needs

What the editor needs from Text ([ADR-0020](../adr/0020-editor-before-1-0.md); [docs/08](../08-workflow.md), rule 2):

- **Crisp text at every scale.** Editor UI uses bitmap mode with `RasterScale` set to each window's `DisplayScale`, so glyphs are rasterised for that window's pixels and again when it moves to a monitor with another scale (section 4); SDF stays for scalable game text. On mixed-DPI monitors both scales' glyphs coexist in the atlas.
- **Font assets by GUID.** Font fields are `AssetRef<Font>` (section 9), saved as the GUID; the inspector shows the font's family, style, format and baked sizes, and the importer settings (the asset pipeline note). An edited font file is reimported and swapped while the game plays (hot reload, section 9).
- **Text in several worlds.** The editor creates one `TextSystem` for its lifetime on its main thread and shares it, its fonts and its atlases with every world, play session and window it hosts; one Rendering2D mirror per device serves them all. Atlas eviction is by frame, so a world that stops drawing lets its glyphs age out.
- **Text editing in the editor's own UI** (the UI core, M3): the queries of section 6 and the IME display rules, with no Text change.
- **Game-code reload** ([ADR-0021](../adr/0021-reload-game-code.md)): Text holds no game type across calls (an icon source is used during one layout and not kept), so it has nothing to clear before a reload.

## 14. Issue split

Every row is counted the same way: source with every XML doc section, in units measured on `main`; one `PublicAPI.Unshipped.txt` line per public type and member, the compiler-generated members of records included; tests at the measured ratio of the row's closest analogue on `main`, plus any fixed part the row names. Project scaffolding has no tests of its own. The interop rows count each import or mirrored struct as one documented data member or record, since each is a short declaration with its doc comment.

| Unit | Lines | Measured on `main` |
|------|------:|--------------------|
| `D`: a data member (property, factory, small method, import) | 13 | `src/BrutalEngine.Platform/Vfs/VfsPath.cs`: 188 for 14 members |
| `L`: a member with an algorithm or I/O behind it | 24 | `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`: 291 for 12 members |
| `R`: one behaviour or format rule | 24 | `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs`: 307 for its 13 failure kinds |
| `C`: one checked field or limit, with its message | 20 | `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`: 565 for 29 checks |
| `V`: a record struct of up to 4 fields, or a mirrored struct | 35 | `src/BrutalEngine.Platform/MouseWheelData.cs`: 35 |
| `E`*n*: an enum of *n* members | 11 + 4*n* | `src/BrutalEngine.Platform/MouseButton.cs`: 35 for 6 members |
| `ID`: a value struct with equality, hash, `ToString` and operators | 105 | `src/BrutalEngine.World/Entity.cs`: 105 |
| `S`: project scaffolding | 35 | `src/BrutalEngine.Platform/BrutalEngine.Platform.csproj`: 11 and `tests/BrutalEngine.Platform.Tests/BrutalEngine.Platform.Tests.csproj`: 17, plus `PublicAPI.Shipped.txt`, the solution line, the Architecture.Tests reference and CHANGELOG, about 7 |

| Tests | Ratio or lines | Measured on `main` |
|-------|---------------:|--------------------|
| Values and parsing | 1.6 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs` 597 and `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` 204, for the 495 of `src/BrutalEngine.Platform/Vfs/VfsPath.cs` and `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` |
| Checks | 1.6 × src | `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs` 390, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs` 273 and `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs` 258, for `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`'s 565 |
| Stateful services | 1.5 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs` 438, for `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`'s 291 |
| `P`: a property test class | 204 | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` |

In the Scope column each term is its lines, then its unit in parentheses; Src is their sum; "Tests from" is the row's ratio times its source without scaffolding, plus any fixed part; Counted is Src + API + Tests. The issues share one project and one `PublicAPI.Unshipped.txt`, so they run one at a time in this order unless their blockers allow otherwise. Every row is under the ~800-line PR cap.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests from | Tests | Counted |
|-------|------------|---------------------|----:|----:|------------|------:|--------:|
| T1 feat(text): add the Text project with the FreeType imports | this note | project scaffolding with the FreeType central version 35 (S); the 18 imports 234 (18 D); the full-tier path and its self-test case 24 (R) | 293 | 0 | 1.6 × 258 | 413 | 706 |
| T2 feat(text): mirror the FreeType structs read through pointers | T1 | `FtFaceRec`, `FtGlyphSlotRec`, `FtGlyphMetrics`, `FtSizeRec`, `FtSizeMetrics` 175 (5 V) | 175 | 0 | 1.6 × 175 | 280 | 455 |
| T3 feat(text): mirror the FreeType structs the engine allocates | T1 | `FtBitmap`, `FtBitmapSize`, `FtVector`, `FtBBox`, `FtGeneric`, `FtMemoryRec` 210 (6 V) | 210 | 0 | 1.6 × 210 | 336 | 546 |
| T4 feat(text): check FreeType statuses | T1 | `Check`, `Error`, `Name` 72 (3 L); the error table 24 (R); the kind mapping 72 (3 R: unsupported formats, out of memory, data errors) | 168 | 0 | 1.6 × 168 | 269 | 437 |
| T5 feat(text): create and dispose the text system | T2, T3, T4 | `TextSystemOptions` 78 (6 D); their validation 24 (R); `Create`, `Dispose` 48 (2 L); `Options`, `FreeTypeVersion` 26 (2 D); the memory callbacks 48 (2 L); rules 72 (3 R: no environment properties, imports bound at creation, the owner-thread check) | 296 | 27 | 1.5 × 296 | 444 | 767 |
| T6 feat(text): load fonts from memory | T5 | `Font`'s `Id`, `FamilyName`, `StyleName`, `Name`, `IsScalable`, `HasKerning`, `UnitsPerEm`, `GlyphCount`, `IsDisposed` 117 (9 D); `FontId` 35 (V); `LoadFont`, `Dispose` 48 (2 L); checks 80 (4 C: the size limit, the format, the Unicode map, the glyph count) | 280 | 22 | 1.5 × 280 | 420 | 722 |
| T7 feat(text): add font options and glyph keys | T6 | `FontOptions` 78 (6 D); their validation 24 (R); `FontRenderMode` 19 (E2); `FontHinting` 27 (E4); `GlyphKey` 105 (ID); `Options`, `HasGlyph` 26 (2 D) | 279 | 43 | 1.6 × 279 | 446 | 768 |
| T8 feat(text): rasterise glyphs in bitmap and SDF modes | T7 | `FontFormat` 19 (E2); `Font.Format` 13 (D); size selection and strikes 24 (L); rendering and the mono conversion 48 (2 L); the spread property per font 24 (L); rules 120 (5 R: load flags per hinting, colour bitmaps refused, failed loads as missing glyphs, bitmap-only fonts in SDF mode, the SDF raster size) | 248 | 4 | 1.5 × 248 | 372 | 624 |
| T9 feat(text): pack atlas pages | T7 | `GlyphAtlas`'s `Mode`, `PageSize`, `PageCount`, `Version`, `GetPage` 65 (5 D); `AtlasPage` 78 (6 D); `AtlasRegion` 35 (V); the skyline packer 48 (2 L); rules 48 (2 R: padding, dirty-region unions) | 274 | 32 | 1.6 × 274 | 438 | 744 |
| T10 feat(text): cache and resolve glyphs | T8, T9 | `AtlasGlyph` 65 (5 D); `Resolve`, `TryGet` 48 (2 L); the glyph table 24 (L); `BeginFrame`, `BitmapAtlas`, `SdfAtlas` 39 (3 D); rules 96 (4 R: eviction by frame stamp, pages used this frame kept, overflow, a disposed font's glyphs) | 272 | 16 | 1.5 × 272 | 408 | 696 |
| T11 feat(text): generate the line-break data | T1 | the generator 72 (3 L: reading the data files, LB1's resolution, the two-stage table); loading the table at `Create` 24 (L); rules 48 (2 R: the input checksums, the table's CRC) | 144 | 0 | 1.6 × 144 | 230 | 374 |
| T12 feat(text): find line-break opportunities | T11 | the pair rules 144 (6 R: LB2-LB8a, LB9-LB11, LB12-LB17, LB18-LB22, LB23-LB27, LB28-LB31); the state machine 24 (L) | 168 | 0 | 1.6 × 168 | 269 | 437 |
| T13 feat(text): add layout options | T7 | `TextLayoutOptions` 143 (11 D); their validation 24 (R); `TextWrap`, `TextAlignment` 46 (2 E3) | 213 | 38 | 1.6 × 213 | 341 | 592 |
| T14 feat(text): add laid-out glyphs and lines | T13 | `PositionedGlyph` 117 (9 D); `TextLine` 117 (9 D); `GlyphFlags` 31 (E5) | 265 | 44 | 1.6 × 265 | 424 | 733 |
| T15 feat(text): lay out lines | T14, T12, T8 | `TextLayout`'s constructor, `Glyphs`, `Lines`, `Size`, `TextLength`, `MissingGlyphCount`, `Clear` 91 (7 D); `Layout` 24 (L); the metrics and character-map caches 24 (L); rules 144 (6 R: wrapping at opportunities, emergency breaks at clusters, newlines and tabs, hanging spaces, line heights, fonts of another system) | 283 | 8 | 1.5 × 283 | 424 | 715 |
| T16 feat(text): align, kern, fall back and measure | T15 | rules 96 (4 R: alignment, kerning, per-code-point fallback, missing glyphs); `Measure` 24 (L); `TextMeasurement` 35 (V) | 155 | 12 | 1.5 × 155 + P 204 | 436 | 603 |
| T17 feat(text): add text colours and styles | T13 | `TextColor` 35 (V); `White` 13 (D); `TextStyle` 52 (4 D); `TextSpanFields` 31 (E5); `TextStyleSpan` 65 (5 D) | 196 | 46 | 1.6 × 196 | 314 | 556 |
| T18 feat(text): add rich-text buffers | T17 | `RichTextBuffer` 104 (8 D); rules 48 (2 R: growth, one U+FFFC and one name-store entry per icon) | 152 | 9 | 1.6 × 152 | 243 | 404 |
| T19 feat(text): parse rich-text markup | T18 | `Parse` 24 (L); `RichTextResult` 35 (V); checks 160 (8 C: tag names, colours, sizes, icon names, nesting depth, unmatched closes, unclosed tags, escapes) | 219 | 13 | 1.6 × 219 | 350 | 582 |
| T20 feat(text): lay out styled text and inline icons | T16, T19 | `Layout` of a buffer 24 (L); `IInlineIconSource` 13 (D); `InlineIcon` 35 (V); `Underlines` 13 (D); `TextUnderline` 35 (V); rules 96 (4 R: span sizes and line heights, colours, icon boxes, underline geometry) | 216 | 26 | 1.5 × 216 | 324 | 566 |
| T21 feat(text): query carets and hit-tests | T15 | `GetCaret`, `HitTest` 48 (2 L); `CaretPosition`, `TextHit` 70 (2 V); `CaretAffinity` 19 (E2); rules 72 (3 R: affinity at soft breaks, clamping outside the text, whole clusters) | 209 | 29 | 1.6 × 209 | 334 | 572 |
| T22 feat(text): query selections and caret stops | T21 | `GetSelectionRects` 24 (L); the four stops 52 (4 D); `TextRect` 35 (V); rules 48 (2 R: one rectangle per line, word stops at break opportunities) | 159 | 17 | 1.6 × 159 | 254 | 430 |
| T23 feat(text): add text statistics | T10, T15 | `TextStatistics` 104 (8 D); `Statistics` 13 (D); the zero-allocation rule 24 (R) | 141 | 16 | 1.5 × 141 | 212 | 369 |
| T24 feat(text): bake fonts | T10 | `Bake` 24 (L); `FontBakeOptions` 104 (8 D); `CodePointRange` 35 (V); `FontBakeOutput` 26 (2 D); the payload writer 48 (2 L); rules 48 (2 R: deterministic order, missing characters) | 285 | 45 | 1.6 × 285 | 456 | 786 |
| T25 feat(text): read cooked font payloads | T24 | checks 220 (11 C: version, mode, hinting, spread, size count, page count, page size, reserved bytes, face length, the size table, glyph records); `BakedSizes` and pinned pages 24 (L) | 244 | 1 | 1.6 × 244 | 390 | 635 |
| T26 feat(text): load font assets | T25; Assets' loader contract and database on `main` | `FontLoader` 65 (5 D); rules 48 (2 R: the `Text -> Assets` edge with its layer-map row, hot-reload replacement) | 113 | 6 | 1.5 × 113 | 170 | 289 |
| T27 test(text): add the NativeAOT smoke path | T10, T16 | the `text` scenario 48 (2 L); its CI steps and the leak check 24 (R) | 72 | 0 | 1.5 × 72 | 108 | 180 |

The rows come to about 15,300 counted lines. T11's committed binary table and T12's compressed test data add no counted lines. T26 adds the `Text -> Assets` edge to `EngineLayers` and to the [architecture tests' layer map](architecture-tests.md#the-layer-map), with this justification: Text provides the font loader (kind `FONT`) and the host or game registers it. T27 edits the shared smoke harness and the smoke jobs' steps, so it waits for open M1 harness work. Fuzz targets wait for the SharpFuzz dependency (the assets note's A34). Each issue's CHANGELOG entry goes under `## [Unreleased]`.

## Consistency with Architecture 3.12, docs/07 and R7

| They say | This note | Why |
|----------|-----------|-----|
| "The cooker pre-bakes glyph atlases for declared sizes" (3.12) | Baked pages travel inside the `FONT` payload, packed by Text | Pages are CPU data that join Text's atlas; the asset pipeline note's font importer calls `FontBaker` (section 9) |
| Bitmap "(pixel fonts, exact pixel output)" and SDF "with outlines and shadows" (3.12) | Both modes; outlines and shadows are drawn by #293 | Drawing is Rendering2D's (the contract above) |
| Layout "kerning" (3.12) | `kern`-table kerning only in M2 | The pinned FreeType has GPOS kerning off (probe, section 6) |
| Native calls only in backend projects, "`Text` internals" (docs/07) | All FreeType calls are in internal types of Text | As stated |
| "Document LTR-only support" (R7) | Section 8 | As stated |

Every ADR holds: ADR-0016 (section Purpose), ADR-0019 and ADR-0020 (Levels of control, Editor needs), ADR-0021 (nothing to clear), ADR-0024 (sections 4 and 6). Nothing here deviates from an ADR.

## Not verified

- The note is design only; nothing in it has run in the engine. The FreeType facts marked as probed come from a scratch C program, outside the repository, linked against the package's linux-x64 binaries on the Arch dev host: the library version, `FT_Error_String` returning null, the `kern`-only kerning, the SDF spread range and output, and the binding calls listed in section 2 (NativeAOT and trimming). **None was probed on Windows.**
- The per-OS struct offsets come from clang compiling the pinned headers for both targets, not from running on Windows; T2 and T3's layout rows prove them on each CI OS.
- That `png18.dll` and `zlib.dll` load from the application directory on Windows without a resolver (section 2).
- That FreeType renders byte-identical bitmaps on Windows and Linux (section 4).
- `CLong`/`CULong` blittability under `DisableRuntimeMarshalling` and `StringInfo.GetNextTextElementLength` allocating nothing are taken from the .NET documentation; T1, T2 and T15's rows check them.
