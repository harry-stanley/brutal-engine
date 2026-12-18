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

## 5. Debug shapes

```csharp
namespace BrutalEngine.Rendering2D.Shapes;

public sealed record ShapeRenderer2DOptions
{
    public required Renderer2D Renderer { get; init; }       // its device and owner thread; not owned
    public INativeAllocator? Allocator { get; init; }        // null: the renderer's; not owned
    public int InitialCapacity { get; init; } = 256;         // shapes, 1..MaxShapes
    public int MaxShapes { get; init; } = 65_536;            // 1..1,048,576
}

public sealed class ShapeRenderer2D : IRenderHook2D, IDisposable    // owner thread
{
    public static Result<ShapeRenderer2D> Create(ShapeRenderer2DOptions options);
    public int Count { get; }
    public ShapeRenderer2DStatistics Statistics { get; }
    public void Clear();
    public void Line(Vector2 from, Vector2 to, in ShapeStyle2D style);
    public void Rect(in Rect2D rect, in ShapeStyle2D style);
    public void RoundedRect(in ShapeRect2D rect, in ShapeStyle2D style);
    public void Circle(Vector2 center, float radius, in ShapeStyle2D style);
    public void Polygon(ReadOnlySpan<Vector2> points, in ShapeStyle2D style);    // 3..64 points; Filled: convex
    public void Polyline(ReadOnlySpan<Vector2> points, in ShapeStyle2D style);   // 2..64 points; outlined segments
    public void Grid(in ShapeGrid2D grid, in ShapeStyle2D style);                // lines across each view's bounds
    public int Pick(in ShapePick2D query, Span<ShapeHit2D> hits);                  // topmost first; returns the matches
    public void Record(in RenderHookContext2D context);
    public void Dispose();
}

public readonly record struct ShapeStyle2D
{
    public uint Color { get; init; }                          // 0xRRGGBBAA, sRGB, straight alpha
    public ShapeFill Fill { get; init; }
    public float Thickness { get; init; }                     // lines and outlines; 0 is read as 1
    public ShapeUnits Units { get; init; }                    // what Thickness and Feather measure
    public ShapeSpace Space { get; init; }                    // what positions and sizes measure
    public LineCap Cap { get; init; }
    public float Feather { get; init; }                       // extra edge softness, >= 0, in Units: soft shadows
    public ulong PickId { get; init; }                        // 0: not pickable
}

public readonly record struct ShapeRect2D(Rect2D Rect, float Rotation, float CornerRadius);   // radians, clockwise; >= 0
public readonly record struct ShapeGrid2D(Vector2 Origin, Vector2 Spacing, int MaxLines);    // world units; MaxLines per axis 1..1,024
public readonly record struct ShapeHit2D(ulong PickId, int Index);                           // Index: the shape's add order
public readonly record struct ShapePick2D(CameraView2D View, Vector2 Pixel, float Tolerance);   // the pass's view and pixel; pixels >= 0

public readonly record struct ShapeRenderer2DStatistics
{
    public int Shapes { get; init; }
    public int Instances { get; init; }                       // written by the last Record, over its views
    public int PolygonVertices { get; init; }
}

public enum ShapeFill { Outline = 0, Filled }
public enum ShapeUnits { Pixels = 0, World }
public enum ShapeSpace { World = 0, Pixels }
public enum LineCap { Butt = 0, Round }
```

- **Immediate mode over a hook.** A game or tool calls `Clear` and then adds shapes each frame (or keeps them for many frames); the renderer draws them where it is registered as a render hook ([2D renderer note, section 9](rendering2d.md#the-render-pass-extension-point)): `AfterLayer` of a layer draws them over that layer's sprites and under the next layer's, `AfterLayers` over every layer, `Overlay` in the final target at full resolution, after the pixel-perfect upscale. **Which views:** every view whose `Hooks` hold it, so the editor's gizmo shapes appear only in its Scene view. Shapes added are stored in unmanaged memory from the allocator (positions in their own space), growing by doubling up to `MaxShapes`, past which an add throws `InvalidOperationException` naming the option; polygon points go into a second store of up to 65,536 points, with the same rule. Invalid input (non-finite values, a negative radius, thickness or feather, a point count out of range, a filled polygon that isn't convex) throws `ArgumentException` naming the argument.
- **Spaces and units.** `ShapeSpace.World` positions are world units, drawn through the pass's view; `ShapeSpace.Pixels` positions are the pass's pixels with a top-left origin (the final target's at `Overlay`; the virtual target's at the other points in pixel-perfect views, as the hook context's `View` describes). `ShapeUnits.Pixels` thicknesses stay the same number of pixels at every zoom (gizmos, selection outlines, grid lines); `ShapeUnits.World` thicknesses scale with the view. At `Record` each shape is transformed into the pass's pixels by `View.WorldToPixels` (a world thickness times that matrix's scale, which the 2D renderer note's camera modes keep uniform), so the GPU works in pixels only, and the vertex stage maps pixels to clip space with the push constant `PixelsToWorld × WorldToClip`. Crisp one-pixel lines lie on pixel centres (`x + 0.5`); `Grid` places its lines that way.
- **Anti-aliasing: analytic coverage in the fragment shader.** Each shape is one instance drawn as a quad enclosing it plus 1 pixel (and its feather); the fragment computes the signed distance `s` in pixels from the pixel centre to the shape's edge, and coverage `saturate(0.5 - s / max(1, f))` with `f` the feather in pixels, so every edge has one pixel of anti-aliasing at any zoom, without multisampling or a geometry fringe. Distances: a line is a box (`Butt`) or a capsule (`Round`) around its segment, half the thickness wide; a rectangle is a rounded box (corner radius 0 for `Rect`); a circle is its radius; a filled convex polygon is the largest signed distance to its edge lines (exact inside and along edges; at outside corners slightly sharper than true); an outline is `|s| - thickness / 2`. Polylines and polygon outlines are separate segments, so translucent outlines overlap at their joints (round caps make joints look continuous); joins are a later addition.
- **The instance**, 48 bytes at instance rate, written into a transient allocation at `Record`, the colour as the 2D renderer note writes it:

| Offset | Format | Location | Content |
|-------:|--------|---------:|---------|
| 0 | `Float32x4` | 0 | line: both end points; rectangle: centre and half size; circle: centre, radius, 0; polygon: its bounding box, min then max |
| 16 | `Float32x4` | 1 | rectangle: cosine and sine of the rotation, corner radius, 0; otherwise 0 |
| 32 | `Float32x2` | 2 | half the thickness in pixels (0 for filled shapes), feather in pixels |
| 40 | `Uint32` | 3 | bits 0-3 the kind (0 line, 1 rectangle, 2 circle, 3 polygon), bit 4 round caps, bits 8-15 the polygon's point count, bits 16-31 its first point |
| 44 | `Unorm8x4` | 4 | `Color`, read in memory order as (A, B, G, R) |

  Polygon points are `float2` pixels in a second transient allocation (`TransientUsage.Storage`), bound as a `ReadOnlyStorageBuffer` at group 0, binding 0, in a frame bind group. The pipeline layout is that group and 32 bytes of push constants for `Vertex` (the 24-byte matrix and 8 reserved bytes).
- **`Record`** (called by the renderer inside the pass) skips everything when `Count` is 0; otherwise it transforms and writes the instances of the shapes whose pixel bounds touch the pass's area (`Grid` adds its lines here, below), allocates the two transient blocks, opens a debug group through the context (counted, as the hook contract requires), sets its pipeline for `TargetFormat`, its frame group, vertex buffer and push constants, issues one `Draw(new DrawArguments(6, n, 0, 0))`, and closes the group. Instances keep add order, so later shapes draw over earlier ones. A failed transient allocation (`OutOfMemory`, or `Unavailable` on a lost device) draws nothing this frame and is counted; the renderer sets its own state again after the hook.
- **Cost in Release builds.** The same code runs in every build: nothing is compiled out, because shapes serve tools and games, not only debugging. Unused, the renderer costs nothing per frame; used, each shape costs one 48-byte instance per view it is drawn in, the CPU transform, and its covered pixels, in one draw call per hook point. A game that wants debug drawing gone from Release wraps its own calls in `#if DEBUG`.

### Gizmos, selection and grids

What the editor draws in its Scene view's `Overlay` hook ([ADR-0020](../adr/0020-editor-before-1-0.md)); the editor's gizmo behaviour (dragging, snapping, undo) is its own (M4):

- **Gizmo shapes** are built from the primitives in `Pixels` units: a move handle is a `Line` with `Round` caps and a filled triangle `Polygon` for its arrowhead, a rotate handle a `Circle` outline, a scale handle a filled `Rect`, each with its own `PickId`.
- **Selection outlines** are `Polygon` outlines through the four corners of the selected sprite's transformed quad, `Pixels` units, so they stay one or two pixels thick at any zoom.
- **Grid lines** are `Grid`: lines every `Spacing` world units through `Origin`, across the view's `VisibleBounds`; when an axis would have more than `MaxLines` lines, the spacing doubles until it doesn't, so the grid stays readable when zoomed out and its cost stays bounded.
- **Picking a gizmo handle.** `Pick` takes the same `CameraView2D` the Scene view's `Overlay` hook draws with (`Camera2D.ComputeView` for that view) and a pixel in that target (`ShapePick2D`), measures each pickable shape's pixel distance with the shader's distance functions, and writes the hits within `Tolerance` pixels (a filled shape counts from its edge outward, an outline from either side of its stroke) topmost first, that is in reverse add order, returning how many matched. It runs on the CPU, needs no readback and allocates nothing. The editor tries gizmos first, then the 2D renderer's sprite `Pick`.

## 6. Text drawing

```csharp
namespace BrutalEngine.Rendering2D.Text;

public sealed record TextRenderer2DOptions
{
    public required Renderer2D Renderer { get; init; }       // not owned
    public required MaterialSet2D Materials { get; init; }   // not owned; the renderer's set
    public required TextSystem Text { get; init; }           // not owned; outlives this renderer
    public SpriteIconSource2D? Icons { get; init; }          // resolves inline icons; null: icons draw nothing
    public int MaxGlyphsPerCall { get; init; } = 4096;       // the resolve scratch, 1..65,536: longer text resolves in chunks
}

public sealed class TextRenderer2D : IDisposable              // owner thread: the renderer's and the TextSystem's
{
    public static Result<TextRenderer2D> Create(TextRenderer2DOptions options);
    public TextSystem Text { get; }
    public TextRenderer2DStatistics Statistics { get; }
    public void AddText(FramePacket2D packet, TextLayout layout, in TextDraw2D draw);
    public void AddSelection(FramePacket2D packet, ReadOnlySpan<TextRect> rects, in TextDraw2D draw);   // from GetSelectionRects
    public void AddCaret(FramePacket2D packet, CaretPosition caret, in TextDraw2D draw);                // from GetCaret
    public Result Upload();                                    // once per frame, after the frame's Add calls, before Record
    public void Dispose();
}

public readonly record struct TextDraw2D
{
    public Matrix3x2 Transform { get; init; }                 // layout space (content units, y-down) to world
    public RenderLayer Layer { get; init; }
    public short Order { get; init; }
    public uint Color { get; init; }                          // multiplies every glyph's colour; 0 is read as white
    public MaterialHandle Material { get; init; }             // default: the set's BitmapText or SdfText by the glyphs' mode
    public ulong PickId { get; init; }
}

public readonly record struct TextRenderer2DStatistics
{
    public int Glyphs { get; init; }                          // entries added since the last Upload, shadows included
    public int Icons { get; init; }
    public int UnresolvedIcons { get; init; }
    public int PageTextures { get; init; }                    // live mirror textures
    public long UploadBytes { get; init; }                    // written by the last Upload
    public bool LoadTimeWork { get; init; }                   // a page texture was made since the last Upload: non-steady
}

public sealed class SpriteIconSource2D : IInlineIconSource    // one thread at a time
{
    public SpriteIconSource2D(AssetDatabase assets);          // not owned
    public int Count { get; }
    public void Add(in SpriteIcon2D icon);                    // load time; allocates; ArgumentException for a bad or duplicate name
    public bool TryGetIcon(ReadOnlySpan<char> name, out InlineIcon icon);   // Text calls it during Layout
    public bool TryGetSprite(uint id, out SpriteAtlas? atlas, out int region);   // false while the atlas or region doesn't resolve
}

public readonly record struct SpriteIcon2D
{
    public string Name { get; init; }                         // Text's icon name rule: 1..64 of [A-Za-z0-9_.-]
    public AssetRef<SpriteAtlas> Atlas { get; init; }
    public SpriteRegionKey Region { get; init; }
    public float AspectRatio { get; init; }                   // width / height, > 0; 0 is read as 1
}
```

**One frame of text** (owner thread, inside the frame the Runtime opens before `Extract`, `docs/design/runtime.md:326-327`): `TextSystem.BeginFrame` in the module's `BeginFrame` (the text note's section 10); layout and `AddText` (and `AddSelection`, `AddCaret`) in `Extract`, where the packets are filled; `Upload` in `Prepare`; `Renderer2D.Record` in `Record`. `AddText` appends packet entries and never touches pages' texels, `Upload` writes them, and the renderer draws: so every page a frame draws is uploaded before its passes.

- **`AddText`** walks `layout.Glyphs` in chunks of at most `MaxGlyphsPerCall`, resolving each chunk with its mode's atlas (`TextSystem.BitmapAtlas` or `SdfAtlas`, `GlyphAtlas.Resolve`, into scratch sized at `Create`); every glyph a frame resolved stays resident until the next `BeginFrame` (the text note, section 5), so chunks never evict each other's pages. Each resident glyph becomes one `Sprite2D`: `Transform` the draw's (snapped, below), `Quad` the text note's glyph quad in layout units (`Origin + (BearingX, -BearingY) × Scale`, size `Region × Scale`, section 6 there), `Uv` its region over `PageSize`, `Texture` the page mirror's view, `Color` the glyph's `TextColor` times `draw.Color` per channel (`(a × b + 127) / 255`), `Material` the draw's (or the default for the mode; a built-in text material of the other mode is `ArgumentException`), `MaterialData` the word of section 2, and the draw's layer, order and pick id. Non-resident glyphs (missing, overflowed) draw nothing; underlines (`layout.Underlines`) are `WhiteTexture` quads in their colour with the built-in sprite material.
- **Shadows.** When the material's shadow colour has alpha above 0, `AddText` first appends every glyph's shadow instance (bit 16 set, the quad offset by `ShadowOffset`: em units times the glyph's size for SDF, content units for bitmap), then the faces, so in packet order every shadow precedes every face. Within one layer and order, the 2D renderer's key keeps packet order for equal slots, so in `Submission` and `YSort` layers and for text on one atlas page shadows never cover faces; in a `Batched` layer, text spread over two pages sorts by page, and a shadow on one page can cover a neighbouring face on another. Text with shadows therefore belongs in a `Submission` layer (UI) or on one page (a cooked font's baked sizes).
- **Per-glyph rich text.** Colours come from each glyph's `Color` (the rich-text spans), sizes from each glyph's `Scale` and raster size, so a mixed-size line draws in one material with one word per glyph.
- **`AddSelection` and `AddCaret`** give the UI core its highlights: `AddSelection` draws the rectangles the caller got from `TextLayout.GetSelectionRects` into its own span, as `WhiteTexture` quads in `draw.Color`; `AddCaret` draws a caret from `TextLayout.GetCaret` as a quad one content unit wide at the caret's top and height (the text note's caret and selection queries, section 6). Both go through `draw.Transform` like the text, so they line up with it.
- **Sorting with sprites.** Glyph entries are packet entries: they sort by the draw's `Layer` and `Order` against sprites, group by material and page in `Batched` layers, and are culled per view like sprites (section 7).

### The glyph-page mirror

The text note's mirror contract, implemented as written ([text note, section 5](text.md#5-dynamic-atlases), `docs/design/text.md:323`): one mirror per atlas, one `R8Unorm` texture (`Sampled | CopyDestination`, the page size, one mip) per page slot in use, made the first time `AddText` uses the page (load-time work: `LoadTimeWork`). **`Upload`** then, for each slot of both atlases: a slot no longer in use has its texture destroyed; a slot in use whose texture is new, or that was out of use since its last upload, or whose `Version` the mirror hasn't seen since a device recreation, is written whole; otherwise `TryTakeDirtyRegion` gives the region to write. Each write is one `WriteTexture` of that region straight from `AtlasPage.Texels` (row pitch `PageSize`), which copies into the upload ring at once ([graphics note, section 6](graphics.md#6-uploads-transient-data-and-readback)), so the `Texels` span is read immediately, as the contract asks. An evicted page needs no rule of its own: Text resets it, marks the whole page dirty and raises its `Version` (the text note, section 5), so the next `Upload` writes it whole through the dirty region, and glyphs drawn from it later are resolved again by `AddText` first. Pinned pages of cooked fonts, which arrive inside the `FONT` payload (the text note, section 9), are slots like any other: written whole when their font loads and destroyed when it is disposed. A failed write (`OutOfMemory`, `Unavailable`) is returned; the page keeps its old texels and is written whole at the next `Upload`. This renderer is the atlas's only consumer of dirty regions; a second `TextRenderer2D` over the same `TextSystem` on another device would take regions from the first, so `Create` refuses one when the system already has a mirror (`InvalidOperationException`).

### Exact pixels (the camera rule)

The text note leaves this rule to Rendering2D ([text note, section 6](text.md#6-layout), `docs/design/text.md:397`). **Bitmap text draws each texel on one pixel** when all of these hold:

1. The layout's `RasterScale` equals the pass's pixels per world unit: `Zoom` in a `Screen` view (so `Zoom = DisplayScale` and `RasterScale = DisplayScale` for UI), or `PixelsPerUnit × Zoom` virtual pixels in a `PixelPerfect` view.
2. The camera has no rotation and `draw.Transform` is a translation.
3. That translation lands on whole pixels: `AddText` rounds a translation-only bitmap draw to the grid of `1 / RasterScale` world units (`round(t × r) / r`, halves away from zero, `r = 1 / Scale`); a `PixelPerfect` view also snaps each entry's translation (the 2D renderer note, section 2); in a `Screen` view the camera's `Position × Zoom` must be whole, which `Camera2D.Default` is.
4. The material samples with nearest filtering, which the bitmap text material always does.

Glyph origins are already whole pixels in bitmap mode (the text note, section 6), so the quads land on the pixel grid. Under HD camera modes or rotation, bitmap text is resampled and isn't exact; SDF text is the mode for those.

### Inline icons

`SpriteIconSource2D` is Rendering2D's `IInlineIconSource` (the text note, section 7). `Add` registers a name with an atlas reference, a region key and an aspect ratio; ids are 1-based indices in add order. The names are kept sorted, so `TryGetIcon` is a binary search with an ordinal comparison that allocates nothing and gives the same answer for the same name whenever it is called, as the text note requires; its `AspectRatio` comes from the registration, not the atlas, so layout doesn't depend on loading. Icon ids are only meaningful to the source that issued them, so a layout drawn with `AddText` is laid out with the renderer's source as its `TextLayoutOptions.Icons`. At `AddText`, an icon glyph (the U+FFFC's glyph, flagged `GlyphFlags.Icon`) has its id go through `TryGetSprite` (`AssetDatabase.TryGet` of the atlas, then `TryFindRegion`), and the icon becomes a sprite of that region stretched to the glyph's box (`Origin.X`, `Origin.Y - IconSize.Y`, `IconSize`) with the built-in sprite material, coloured by `draw.Color` alone (icons keep their own colours). An icon that doesn't resolve is counted in `UnresolvedIcons`; in development builds (`AssetDatabase.IsDevelopmentMode`) it draws the renderer's `PlaceholderTexture` over its box, as an unresolved sprite does, and in release builds nothing. `Add` while a layout runs on another thread is a data race: icons are registered at load time.
