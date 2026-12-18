# Design: 2D materials, shapes and text drawing (`BrutalEngine.Rendering2D`)

## Purpose

This note completes `BrutalEngine.Rendering2D`'s public API on top of the [2D renderer note](rendering2d.md): materials (the built-in set and game-authored custom materials built from the cooker's shader reflection), material assets and their importer, anti-aliased shapes for debug drawing, gizmos and grids, and drawing text laid out by [Text](text.md) in bitmap and SDF modes with outlines and shadows ([Architecture 3.9](../03-architecture.md#39-2d-renderer-brutalenginerendering2d) and [3.12](../03-architecture.md#312-text-brutalenginetext); [roadmap M2](../09-roadmap.md#m2-2d-essentials-03)). It is the API sketch for those code issues (section 12). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)).

Everything here lives in the Rendering2D project the 2D renderer note creates (an L3 library, `tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:27`, released in 0.3.0 because the release milestone is 2, `src/Directory.Build.props:30`); its CHANGELOG entries go under `## [Unreleased]` (`CHANGELOG.md:10`). It uses the listed edge `Rendering2D -> Text` (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:62`) and the `Rendering2D -> Assets` edge the 2D renderer note adds. It needs no change in Graphics, Text, Assets, World or Runtime, and no new package.

- Decision (maintainer, 2026-11-27): **shaders.** Rendering2D's built-in shaders follow [ADR-0012](../adr/0012-m1-shader-cooking.md): committed `.slang` and SPIR-V, the CI re-cook byte check, layouts declared in C#. Custom materials build their layouts from the cooker's reflection ([asset pipeline note, section 3](asset-pipeline.md#3-importers)) through Graphics' public API (section 3).
- Decision (maintainer, 2026-11-27): **textures** are uncompressed `Rgba8UnormSrgb`, glyph pages `R8Unorm`, in M2.
- Decision (maintainer, 2026-11-27): **host-agnostic.** Each per-frame call this note adds is placed in a frame phase of the [2D renderer note's host integration](rendering2d.md#9-host-integration); a game wraps them in its own `EngineModule` until the Runtime installs a 2D module.
- The scope update on #293 (comment 7841666433): branch from `main` over the merged text, asset pipeline and 2D renderer notes; gizmos, selection outlines, grids and gizmo picking (section 5); what the UI core needs; the Levels of control and Editor needs sections; materials as assets referenced as `AssetRef<Material>`, with parameters the inspector can show.
- The clarification on #293 (comment 7841865718) **changes two merged notes, in their owned parts only:** the 2D renderer note's `SpriteRenderer2D` holds `AssetRef<Material> Material` and `uint MaterialData` instead of a runtime `MaterialHandle`, which meant nothing once saved in a scene, and its extractor resolves the material ([2D renderer note, section 7](rendering2d.md#7-world-extract-culling-and-interpolation)); and the asset pipeline note's importer and diagnostics tables gain the `material` importer and the `BEC28xx` range (section 4). Nothing else in either note changes.

**The contracts used unchanged** (the PR lists each with its section): from the 2D renderer note, `MaterialHandle` (4 bytes, `default` the built-in sprite material), `Sprite2D.Material` and `MaterialData`, the 48-byte instance layout and 64-byte push constants (section 4), the sort key's material and texture slots (section 3), frame bind groups per texture, `WhiteTexture` and `PlaceholderTexture`, render hooks with their counted debug groups (section 9), `LoadTimeWork`, and its device-loss owner (section 10); from the text note, Text referencing no Graphics type, the glyph pages and their mirror contract (section 5), the exact-pixel rule left to this note (section 6), U+FFFC icons and `IInlineIconSource` (section 7), and the caret and selection queries; from the asset pipeline note, the `SHDR` payload, one SPIR-V module per entry point, the reflection tables and their `BindingType` mapping (section 3); from the asset database note, the loader contract (section 4) and `AssetRef<T>` (section 1); from the graphics note, pipelines, bind groups, uploads, the frame graph and zero allocation in steady frames.

## 1. Public types

```csharp
namespace BrutalEngine.Rendering2D.Materials;

public sealed record MaterialSet2DOptions
{
    public required Renderer2D Renderer { get; init; }       // not owned; one set per renderer
    public Logger? Logger { get; init; }                     // category "Rendering2D.Materials"; null: the renderer's
    public int MaxMaterials { get; init; } = 4096;           // live materials, 1..65,535
}

public sealed class MaterialSet2D : IDisposable              // owner thread: the renderer's
{
    public static Result<MaterialSet2D> Create(MaterialSet2DOptions options);
    public Renderer2D Renderer { get; }
    public Material BitmapText { get; }                      // the default bitmap text material
    public Material SdfText { get; }                         // the default SDF text material
    public MaterialSet2DStatistics Statistics { get; }
    public Result<Shader2D> CreateShader(ReadOnlySpan<byte> payload, string name);   // a cooked SHDR payload
    public Result<Material> CreateMaterial(MaterialOptions2D options);
    public Result<Material> CreateInstance(Material source);  // a code-owned copy: its own parameters and handle
    public bool TryGet(MaterialHandle handle, out Material? material);   // false for default and stale handles
    public void Dispose();                                    // disposes every material and shader it created
}

public readonly record struct MaterialSet2DStatistics
{
    public int Materials { get; init; }                      // live, built-in ones included
    public int Shaders { get; init; }
    public int Pipelines { get; init; }                      // made so far for (material, target format) pairs
    public long ParameterUploadBytes { get; init; }          // written by the last Record
}

public sealed record MaterialOptions2D
{
    public required MaterialKind Kind { get; init; }
    public Shader2D? Shader { get; init; }                   // Custom: required; built-in kinds: null
    public string EntryPoint { get; init; } = "";            // Custom: the shader's fragment entry point by name
    public MaterialBlend Blend { get; init; }
    public Filter Filter { get; init; } = Filter.Linear;     // Custom: the sampler at set 1, binding 5; text kinds use their own
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];   // 0..16
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];    // 0..4; Custom only
    public string Name { get; init; } = "Material";          // 1..64 characters, for messages and debug names
}

public sealed class Material : IDisposable                   // owner thread
{
    public MaterialHandle Handle { get; }                    // what packets and sprites carry
    public string Name { get; }
    public MaterialKind Kind { get; }
    public MaterialBlend Blend { get; }
    public Filter Filter { get; }
    public Shader2D? Shader { get; }
    public string EntryPoint { get; }
    public bool IsDisposed { get; }
    public int ParameterCount { get; }
    public MaterialParameter2D GetParameter(int index);      // the declaration and its current value
    public bool TryFindParameter(ReadOnlySpan<char> name, out int index);   // ordinal; no allocation
    public void SetParameter(int index, Vector4 value);      // ArgumentOutOfRangeException outside Min..Max
    public int TextureCount { get; }
    public MaterialTextureEntry GetTexture(int index);
    public void SetTexture(int index, TextureViewHandle view);   // rebuilds the material's bind group: load-time work
    public void Dispose();                                   // code-owned only; idempotent
}

public enum MaterialKind { Custom = 0, BitmapText, SdfText }
public enum MaterialBlend { PremultipliedAlpha = 0, Additive, Opaque }
public enum MaterialParameterType { Float = 0, Float2, Float4, Color, Int }

public readonly record struct MaterialParameter2D
{
    public string Name { get; init; }                        // 1..64 UTF-8 bytes of [A-Za-z0-9_]
    public MaterialParameterType Type { get; init; }
    public Vector4 Value { get; init; }                      // the components the type uses; the rest 0
    public float Min { get; init; }                          // per used component; Color: 0
    public float Max { get; init; }                          // Color: 1
}

public readonly record struct MaterialTextureEntry
{
    public string Name { get; init; }                        // a set-1 texture binding's reflected name
    public string Path { get; init; }                        // the source form's path (section 4); "" elsewhere
    public AssetId Id { get; init; }                         // the payload's texture id; none for code-made materials
    public TextureViewHandle View { get; init; }             // the bound view; default: the renderer's WhiteTexture
}

public sealed class Shader2D : IDisposable                   // owner thread; immutable after creation
{
    public string Name { get; }
    public int EntryPointCount { get; }
    public ShaderEntryPoint2D GetEntryPoint(int index);
    public int BindingCount { get; }
    public ShaderBinding2D GetBinding(int index);            // ascending by set, then binding
    public int PushConstantSize { get; }
    public ShaderStages PushConstantStages { get; }
    public bool IsDisposed { get; }
    public void Dispose();                                   // code-owned only; idempotent
}

public readonly record struct ShaderEntryPoint2D(string Name, ShaderStages Stage);

public readonly record struct ShaderBinding2D
{
    public int Set { get; init; }
    public int Binding { get; init; }
    public BindingType Type { get; init; }
    public int Count { get; init; }
    public ShaderStages Visibility { get; init; }
    public string Name { get; init; }
}
```

- **`MaterialHandle`** (the 2D renderer note's 4-byte value) is filled in here: bits 0-15 are a slot index in the set's table and bits 16-31 the slot's generation, through an internal constructor. Index 0 is the built-in sprite material, so `default` keeps meaning it with or without a set. A slot's generation starts at 1 and grows by one each time the slot is freed, skipping 0, so a handle of a disposed or replaced material is **stale**: `TryGet` returns false and `Renderer2D.Prepare` throws `StaleHandleException` naming the packet and entry (section 7). `MaxMaterials` live materials fit; one more is `InvalidOperationException` naming the option, as the 2D renderer note treats its capacities.
- **One set per renderer.** `Create` attaches the set to the renderer through an internal link (one assembly): `Prepare` and `Record` find materials through it. A second set for the same renderer is `InvalidOperationException`; a non-default handle reaching a renderer with no set is stale. The set must be disposed before its renderer; disposing the renderer first disposes the set and logs a `Warning`. `Create` checks the options (`ArgumentNullException`, `ArgumentOutOfRangeException` naming the option), creates the built-in materials' objects (section 2) and registers as a device owner (section 8). Its expected failures are the device's (`Unsupported`, `OutOfMemory`, `Unavailable`), all or nothing.
- **Who owns what.** Materials and shaders made by `CreateMaterial`, `CreateInstance` and `CreateShader` belong to the caller, who disposes them (the set disposes leftovers). Materials and shaders loaded as assets (section 4) belong to the asset database: their `Dispose` throws `InvalidOperationException`, and the loader releases them. `CreateInstance` is how a game changes a parameter for one sprite without changing every user of a shared asset material.
- **Parameters** are typed values with a range, so the editor's inspector can show and limit them (Editor needs). Each takes one 16-byte slot of the material's 256-byte parameter block, in declaration order: `Float` uses `x`, `Float2` `xy`, `Float4` all four, `Color` all four (sRGB straight alpha in 0..1, written to the block **linear** with straight alpha), `Int` `x` as a whole number in -16,777,216..16,777,216, written as a 32-bit integer. `SetParameter` writes the CPU copy and marks the block dirty; the next `Record` that draws the material writes it with one `WriteBuffer` (no allocation). Values outside `Min..Max`, non-finite values and a non-whole `Int` throw `ArgumentOutOfRangeException` naming the parameter. A built-in kind's `Parameters` are any subset of its names below, with their types; the rest keep their defaults (0, and transparent black for colours).

Typed parameter blocks for the built-in text materials:

```csharp
public readonly record struct SdfTextParameters                // em units: fractions of the font size
{
    public float Softness { get; init; }          // extra edge blur, 0..0.25; 0: one pixel of anti-aliasing
    public float Dilate { get; init; }            // -0.1..0.1: thinner or bolder
    public float OutlineWidth { get; init; }      // 0..0.25
    public uint OutlineColor { get; init; }       // 0xRRGGBBAA, sRGB, straight alpha
    public Vector2 ShadowOffset { get; init; }    // each -1..1, y down
    public float ShadowSoftness { get; init; }    // 0..0.25
    public uint ShadowColor { get; init; }        // alpha 0: no shadow
    public void ApplyTo(Material material);       // ArgumentException unless Kind is SdfText; ArgumentOutOfRangeException
    public static SdfTextParameters Read(Material material);
}

public readonly record struct BitmapTextParameters
{
    public Vector2 ShadowOffset { get; init; }    // content units, each -64..64
    public uint ShadowColor { get; init; }        // alpha 0: no shadow
    public void ApplyTo(Material material);       // ArgumentException unless Kind is BitmapText
    public static BitmapTextParameters Read(Material material);
}
```

Their fields are the materials' parameters by name (`softness`, `dilate`, `outlineWidth`, `outlineColor`, `shadowOffset`, `shadowSoftness`, `shadowColor`; `shadowOffset`, `shadowColor`), in that slot order, with those ranges; a `uint` colour is a `Color` parameter. `ApplyTo` sets every field; `Read` reads them back. The text-drawing types are in section 6, the shape types in section 5, the asset types in section 4.

## 2. Built-in shaders

| Material | Source | Entry points | Group 1 |
|----------|--------|--------------|---------|
| Sprite (`default`) | the 2D renderer note's `sprite2d.slang` | its own | none |
| Bitmap text, SDF text, every custom material's vertex stage | `src/BrutalEngine.Rendering2D/Shaders/material2d.slang` | `material_vertex`, `text_bitmap`, `text_sdf` | binding 0 parameters, binding 5 sampler |
| Shapes (section 5) | `src/BrutalEngine.Rendering2D/Shaders/shapes2d.slang` | `shape_vertex`, `shape_fragment` | none (group 0 holds the polygon vertices) |

- **Committed and embedded** as ADR-0012 and the 2D renderer note do: each source is listed in the `shaders.cook.json` beside it, with `column-major` matrices, and its cooked SPIR-V (`<source>.<entry>.spv`, one module per entry point) is committed and embedded in the assembly. The cook job re-cooks every shader a committed manifest lists and fails on any byte difference (`.github/workflows/ci.yml:267-269`), so both new sources are covered once their manifest lands. The cook tool names every entry point `main` (`samples/SpriteStress/Rendering/SpriteShaders.cs:20-21`), so each pipeline stage uses `main`.
- **Layouts declared in C#.** The built-in text materials share one pipeline layout: group 0 is the renderer's own bind group layout (sprite texture at binding 0, sampler at binding 1, [2D renderer note, section 4](rendering2d.md#4-batching-and-the-instanced-path)), group 1 is `{0: UniformBuffer, Fragment; 5: Sampler, Fragment}`, and the push-constant range is the renderer's 64 bytes for `Vertex | Fragment`. Group 0 must be the renderer's layout handle itself, because a bind group matches only "the very bind group layout handle the pipeline layout lists at that index" (`docs/design/graphics.md:685`), and the renderer's per-texture frame groups are made from that handle.
- **Vertex input** is the 2D renderer note's 48-byte instance at instance rate, locations 0-5, unchanged; `material_vertex` makes the quad's corners from the vertex index as `sprite2d`'s vertex stage does, and passes the fragment stage this interface:

| Location | Type | Content |
|---------:|------|---------|
| 0 | `float2` | texture coordinate in the sprite texture (group 0) |
| 1 | `float4` | colour: the instance colour decoded from sRGB, times the push-constant colour, **linear and premultiplied** |
| 2 | `float2` | the corner coordinate in the unit square, interpolated: 0..1 across the quad |
| 3 | `uint` | `MaterialData`, flat (not interpolated) |

- **Blending: premultiplied alpha.** Every built-in material outputs linear premultiplied colour and blends with `BlendState.PremultipliedAlpha` (`docs/design/graphics.md:549`), as sprites do, so text and shapes composite with sprites in one convention. Targets are sRGB, so blending happens in linear space ([2D renderer note, section 6](rendering2d.md#6-render-layers-and-targets)). Glyph pages hold coverage or distance, not colour, so they aren't sRGB and aren't premultiplied; the shader premultiplies.
- **Bitmap text** (`text_bitmap`) samples the page with the material's own **nearest** sampler at set 1, binding 5, whatever the renderer's `SpriteFilter` is, and outputs `colour × coverage`. A shadow instance (below) outputs `ShadowColor × coverage`.
- **SDF text** (`text_sdf`) samples with a **linear** sampler. A texel `v` (0..1) is a signed distance of `d = (255v - 128) / 128 × spread` raster pixels, positive inside: FreeType's SDF output subtracts 128 to give the distance, "positive and negative results corresponding to the inside and the outside" (FreeType 2.14.3, `freetype.h`, `FT_Render_Mode`), with `spread` the font's (text note, section 4). With `e` the glyph's raster size in pixels per em and `t` the screen-space scale `0.5 × (length(ddx(p)) + length(ddy(p)))` of the texel position `p = uv × PageSize` (raster pixels per screen pixel): `D = d + Dilate × e`, `w = max(t, Softness × e)`, face coverage `cf = saturate(D / w + 0.5)`, outline coverage `co = saturate((D + O) / w + 0.5)` with `O = min(OutlineWidth × e, spread - 1)`, and the output `lerp(outlineColour, colour, cf) × co` (premultiplied). A shadow instance outputs `ShadowColour × saturate((D + O) / max(t, ShadowSoftness × e) + 0.5)`. So edges stay one screen pixel wide at any size, from the screen-space derivatives.
- **The material word.** For text materials `MaterialData` carries: bits 0-5 the glyph's SDF spread (2-32; 0 in bitmap mode), bits 6-15 its raster size in pixels (1..1,023; 0 in bitmap mode), bit 16 set on a shadow instance, bits 17-31 zero. A custom material used for text receives the same word; on sprites it receives the sprite's `MaterialData` unchanged.
