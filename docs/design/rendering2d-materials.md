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

## 3. Custom materials

**What a game authors** is a Slang fragment shader and a material that names it (section 4). **Custom materials replace the fragment stage only in M2:** the vertex stage is always `material_vertex`, so the instance layout, the push constants, culling, sorting and pixel-perfect snapping stay the 2D renderer note's, and a custom material can't break them. Custom vertex stages (per-material vertex data, deformation) wait for a need and an additive option. The shader must import nothing from the engine, because the shader importer's only search path is the assets folder ([asset pipeline note, section 3](asset-pipeline.md#3-importers)); it declares the interface itself:

```slang
struct MaterialVaryings2D
{
    [[vk::location(0)]] float2 uv;
    [[vk::location(1)]] float4 color;                    // linear, premultiplied
    [[vk::location(2)]] float2 local;
    [[vk::location(3)]] nointerpolation uint materialData;
};

struct MaterialParameters2D { float4 values[16]; };       // slot i is parameter i (section 1)

[[vk::binding(0, 0)]] Texture2D spriteTexture;            // the sprite's texture, from the renderer
[[vk::binding(0, 1)]] ConstantBuffer<MaterialParameters2D> parameters;
[[vk::binding(1, 1)]] Texture2D noise;                    // material textures at bindings 1-4, by name
[[vk::binding(5, 1)]] SamplerState materialSampler;

float4 dissolve(MaterialVaryings2D input) : SV_Target     // the entry point the material names
{
    float n = noise.Sample(materialSampler, input.local).r;
    float4 texel = spriteTexture.Sample(materialSampler, input.uv);
    return n < parameters.values[0].x ? float4(0, 0, 0, 0) : texel * input.color;
}
```

Its `.slang.meta` lists the entry point with stage `fragment` (the shader importer's `entryPoints` setting). A committed fixture shader of this shape is the GPU tests' custom material (section 11).

**From reflection to layouts.** A material is created from a `Shader2D` (the `SHDR` payload's reflection tables) and checked against these rules; the first broken one fails with `InvalidData` naming the shader, the binding or entry point, and the rule:

1. The named entry point exists and its stage is `Fragment`. Other entry points in the payload are ignored.
2. Set 0 declares at most binding 0 as `SampledTexture` and binding 1 as `Sampler`, each with `Count` 1: the renderer's group. Nothing else may be in set 0.
3. Set 1 declares at most: binding 0 `UniformBuffer` (the parameter block), bindings 1-4 `SampledTexture`, binding 5 `Sampler`, each with `Count` 1. No binding is in a set above 1.
4. `PushConstantSize` is 0: a custom fragment reads per-draw values from its varyings and parameters, not from the renderer's push constants.
5. A material with parameters has set 1, binding 0; one with a texture entry names a set-1 texture binding (by its reflected name, ordinal), each binding at most once.

The material's **group-1 layout** is exactly the reflected set-1 bindings, each visible to `Fragment`; its **pipeline layout** is `[the renderer's group-0 layout, that layout]` with the renderer's 64-byte range for `Vertex | Fragment`, so the renderer's frame groups and push constants fit it as they fit the sprite pipeline. A reflected texture binding with no texture entry is bound to the renderer's `WhiteTexture`. The material owns, from creation: the group-1 layout, a 256-byte `Uniform | CopyDestination` buffer when binding 0 is declared, a sampler (`Filter`, clamp to edge) when binding 5 is declared, and a persistent group-1 bind group, rebuilt by `SetTexture`.

**The block layout is a convention the loader can't check.** The `SHDR` payload's binding table carries a uniform buffer's set, binding and name, but not its size or members ([asset pipeline note, section 3](asset-pipeline.md#3-importers), the binding entry), so the parameter block is fixed at 16 `float4` slots and the parameters' names, types and ranges come from the material, not from the shader. The parameter names the inspector shows are therefore the material's; texture slot names are the shader's. A later `SHDR` version that reflects members would let the loader check the block (Not verified, follow-ups).

**Reflection format.** Materials accept `SHDR` payload version 1, either matrix layout (the vertex stage owns every matrix); a newer version is the shader loader's `Unsupported` (section 4).

**Pipelines per target format** are made on **first use**: the first `Record` that draws a material into a pass of a given format makes its pipeline layout (once) and a pipeline for that format (`material_vertex` and the material's fragment, instance layout as section 2, the material's blend, sRGB target), and sets the renderer's `LoadTimeWork`. Views target only `Rgba8UnormSrgb` and `Bgra8UnormSrgb` ([2D renderer note, section 10](rendering2d.md#10-gpu-resources-and-device-loss)), so a material has at most two pipelines. Blends map to `BlendState.PremultipliedAlpha`, no blend (`Opaque`), and `Additive` as `(One, One)` for colour and alpha, built with `BlendState`'s constructor: Graphics' `Additive` preset weights colour by the source alpha (`src/BrutalEngine.Graphics/BlendState.cs:34-36`), which would count alpha twice on premultiplied colour. The pipeline layout is made at first use too, not at creation, so that a material loaded during device recovery never holds the renderer's old group-0 layout (section 8).

**Hot reload.** A re-imported shader or material is a new object swapped in by the database (section 4). Its dependants reload with it ([asset database note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)); the new material has a new handle, and the extractor reads it through its `AssetRef<Material>` every frame, so sprites switch at the next extract. A packet a game keeps across frames holds the old handle, which is stale after the swap; the game refills it after the database's `Reloaded` event, the 2D renderer note's rule for device loss. Parameters set at run time on an asset material are lost with the swap; the editor writes them to the source first (Editor needs).

## 4. Material assets

### The source file (`.material.json`)

```json
{
  "version": 1,
  "shader": "shaders/dissolve.slang",
  "entryPoint": "dissolve",
  "blend": "premultiplied",
  "filter": "linear",
  "parameters": [ { "name": "amount", "type": "float", "value": [0.5], "min": 0, "max": 1 } ],
  "textures": [ { "name": "noise", "path": "textures/noise.png" } ]
}
```

- `version` 1; `shader` a path relative to the file's folder that ends in `.slang`, or a built-in name, `builtin:bitmap-text` or `builtin:sdf-text`; `entryPoint` for a `.slang` shader only (1..64 ASCII identifier characters); `blend` `premultiplied` (the default), `additive` or `opaque`; `filter` `nearest` or `linear` (the default), custom shaders only; `parameters` 0..16 objects with `name`, `type` (`float`, `float2`, `float4`, `color`, `int`), `value` (an array of as many numbers as the type uses; colours four numbers in 0..1), `min` and `max` (required for custom shaders; colours none); `textures` 0..4 objects with `name` and `path` (ending in `.png` or `.tga`), custom shaders only. A built-in shader takes only its parameter names (section 1) with their types, any subset, the rest at their defaults, and its ranges when `min` and `max` are omitted. Unknown properties, duplicate names and a `value` outside `min..max` are errors. JSON is read with the pipeline's rules (`Utf8JsonReader`, `MaxDepth`, no comments or trailing commas).
- **`MaterialPayload.ParseSource`** reads that form; **`MaterialPayload.Write`** writes the cooked payload below. Both are pure and allocate their results:

```csharp
public static class MaterialPayload                          // any thread, concurrently
{
    public static Result<MaterialSourceDocument> ParseSource(ReadOnlySpan<byte> json);   // InvalidData naming the property
    public static byte[] Write(MaterialPayloadContent content);                         // ArgumentException for a rule below
}

public sealed record MaterialSourceDocument
{
    public required string Shader { get; init; }             // the path or built-in name as written
    public string EntryPoint { get; init; } = "";
    public MaterialBlend Blend { get; init; }
    public Filter Filter { get; init; } = Filter.Linear;
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];   // Name and Path
}

public sealed record MaterialPayloadContent
{
    public required MaterialKind Kind { get; init; }
    public AssetId Shader { get; init; }                     // Custom: the SHDR asset; built-in kinds: none
    public string EntryPoint { get; init; } = "";
    public MaterialBlend Blend { get; init; }
    public Filter Filter { get; init; } = Filter.Linear;
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];   // Name and Id
}
```

**The `material` importer** (in `tools/BrutalEngine.Importers`, internal like the other built-in importers): extension `.material.json` (the longest suffix wins over `.json`), output `""`: `MATL`, settings none, sidecars created automatically. It follows the input-map importer's pattern ([asset pipeline note, section 3](asset-pipeline.md#3-importers)): `ReadSource`, `MaterialPayload.ParseSource` (its failure is `BEC2801` with the message), then each path through `ResolveAsset` (recorded; `NotFound`, or a path with another extension, is `BEC2802`), an unknown built-in name or a parameter a built-in doesn't have is `BEC2803`, and the output is `MaterialPayload.Write`'s bytes with the shader and textures as its dependencies. Importers referencing Rendering2D is a downward edge (L6 to L3), so `EngineLayers` needs no row. The asset pipeline note's importer table and diagnostics table list this importer and the range.

### The cooked payload (`MATL`)

Rendering2D declares the kind `MATL` for materials, as the asset database note asks modules with loaders to declare theirs ([assets note, section 1](assets.md#1-identity)). Payload version 1, little-endian:

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 1 | Kind | 0 custom, 1 bitmap text, 2 SDF text |
| 3 | 1 | Blend | 0 premultiplied alpha, 1 additive, 2 opaque |
| 4 | 1 | Filter | 0 nearest, 1 linear; 1 for built-in kinds, which ignore it |
| 5 | 1 | ParameterCount | 0..16 |
| 6 | 1 | TextureCount | 0..4; 0 for built-in kinds |
| 7 | 1 | Reserved | 0 |
| 8 | 16 | Shader | custom: the `SHDR` asset's id (canonical bytes), non-zero; built-in kinds: all zero |
| 24 | 2 | EntryPointLength | `u16`: custom 1..64, built-in kinds 0; the name starts the string table |
| 26 | 2 | Reserved | 0 |
| 28 | 4 | StringBytes | `u32` |
| 32 | 32 x ParameterCount | Parameters | NameOffset `u32`, NameLength `u8` (1..64), Type `u8` (0-4), reserved `u16` 0, Value 4 x `f32`, Min `f32`, Max `f32` |
| then | 24 x TextureCount | Textures | NameOffset `u32`, NameLength `u8` (1..64), 3 reserved bytes 0, the `TXTR` asset's id (16 canonical bytes, non-zero) |
| then | StringBytes | Strings | UTF-8 names: the entry point, then parameter names, then texture names; the payload ends exactly here |

The loader checks, in order, and fails with `InvalidData` naming the field: the length at least 32; version; kind, blend and filter values; both counts; reserved bytes; the shader id against the kind; the entry point's length against the kind; the exact total `32 + 32P + 24T + S`; each parameter's name (inside the strings, valid UTF-8, the name rule, unique), type, values (finite; the components the type doesn't use 0; `Int` whole; each used component inside `Min..Max`; `Min <= Max`; colours in 0..1 with `Min` 0 and `Max` 1), and a built-in kind's names and types; each texture's name (as for parameters) and id (non-zero, unique, listed in `context.Dependencies`); and the shader id listed in `context.Dependencies`.

A worked example: the dissolve material above, with the shader `5d6a0c3e-1f2b-4c8d-9e7a-0b1c2d3e4f50` and the texture `a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d`; 107 bytes:

```text
0000  01 00 00 00 01 01 01 00 5d 6a 0c 3e 1f 2b 4c 8d
0010  9e 7a 0b 1c 2d 3e 4f 50 08 00 00 00 13 00 00 00
0020  08 00 00 00 06 00 00 00 00 00 00 3f 00 00 00 00
0030  00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3f
0040  0e 00 00 00 05 00 00 00 a1 b2 c3 d4 e5 f6 4a 7b
0050  8c 9d 0e 1f 2a 3b 4c 5d 64 69 73 73 6f 6c 76 65
0060  61 6d 6f 75 6e 74 6e 6f 69 73 65
```

### Loaders

```csharp
public sealed class ShaderLoader : IAssetLoader<Shader2D>        // the database's owner thread
{
    public ShaderLoader(MaterialSet2D materials);                // doesn't own the set
    public AssetKind Kind { get; }                               // SHDR, computed on each read
    public AssetLoaderTraits Traits { get; }                     // OwnerThread, Bytes, RecreateOnDeviceLoss
    public Result<Shader2D> Load(in AssetLoadContext context);
    public void Release(Shader2D asset, AssetReleaseReason reason);   // destroys its modules, except with DeviceLost
}

public sealed class MaterialLoader : IAssetLoader<Material>      // the database's owner thread
{
    public MaterialLoader(MaterialSet2D materials);
    public AssetKind Kind { get; }                               // MATL
    public AssetLoaderTraits Traits { get; }                     // OwnerThread, Bytes, RecreateOnDeviceLoss
    public Result<Material> Load(in AssetLoadContext context);
    public void Release(Material asset, AssetReleaseReason reason);   // frees its handle; GPU objects except with DeviceLost
}
```

- **`ShaderLoader`** owns the shader loader the asset pipeline note leaves to the 2D renderer's material system ([its section 3](asset-pipeline.md#3-importers)): `Load` reads the `SHDR` payload with every rule of that note's table (first failure `InvalidData` naming the field, a newer version `Unsupported`) and creates one shader module per entry point with `ShaderCodeFormat.SpirV`, as `CreateShader` does. A shader has no dependencies.
- **`MaterialLoader`** reads the `MATL` payload, takes the shader with `context.GetDependency<Shader2D>(id)` and each texture's view with `context.GetDependency<TextureAsset>(id).View`, and calls `CreateMaterial`. **A missing dependency** never reaches `Load`: a dependency that fails fails the material with the dependency's error kind ([asset database note, section 11](assets.md#11-failure-modes)), and the cooker reports an unresolvable path as `BEC2802`; a sprite whose material is `Failed` draws with the built-in sprite material and is counted as unresolved (the 2D renderer note, section 7).
- Both are `OwnerThread` loaders, because they call the device ([assets note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)): **the database's owner thread must be the renderer's**, as the text note requires for fonts. Registration: `assets.RegisterLoader(new ShaderLoader(materials))` and `new MaterialLoader(materials)`.
- **Scenes reference materials** as `AssetRef<Material>` in `SpriteRenderer2D.Material` ([2D renderer note, section 7](rendering2d.md#7-world-extract-culling-and-interpolation)), saved as the GUID; the extractor resolves them with `AssetDatabase.TryGet` through its per-run cache, and `MaterialData` comes from the component. Code-created materials reach sprites through packets (`Sprite2D.Material`).
