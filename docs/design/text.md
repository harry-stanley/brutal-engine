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
    public FontId Id { get; }                                      // unique in its system, never reused
    public string FamilyName { get; }                              // FT_FaceRec.family_name; "" when the font has none
    public string StyleName { get; }
    public string Name { get; }                                    // FontOptions.Name, else "<family> <style>"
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
    public int FaceIndex { get; init; }                            // in a collection; 0 to num_faces - 1
    public FontRenderMode DefaultMode { get; init; }               // a hint for UI defaults; layout takes the mode per call
    public FontHinting Hinting { get; init; }                      // bitmap mode only
    public int SdfSpread { get; init; } = 8;                       // pixels at the raster size, 2 to 32 (section 4)
    public int SdfRasterSize { get; init; } = 48;                  // pixels, 8 to 256; used when BakedSizes is empty
    public string? Name { get; init; }                             // for messages and debug names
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

**Not imported.** `FT_Init_FreeType` (`freetype/freetype.h:2351`) also runs `FT_Set_Default_Properties`, which reads the `FREETYPE_PROPERTIES` environment variable (`freetype/freetype.h:2346`; the option is on in the packaged `freetype/config/ftoption.h:112`), so a user's environment could change hinting and the baked bytes. Text calls `FT_New_Library` and `FT_Add_Default_Modules` instead and never calls `FT_Set_Default_Properties` (`freetype/ftmodapi.h:523`). `FT_Error_String` (`freetype/fterrors.h:282`) returns null in the pinned build (probe below), so it isn't imported either.

**Library name.** `"freetype"` resolves through the runtime's default probing: `freetype.dll` on win-x64, `libfreetype.so` on linux-x64 (the package ships that name as a full copy), from the application directory in NativeAOT and RID-specific output and from `runtimes/<rid>/native/` in RID-agnostic test output, where both packages' natives land in one folder. Its dependencies `png18.dll`/`libpng18.so.18` and `zlib.dll`/`libzlib.so.1` load from the same folder: on Linux through RUNPATH `$ORIGIN` (observed: the probe below linked against a copy of that folder), on Windows through the DLL search of the loaded library's directory (cited, not observed: the first code issue's native-boundary row on Windows CI proves it). No `DllImportResolver` is registered, so Text adds no process-global state. A missing library fails `Create` with `Unavailable` ("FreeType library missing: " and the runtime's message).

**NativeAOT and trimming.** `LibraryImport` with `DisableRuntimeMarshalling` generates direct calls over blittable types only (pointers, `int`, `uint`, `CLong`, `CULong`), so nothing is marshalled at run time and nothing needs trimming roots. NativeAOT binds imports lazily on first call (nothing configures `DirectPInvoke`), as the Vulkan backend's note records for VMA ([graphics-vulkan, Memory](graphics-vulkan.md#6-memory)); on the JIT the first call's binding allocates. So `Create` binds every import used after creation by calling each once with a null handle, which FreeType rejects without side effects (probe below: `Invalid_Face_Handle` or `Invalid_Argument`, and 0 from `FT_Get_Char_Index`); a binding failure (`EntryPointNotFoundException`) fails `Create` with `Unavailable`. The AOT smoke harness gains a `text` path (section 13).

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
| `FT_SizeRec` (`freetype/freetype.h:2011-2018`) | `face` 0=, `generic` 8=, `metrics` 24= | 88/64 (prefix: 80/52) |
| `FT_Size_Metrics` (`freetype/freetype.h:1974-1987`) | `x_ppem` 0=, `y_ppem` 2=, `x_scale` 8/4, `y_scale` 16/8, `ascender` 24/12, `descender` 32/16, `height` 40/20, `max_advance` 48/24 | 56/28 |
| `FT_Bitmap_Size` (`freetype/freetype.h:506-516`) | `height` 0=, `width` 2=, `size` 8/4, `x_ppem` 16/8, `y_ppem` 24/12 | 32/16 |
| `FT_Bitmap` (`freetype/ftimage.h:275-286`) | `rows` 0=, `width` 4=, `pitch` 8=, `buffer` 16=, `num_grays` 24=, `pixel_mode` 26=, `palette_mode` 27=, `palette` 32= | 40/40 |
| `FT_Vector` (`freetype/ftimage.h:75-80`) | `x` 0/0, `y` 8/4 | 16/8 |
| `FT_BBox` (`freetype/ftimage.h:118-123`) | `xMin` 0/0, `yMin` 8/4, `xMax` 16/8, `yMax` 24/12 | 32/16 |
| `FT_Generic` (`freetype/fttypes.h:468-473`) | `data` 0=, `finalizer` 8= | 16/16 |
| `struct FT_MemoryRec_` (`freetype/ftsystem.h:169-175`) | `user` 0=, `alloc` 8=, `free` 16=, `realloc` 24= | 32/32 |

A test (section 13) asserts `Marshal.OffsetOf` of every mirrored field and `sizeof` of every mirror on each CI OS against this table, so a wrong mirror fails on the OS it breaks.

### Memory: FreeType through `INativeAllocator`

`FT_New_Library` takes an `FT_Memory` (`freetype/ftsystem.h:169-175`): `alloc(memory, long size)`, `free(memory, block)` and `realloc(memory, long cur_size, long new_size, block)` (`freetype/ftsystem.h:87-88`, `:108-109`, `:141-144`). Text allocates the `FtMemoryRec` from `TextSystemOptions.Allocator`, stores a `GCHandle` to the allocator in `User`, and points the three callbacks at static `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` methods that call `Allocate(size, 16)`, `Free` and allocate-copy-free (`cur_size` bytes copied). So every byte FreeType allocates is tracked, and a `TrackingAllocator` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:212-222`) proves `Dispose` freed it. The callbacks never throw: `INativeAllocator.Allocate` throws `OutOfMemoryException` on failure (`src/BrutalEngine.Core/Memory/INativeAllocator.cs:33`), which the callback catches and turns into a null return (FreeType then reports `Out_Of_Memory`); a non-positive size returns null without calling the allocator. A reverse call per FreeType allocation costs a transition, not managed memory.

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
- **Its own name table.** `FT_Error_String` returns null in the pinned build (`FT_CONFIG_OPTION_ERROR_STRINGS` is commented out in the packaged `freetype/config/ftoption.h:597`, and the probe confirms the binary agrees), so `Name` reads a table of the 94 errors of `freetype/fterrdef.h` (from `Cannot_Open_Resource` 0x01, `freetype/fterrdef.h:61`, to `Corrupted_Font_Glyphs` 0xBA, `freetype/fterrdef.h:277`), written as a `switch` in the first interop issue and checked against the header by a test that parses a committed copy of the lines.
- **Kinds:** `Unknown_File_Format` (0x02) is `Unsupported`; `Out_Of_Memory` (0x40) is `OutOfMemory`; the font-data families (0x03-0x04, 0x08-0x0A, 0x10-0x18 glyph errors, 0x51-0x58 stream errors, 0x80-0x9E TrueType and SFNT, 0xA0-0xA4 CFF, 0xB0-0xBA BDF) are `InvalidData`; every other code (argument, handle, module, raster and cache errors) is `EngineError.Native(code, message)`, an engine bug or a broken native build. The message is built only on failure.

### Threads and the library

FreeType's rules (`freetype/freetype.h:547-550`, `freetype/freetype.h:630-635`): a face is used by one thread at a time, and faces of one library are created and destroyed by one thread at a time. **Decision: one `FT_Library` per `TextSystem`, and a `TextSystem` is owner-thread only**: `Create` records `ThreadAffinity.CurrentThread()` and every member calls `ThrowIfNotCurrentThread` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:258`) in every build, throwing `WrongThreadException`. Worker threads that need FreeType (the cooker) use their own system or `FontBaker` (section 9), which creates one per call. Nothing is shared between libraries.

### `unsafe` soundness

Each `unsafe` block's comment states one of these arguments:

1. **Font bytes.** `FT_New_Memory_Face` doesn't copy its buffer ("You must not deallocate the memory before calling FT_Done_Face", `freetype/freetype.h:2611`). The `Font` owns the native copy and frees it only after `FT_Done_Face` returned (section 3).
2. **Reading FreeType's structs.** `FtFaceRec*`, its `Glyph` and `Size` are valid until `FT_Done_Face`; the slot's bitmap is valid until the next `FT_Load_Glyph` or `FT_Render_Glyph` on that face. Text reads them on the owner thread immediately after the call that filled them and copies what it keeps.
3. **Copying a bitmap into a page.** The copy is bounded by the region the packer returned (width and rows checked against the region before the copy, which was sized from them) and by `rows × |pitch|` of the source; a negative pitch (bottom-up rows) is read from the last row.
4. **Memory callbacks.** `User` holds a `GCHandle` that is freed only after `FT_Done_Library` returned; the callbacks are static `UnmanagedCallersOnly` methods (fixed entry points) and catch every exception.
5. **Property names** are UTF-8 literals (`"sdf"u8`, `"spread"u8`), which live in the assembly's data and need no pinning; the property value is a local `int` whose address FreeType reads during the call only.

## 3. Faces from memory

- **Ownership.** `LoadFont(data, options)` checks `data.Length` against `MaxFontBytes` (`InvalidData` above it, `InvalidData` for an empty span), allocates `data.Length` bytes from `TextSystemOptions.Allocator`, copies, and calls `FT_New_Memory_Face`. The `Font` owns that memory for its lifetime; `Dispose` calls `FT_Done_Face` and then frees it. If any step after the copy fails, the face (if created) and the copy are released before the `Result` returns, so a failed load holds nothing.
- **Face index.** `FontOptions.FaceIndex` selects a face in a collection (TTC/OTC); an index past the end fails in `FT_New_Memory_Face` with `Invalid_Argument`, which `LoadFont` reports as `InvalidData` naming the index (not `FtCheck`'s default `Native`). The font importer accepts single fonts only (#283); code-first users may load collections.
- **Formats.** **Decision: TrueType outlines and OpenType CFF only**: `FT_Get_Font_Format` must return `"TrueType"` or `"CFF"`; anything else FreeType can open (Type 1, CID-keyed Type 1, BDF, PCF, Windows FNT, PFR) is `Unsupported`, so the engine's test matrix covers every accepted format. **Variable fonts are accepted at their default instance** (no axis API in M2; most current open-source families ship variable). Bitmap-only TrueType (embedded strikes, no outlines) is accepted for bitmap mode at its strike sizes (section 4).
- **Required:** a Unicode character map (`FT_Select_Charmap(FT_ENCODING_UNICODE)`; failure is `Unsupported`, "no Unicode character map") and at least one glyph (`num_glyphs` > 0, else `InvalidData`). Colour-only fonts (`FT_FACE_FLAG_COLOR` with no outlines) are `Unsupported`.
- **A corrupt font** fails with FreeType's status mapped by `FtCheck` (`InvalidData` or `Unsupported`, with FreeType's error name). Corruption FreeType only finds when loading a glyph surfaces later as a missing glyph (section 6), logged once per font at `Warning`.
- `FamilyName`, `StyleName` and `Name` are read once into managed strings (Latin-1/ASCII as FreeType reports them); they allocate at load only.

## 4. Rasterisation

**Bitmap mode.** Glyphs are rasterised at the exact pixel size `p = round(Size × RasterScale)`, 1 to 1,024 (section 6's options; above 1,024 the glyph is laid out but never resident). Per `FontHinting`:

| Hinting | Load flags | Render mode | Output |
|---------|-----------|-------------|--------|
| `Normal` | `FT_LOAD_TARGET_NORMAL` | `FT_RENDER_MODE_NORMAL` | 8-bit coverage |
| `Light` | `FT_LOAD_TARGET_LIGHT` | `FT_RENDER_MODE_LIGHT` | 8-bit coverage, vertical-only hinting |
| `None` | `FT_LOAD_NO_HINTING` | `FT_RENDER_MODE_NORMAL` | 8-bit coverage, unhinted |
| `Mono` | `FT_LOAD_TARGET_MONO` | `FT_RENDER_MODE_MONO` | 1-bit, converted by `FT_Bitmap_Convert` to 8-bit (0 or 1) and scaled to 0 or 255 |

`Mono` is the pixel-font mode: exact pixel output with no anti-aliasing. Its glyphs are drawn at whole-pixel positions (section 6) and sampled with nearest filtering by Rendering2D (#293). Pixel fonts are sized at multiples of their design size; that is the game's choice, not enforced. **Embedded bitmap strikes:** in bitmap mode `FT_LOAD_NO_BITMAP` is not set, so FreeType uses a strike whose size equals `p` when the font has one; a bitmap-only font is set with `FT_Select_Size` to the strike whose `y_ppem` (26.6) equals `p` × 64, and a size it lacks leaves those glyphs non-resident and flagged `Missing` (layout still uses the nearest strike's metrics, scaled). A bitmap whose `pixel_mode` isn't `MONO` or `GRAY` (colour strikes) is refused: the glyph is `Missing`.

**SDF mode.** Glyphs load with `FT_LOAD_NO_HINTING | FT_LOAD_NO_BITMAP` at the SDF raster size and render with `FT_RENDER_MODE_SDF` (`freetype/freetype.h:3796`), FreeType's `sdf` module: 8-bit values where 128 is the outline and `128 * (distance / spread + 1)` clamps to 0-255 (`freetype/ftdriver.h:824-834`). `spread` is a **library-wide** property, so before rendering an SDF glyph Text sets `FT_Property_Set(library, "sdf", "spread", &spread)` to the font's `SdfSpread` whenever it differs from the value last set. The probe found the module accepts 2 to 32 and rejects 0, 1, 33 and 64 with `Invalid_Argument`; `FontOptions` validates the same range (the importer's draft range of 1-32 in #283 must start at 2). **Raster size versus displayed size:** an SDF glyph is rendered once at a raster size and scaled when drawn. The raster size is the font's smallest baked size at or above the displayed pixel size (largest if none), or `SdfRasterSize` for a font with no baked sizes, so one atlas entry serves every displayed size. Bitmap-only fonts in SDF mode leave every glyph `Missing`.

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
