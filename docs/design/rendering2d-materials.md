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
    public AssetDatabase? Assets { get; init; }               // resolves asset textures (section 3); not owned
}

public sealed class MaterialSet2D : IDisposable              // owner thread: the renderer's
{
    public static Result<MaterialSet2D> Create(MaterialSet2DOptions options);
    public Renderer2D Renderer { get; }
    public Material BitmapText { get; }                      // the default bitmap text material
    public Material SdfText { get; }                         // the default SDF text material
    public MaterialSet2DStatistics Statistics { get; }
    public Result<Shader2D> CreateShader(ReadOnlySpan<byte> payload, string name);   // a cooked SHDR payload; 1..64 characters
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
    public int ResetTextureViews { get; init; }              // raw views reset to the default by device recoveries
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
    public void SetTexture(int index, TextureViewHandle view);   // a raw view the caller owns; clears the slot's Id
    public void SetTexture(int index, AssetId texture);          // an asset texture (TXTR) via Assets; clears its View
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
    public AssetId Id { get; init; }                         // an asset texture, resolved when group 1 is built
    public TextureViewHandle View { get; init; }             // a raw view; neither set: the renderer's WhiteTexture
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

- **`MaterialHandle`** (the 2D renderer note's 4-byte value) is filled in here: bits 0-15 are a slot index in the set's table and bits 16-31 the slot's generation, through an internal constructor. Index 0 is the built-in sprite material, so `default` keeps meaning it with or without a set. A slot's generation starts at 1 and grows by one each time the slot is freed; a slot freed at generation 65,535 is retired, never reused, so a generation never wraps and a handle of a disposed or replaced material is always **stale**: `TryGet` returns false and `Renderer2D.Prepare` throws `StaleHandleException` naming the packet and entry (section 7). `MaxMaterials` live materials fit; one more is `InvalidOperationException` naming the option, as the 2D renderer note treats its capacities. Retiring costs one of the 65,535 slots per 65,535 frees of it: a game making and disposing one material every frame at 60 fps retires a slot about every 18 minutes, and runs out of slots only after about two years of that (the same `InvalidOperationException`, naming the table).
- **One set per renderer.** `Create` attaches the set to the renderer through an internal link (one assembly): `Prepare` and `Record` find materials through it. A second set for the same renderer is `InvalidOperationException` as long as the first isn't disposed; after that another can be created. A non-default handle reaching a renderer with no set is stale. The set must be disposed before its renderer; disposing the renderer first disposes the set, then the renderer, and logs one `Warning` last. A disposed set throws `ObjectDisposedException` from every member but `Dispose`, which does nothing. `Create` checks the options (`ArgumentNullException`, `ArgumentOutOfRangeException` naming the option), creates the built-in materials' objects (section 2) and registers as a device owner (section 8). Its expected failures are the device's (`Unsupported`, `OutOfMemory`, `Unavailable`), all or nothing.
- **Who owns what.** Materials and shaders made by `CreateMaterial`, `CreateInstance` and `CreateShader` belong to the caller, who disposes them (the set disposes leftovers). Materials and shaders loaded as assets (section 4) belong to the asset database: their `Dispose` throws `InvalidOperationException`, and the loader releases them. `CreateInstance` is how a game changes a parameter for one sprite without changing every user of a shared asset material.
- **Which mistake counts first.** The options of a material are checked as a whole before anything is made, and the first mistake throws, naming the option and in a list the entry's index. The order: null members (`ArgumentNullException`); the name, which is 1 to 64 characters and none of them a control character; an undefined kind, blend or filter (`ArgumentOutOfRangeException`); for `Custom` a shader that is there, isn't disposed (`ObjectDisposedException`; one of another thread throws its own `WrongThreadException`) and was made by this set, then the entry point's length, and for a text kind that it has no shader, no entry point and no textures; the parameters; the textures. In a list the number of entries comes first, then each entry with all of its rules before the next one: a parameter's own rules, a repeated name, for a text kind its table; a texture's missing name, a repeated one, a `Path`, an `Id` with a `View`, an `Id` without `Assets`. Everything without an exception named here is `ArgumentException`. The lists are read once and copied, after the null members and before the other checks. `MaxMaterials` counts last of these. After them come the errors that `CreateMaterial` returns: a lost device (`Unavailable`), a text kind (`Unsupported`, until the built-in text materials exist), the first broken rule of section 3 (`InvalidData`), and the device's own.
- **A disposed material** still answers `Handle`, `Name` and `IsDisposed`, and `Dispose` does nothing; every other member throws `ObjectDisposedException`. Its handle is stale at once. The set disposes the materials left in it the newest first.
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

**From reflection to layouts.** A material is created from a `Shader2D` (the `SHDR` payload's reflection tables) and checked against these rules, in this order; the first broken one fails with `InvalidData` naming the shader, the entry point, binding or texture, and the rule:

1. The named entry point exists and its stage is `Fragment`. Other entry points in the payload are ignored.
2. Set 0 declares at most binding 0 as `SampledTexture` and binding 1 as `Sampler`, each with `Count` 1: the renderer's group. Nothing else may be in set 0.
3. Set 1 declares at most: binding 0 `UniformBuffer` (the parameter block), bindings 1-4 `SampledTexture`, binding 5 `Sampler`, each with `Count` 1. No binding is in a set above 1.
4. `PushConstantSize` is 0: a custom fragment reads per-draw values from its varyings and parameters, not from the renderer's push constants.
5. A material with parameters has set 1, binding 0; one with a texture entry names a set-1 texture binding (by its reflected name, ordinal), each binding at most once.

In rules 2 and 3 the bindings are checked in ascending order, and of each its place counts first, then its type, then its `Count`. In rule 5 the parameters come before the textures, which are checked in the order of the options. The tables describe the whole payload, so a binding or a push constant that only another entry point uses can break a rule too.

The material's **group-1 layout** is exactly the reflected set-1 bindings, each visible to `Fragment`; its **pipeline layout** is `[the renderer's group-0 layout, that layout]` with the renderer's 64-byte range for `Vertex | Fragment`, so the renderer's frame groups and push constants fit it as they fit the sprite pipeline. The material owns, from creation: the group-1 layout, a 256-byte `Uniform | CopyDestination` buffer when binding 0 is declared, and a sampler (`Filter`, clamp to edge) when binding 5 is declared. A shader without set 1 gets an empty layout. Its persistent group-1 bind group is not made at creation:

- **Made at first use.** The first `Record` that draws the material makes it (`CreateBindGroup`, load-time work: it allocates and sets the renderer's `LoadTimeWork`). Each texture binding gets, in order: its entry's asset texture (`Id`), resolved with `AssetDatabase.TryGet` through the set's `Assets` (no reference taken: the database keeps a material asset's textures loaded as its dependencies, and a game keeps its own code-made material's textures loaded) to that `TextureAsset`'s `View`; else the entry's raw `View`; else, and for an asset texture that doesn't resolve (not loaded, failed), the renderer's **current** `WhiteTexture`.
- **Rebuilt when an input it bound changes**, checked by each `Record` that draws the material: an asset texture that resolves to a different `TextureAsset` object, or resolves now and didn't before, or no longer resolves (a hot swap and a device recreation each install a new object and raise `GetVersion`, [asset database note, section 7](assets.md#7-development-mode) and [section 9](assets.md#9-gpu-resources-and-audio), so comparing the object sees every version without holding a handle); a `SetTexture` call; and a device recovery (section 8). The old group is destroyed, which Graphics defers until the GPU is done with it. In steady frames no input changes, so nothing is rebuilt and nothing allocates: the check is one `TryGet` per asset texture.
- **`SetTexture` only stores the input** and marks the group for a rebuild: it makes no device call, so it may run at any time, inside device recovery included. Each overload replaces the slot's other input (a view clears the slot's `Id`, an id clears its `View`), so a slot holds at most one; a `default` view or a none id leaves the slot with neither, which binds the renderer's `WhiteTexture`. An `Id` (from `SetTexture(int, AssetId)` or an option entry) on a set without `Assets` is `ArgumentException` naming `Assets`; an entry with both `Id` and `View` is `ArgumentException` naming the entry.
- **A raw view is the caller's.** It must stay alive while the material uses it. A `TextureAsset.View` doesn't qualify: the database destroys it when that texture hot-reloads or unloads (`Replaced`, [asset database note, section 7](assets.md#7-development-mode)), so asset textures are set by id (`SetTexture(int, AssetId)` or an entry's `Id`), never by their view. Building with a stale view, or binding a group whose view was destroyed, throws `StaleHandleException` ([graphics note, section 1](graphics.md#1-object-model-handles-ownership-and-destruction), "Dependent objects"). It leaves `Record` the way a hook's exception does ([2D renderer note, the render-pass extension point](rendering2d.md#the-render-pass-extension-point)): material batches are recorded inside the same `try`/`finally`, which pops the debug groups still open and ends the pass, so a host that survives the exception can still submit the frame.

So no texture is bound while the database or the set recreates objects inside `Recover`, whatever order their owners run in.

**A shader can be disposed before its materials.** No new material can use it then (`ObjectDisposedException`). Those that use it already stay as they are, and its modules are destroyed with the last of them.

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

The loader checks, in order, and fails with `InvalidData` naming the field: the length at least 32; version; kind, blend and filter values; both counts; reserved bytes; the shader id against the kind; the entry point's length against the kind; the exact total `32 + 32P + 24T + S`, and after it the entry point inside the strings; the entry point's characters (ASCII letters, digits and underscores, not starting with a digit); each parameter's name (inside the strings, valid UTF-8, the name rule, unique), type, reserved field, values (finite; the components the type doesn't use 0; `Int` whole; each used component inside `Min..Max`; `Min <= Max`; colours in 0..1 with `Min` 0 and `Max` 1), and a built-in kind's names and types; each texture's name (as for parameters), reserved bytes and id (non-zero, unique, listed in `context.Dependencies`); and the shader id listed in `context.Dependencies`.

**A name only has to lie inside the strings.** Bytes that no name uses are allowed and aren't checked, and names may share theirs, a parameter's with a texture's too: the loader finds each name by its offset and length, so neither can mislead it. `Write` does neither: it puts the entry point, the parameters' names and the textures' names into the strings in the order of the tables, without gaps, so the bytes are a function of the content alone.

**-0** in a component that the parameter's type doesn't use counts as 0: `Write` writes 0 for it, and the loader reads 0. Anywhere else -0 is kept.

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
- **`MaterialLoader`** reads the `MATL` payload, takes the shader with `context.GetDependency<Shader2D>(id)`, and calls `CreateMaterial` with each texture as an entry with its `Id`, which group 1 resolves at first use (section 3); its constructor throws `ArgumentException` when the set has no `Assets`. That `Assets` must be the database the loader is registered with: a documented precondition, not checked, because the loader isn't told which database registers it. **A missing dependency** never reaches `Load`: a dependency that fails fails the material with the dependency's error kind ([asset database note, section 11](assets.md#11-failure-modes)), and the cooker reports an unresolvable path as `BEC2802`; a sprite whose material is `Failed` draws with the built-in sprite material and is counted as unresolved (the 2D renderer note, section 7).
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

**One frame of text** (owner thread, inside the frame the Runtime opens before `Extract`, `docs/design/runtime.md:341-342`): `TextSystem.BeginFrame` in the module's `BeginFrame` (the text note's section 10); layout and `AddText` (and `AddSelection`, `AddCaret`) in `Extract`, where the packets are filled; `Upload` in `Prepare`; `Renderer2D.Record` in `Record`. `AddText` appends packet entries and never touches pages' texels, `Upload` writes them, and the renderer draws: so every page a frame draws is uploaded before its passes.

- **`AddText`** walks `layout.Glyphs` in chunks of at most `MaxGlyphsPerCall`, resolving each chunk with its mode's atlas (`TextSystem.BitmapAtlas` or `SdfAtlas`, `GlyphAtlas.Resolve`, into scratch sized at `Create`); every glyph a frame resolved stays resident until the next `BeginFrame` (the text note, section 5), so chunks never evict each other's pages. Each resident glyph becomes one `Sprite2D`: `Transform` the draw's (snapped, below), `Quad` the text note's glyph quad in layout units (`Origin + (BearingX, -BearingY) × Scale`, size `Region × Scale`, section 6 there), `Uv` its region over `PageSize`, `Texture` the page mirror's view, `Color` the glyph's `TextColor` times `draw.Color` per channel (`(a × b + 127) / 255`), `Material` the draw's (or the default for the mode; a built-in text material of the other mode is `ArgumentException`), `MaterialData` the word of section 2, and the draw's layer, order and pick id. Non-resident glyphs (missing, overflowed) draw nothing; underlines (`layout.Underlines`) are `WhiteTexture` quads in their colour with the built-in sprite material.
- **Shadows.** When the material's shadow colour has alpha above 0, `AddText` first appends every glyph's shadow instance (bit 16 set, the quad offset by `ShadowOffset`: em units times the glyph's size for SDF, content units for bitmap), then the faces, so in packet order every shadow precedes every face. Within one layer and order, the 2D renderer's key keeps packet order for equal slots, so in `Submission` and `YSort` layers and for text on one atlas page shadows never cover faces; in a `Batched` layer, text spread over two pages sorts by page, and a shadow on one page can cover a neighbouring face on another. Text with shadows therefore belongs in a `Submission` layer (UI) or on one page (a cooked font's baked sizes).
- **Per-glyph rich text.** Colours come from each glyph's `Color` (the rich-text spans), sizes from each glyph's `Scale` and raster size, so a mixed-size line draws in one material with one word per glyph.
- **`AddSelection` and `AddCaret`** give the UI core its highlights: `AddSelection` draws the rectangles the caller got from `TextLayout.GetSelectionRects` into its own span, as `WhiteTexture` quads in `draw.Color`; `AddCaret` draws a caret from `TextLayout.GetCaret` as a quad one content unit wide at the caret's top and height (the text note's caret and selection queries, section 6). Both go through `draw.Transform` like the text, so they line up with it.
- **Sorting with sprites.** Glyph entries are packet entries: they sort by the draw's `Layer` and `Order` against sprites, group by material and page in `Batched` layers, and are culled per view like sprites (section 7).

### The glyph-page mirror

The text note's mirror contract, implemented as written ([text note, section 5](text.md#5-dynamic-atlases), `docs/design/text.md:323`): one mirror per atlas, one `R8Unorm` texture (`Sampled | CopyDestination`, the page size, one mip) per page slot in use, made the first time `AddText` uses the page (load-time work: `LoadTimeWork`). **`Upload`** then, for each slot of both atlases: a slot no longer in use has its texture destroyed; a slot in use whose texture is new, or that was out of use since its last upload, or whose `Version` the mirror hasn't seen since a device recreation, is written whole, and its dirty region is taken with `TryTakeDirtyRegion` and discarded, so the next `Upload` doesn't write it again; otherwise `TryTakeDirtyRegion` gives the region to write. Each write is one `WriteTexture` of that region straight from `AtlasPage.Texels` (row pitch `PageSize`), which copies into the upload ring at once ([graphics note, section 6](graphics.md#6-uploads-transient-data-and-readback)), so the `Texels` span is read immediately, as the contract asks. An evicted page needs no rule of its own: Text resets it, marks the whole page dirty and raises its `Version` (the text note, section 5), so the next `Upload` writes it whole through the dirty region, and glyphs drawn from it later are resolved again by `AddText` first. Pinned pages of cooked fonts, which arrive inside the `FONT` payload (the text note, section 9), are slots like any other: written whole when their font loads and destroyed when it is disposed. A failed write (`OutOfMemory`, `Unavailable`) is returned; the page keeps its old texels and is written whole at the next `Upload`. This renderer is the atlas's only consumer of dirty regions; a second `TextRenderer2D` over the same `TextSystem` on another device would take regions from the first, so `Create` refuses one when the system already has a mirror (`InvalidOperationException`).

### Exact pixels (the camera rule)

The text note leaves this rule to Rendering2D ([text note, section 6](text.md#6-layout), `docs/design/text.md:397`). **Bitmap text draws each texel on one pixel** when all of these hold:

1. The layout's `RasterScale` equals the pass's pixels per world unit: `Zoom` in a `Screen` view (so `Zoom = DisplayScale` and `RasterScale = DisplayScale` for UI), or `PixelsPerUnit × Zoom` virtual pixels in a `PixelPerfect` view.
2. The camera has no rotation and `draw.Transform` is a translation.
3. That translation lands on whole pixels: `AddText` rounds a translation-only bitmap draw to the grid of `1 / RasterScale` world units (`round(t × r) / r`, halves away from zero, `r = 1 / Scale`); a `PixelPerfect` view also snaps each entry's translation (the 2D renderer note, section 2); in a `Screen` view the camera's `Position × Zoom` must be whole, which `Camera2D.Default` is.
4. The material samples with nearest filtering, which the bitmap text material always does.

Glyph origins are already whole pixels in bitmap mode (the text note, section 6), so the quads land on the pixel grid. Under HD camera modes or rotation, bitmap text is resampled and isn't exact; SDF text is the mode for those.

### Inline icons

`SpriteIconSource2D` is Rendering2D's `IInlineIconSource` (the text note, section 7). `Add` registers a name with an atlas reference, a region key and an aspect ratio; ids are 1-based indices in add order. The names are kept sorted, so `TryGetIcon` is a binary search with an ordinal comparison that allocates nothing and gives the same answer for the same name whenever it is called, as the text note requires; its `AspectRatio` comes from the registration, not the atlas, so layout doesn't depend on loading. Icon ids are only meaningful to the source that issued them, so a layout drawn with `AddText` is laid out with the renderer's source as its `TextLayoutOptions.Icons`. At `AddText`, an icon glyph (the U+FFFC's glyph, flagged `GlyphFlags.Icon`) has its id go through `TryGetSprite` (`AssetDatabase.TryGet` of the atlas, then `TryFindRegion`), and the icon becomes a sprite of that region stretched to the glyph's box (`Origin.X`, `Origin.Y - IconSize.Y`, `IconSize`) with the built-in sprite material, coloured by `draw.Color` alone (icons keep their own colours). An icon that doesn't resolve is counted in `UnresolvedIcons`; in development builds (`AssetDatabase.IsDevelopmentMode`) it draws the renderer's `PlaceholderTexture` over its box, as an unresolved sprite does, and in release builds nothing. `Add` while a layout runs on another thread is a data race: icons are registered at load time.

## 7. Batching and sort keys

- **Slots.** A material entry fills the 2D renderer note's key like any sprite ([its section 3](rendering2d.md#3-sprites-and-sort-keys)): bits 41-26 the per-frame material slot of its `MaterialHandle`, bits 25-10 the texture slot of its view (a glyph page's mirror view, a sprite page), in `Batched` layers; the layer, order and `YSort` bits as for sprites. `MaterialData` is per instance and never breaks a batch, so a mixed-size, multi-colour paragraph on one page is one batch. Nothing here uses the 10 reserved bits.
- **What breaks a batch** is unchanged: a change of texture view, material or draw kind, the view, and a hook. Shapes never enter batches: they draw at hook points, which the 2D renderer note already counts as batch breaks.
- **Recording a material batch.** `Record` resolves the handle through the set (a stale one was refused by `Prepare`, which throws `StaleHandleException` naming the packet and entry before any device call), sets the material's pipeline for the pass's format (made on first use, section 3), and, because its pipeline layout differs from the sprite pipeline's, which makes the device forget bound groups (`docs/design/graphics.md:685`), sets group 0 (the texture's frame group), group 1 (the material's group) and the 64 push-constant bytes again before the draw. Consecutive batches of one material set only group 0 when the texture changes. Dirty parameter blocks are written once, before the view's pass, with `WriteBuffer`, which is visible to the frame's passes (`docs/design/graphics.md:462`).
- **Retained batches** draw with their draw's material the same way; their instances' `MaterialData` reaches the material per instance, which is how a tilemap's animated tiles can use a material word (the 2D renderer note, section 8).

## 8. GPU resources and device loss

| Owner | Objects | Made | Recreated after loss by |
|-------|---------|------|-------------------------|
| `MaterialSet2D` | `material2d`'s three modules; the text materials' group-1 layout, two samplers, their parameter buffers and groups | `Create` | the set's device owner, in `Create`'s order |
| each `Material` | group-1 layout, parameter buffer, sampler | creation | its creator: the set for code-made materials (same object and handle), the asset database for asset materials (a new object) |
| each `Material` | pipeline layout; a pipeline per target format; the group-1 bind group | first use in `Record` | first use again, with the current `WhiteTexture` and asset textures (section 3) |
| each `Shader2D` | one module per entry point | creation | as for materials |
| `TextRenderer2D` | a page texture per page slot in use | first use in `AddText` | its own device owner; the pages are written whole at the next `Upload` |
| `ShapeRenderer2D` | `shapes2d`'s modules, group layout, pipeline layout, one pipeline per sRGB format | `Create` | its own device owner |

- **Registration.** Each owner registers an internal `IGpuResourceOwner` with `RegisterOwner` in its `Create` and disposes the registration in `Dispose` ([graphics note, section 12](graphics.md#12-device-lost)), as the 2D renderer and the asset database do. The device calls `OnDeviceRecreated` in registration order (`docs/design/graphics.md:774`), and each of these is created after the renderer, so the renderer's group-0 layout exists again before the set rebuilds code-made materials. Asset materials are rebuilt by the database's owner, which may run before the renderer's; that is why no material holds a pipeline layout or a group-1 bind group from creation (section 3).
- **For now a recovery ends what the set made.** Until the set recreates its objects as the rest of this section says (issue split, M11), its `OnDeviceLost` disposes every material and shader of the set without a device call, and one `Warning` gives their numbers if there were any. Their handles are stale, and the game makes new ones once the device is back. Between the loss and that call the device still counts every object, so one that is disposed then destroys its objects as usual; otherwise a game that quits after a loss would get a leak report. A device that was disposed first has destroyed them itself: disposing a material, a shader or the set afterwards still works.
- **`OnDeviceLost`** drops every handle above without a device call, and marks every material's pipeline layout, pipelines and group-1 bind group as not made. It also resets every raw texture view (an entry's `View`, or `SetTexture` with a view) to the default, because the view is stale after `Recover` and its texture belongs to the caller: each reset adds one to `ResetTextureViews`, and one `Warning` per recovery gives the count. The caller sets them again from its own `OnDeviceRecreated`, once it has recreated its textures; `SetTexture` makes no device call, so the order of the owners doesn't matter. Asset textures need nothing: the database recreates them, and group 1 resolves the new objects at first use. **`OnDeviceRecreated`** rebuilds the creation-time objects in creation order, keeps every code-made material's and shader's handle, and returns the first failure, which `Recover` treats as fatal. Asset shaders and materials are released with `DeviceLost` and reloaded by the database ([asset database note, section 9](assets.md#9-gpu-resources-and-audio)), dependants after their dependencies, so they get new handles; the extractor and the packets a game fills each frame pick those up. Text pages: the text note's rule, written whole. Shapes: nothing to re-upload.

## 9. Threading, ownership and allocation

**Threads.** Every type here that holds GPU objects (`MaterialSet2D`, `Material`, `Shader2D`, the two loaders, `TextRenderer2D`, `ShapeRenderer2D`) is owner-thread only, the renderer's thread; every member checks `ThreadAffinity` in every build and throws `WrongThreadException` naming the API, as the 2D renderer does. `TextRenderer2D` also needs its `TextSystem` on that thread. `MaterialPayload` is pure and runs on any thread, concurrently (the importer calls it on cook workers). Nothing here starts a thread.

| Type | Threads | Ownership | Allocation |
|------|---------|-----------|------------|
| `MaterialParameter2D`, `MaterialTextureEntry`, `ShaderEntryPoint2D`, `ShaderBinding2D`, `SdfTextParameters`, `BitmapTextParameters`, `TextDraw2D`, `SpriteIcon2D`, `ShapeStyle2D`, `ShapeRect2D`, `ShapeGrid2D`, `ShapeHit2D`, `ShapePick2D`, the statistics, the enums | any (values) | values | none; `Read` and `ApplyTo` none |
| Option records, `MaterialSourceDocument`, `MaterialPayloadContent` | any (immutable) | the caller's | at creation |
| `MaterialSet2D` | owner thread | the caller of `Create`; it disposes what it made | `Create`, creating materials and shaders |
| `Material`, `Shader2D` | owner thread | the caller (code-made) or the asset database (loaded) | creation, first-use pipelines and bind groups |
| `ShaderLoader`, `MaterialLoader` | the database's owner thread, which is the renderer's | the caller registers them; the database holds them | at load |
| `TextRenderer2D`, `ShapeRenderer2D` | owner thread | the caller of `Create` | below |
| `SpriteIconSource2D` | one thread at a time | the caller; the layout uses it only during the call | `Add` |

**Zero managed bytes per steady frame** (a test measures each across 1,000 frames): `SetParameter`, `SetTexture`, `GetParameter`, `TryFindParameter`, `TryGet`, `Statistics`, `ApplyTo`, `Read`; `AddText` of resident and new glyphs into packets within capacity (Text's `Resolve` allocates nothing, the text note's section 10), `AddSelection`, `AddCaret`, `Upload` of dirty regions; `ShapeRenderer2D.Clear`, every add within capacity, `Record` (transient memory and a frame group), `Pick`; `SpriteIconSource2D.TryGetIcon` and `TryGetSprite`; and the renderer's recording of material batches whose pipelines exist. **These allocate** and are load-time work: every `Create`; `CreateShader`, `CreateMaterial`, `CreateInstance`; asset loads; the first `Record` of a material in each target format (its pipeline layout and pipeline: the renderer's `LoadTimeWork`) and the first after one of its group-1 inputs changed (the bind group, the same flag); a new glyph page's mirror texture (`TextRenderer2D`'s `LoadTimeWork`); `SpriteIconSource2D.Add`; failures (their messages). Shape and point stores grow in unmanaged memory only.

**Unmanaged memory** (shape and point stores, the resolve scratch, parameter blocks' CPU copies) comes from the options' `INativeAllocator`; tests pass a `TrackingAllocator` and call `ThrowIfLeaks()` after disposing.

## 10. Failure modes

| Failure | Result |
|---------|--------|
| A shader payload breaks a rule of the asset pipeline note's `SHDR` table; a newer payload version | `CreateShader` and `ShaderLoader`: `InvalidData` naming the field; `Unsupported` with the versions |
| A reflection that a material can't use (section 3's rules 1-5) | `CreateMaterial` and `MaterialLoader`: `InvalidData` naming the binding or entry point and the rule |
| `CreateMaterial` with a built-in text kind, until the text materials exist (issue split, M10) | `Unsupported` |
| A material payload breaks a rule of section 4; a newer version | `MaterialLoader`: `InvalidData` naming the field; `Unsupported` |
| A material source with a bad property, path or built-in name | The importer: `BEC2801`, `BEC2802`, `BEC2803`; the asset keeps its last good import |
| A material's shader or texture fails to load | The material is `Failed` with that error; sprites referencing it draw with the built-in sprite material and count as unresolved |
| The device can't create an object; a lost device | `Create`, `CreateShader`, `CreateMaterial`, `CreateInstance`, the loaders: `Unsupported`, `OutOfMemory`, `Unavailable`; all or nothing |
| A first-use pipeline or group-1 bind group fails in `Record` | That material's batches draw nothing this frame; the error is logged once per material and format, and creation is tried again next frame |
| A raw texture view destroyed or stale while a material uses it: its owner destroyed the texture, or the view was taken from a `TextureAsset` that hot-reloaded or unloaded | `Record` throws `StaleHandleException` with the pass ended (section 3). Asset textures set by id never reach this, and after a device recovery the set resets raw views first |
| A transient or page write fails | Shapes: nothing drawn this frame, counted. Text: `Upload` returns the error, the page is written whole next time |
| A stale material handle in a packet; a non-default handle with no set | `Prepare` throws `StaleHandleException` naming the packet and entry |
| A built-in text material of the other mode; a texture entry with both `Id` and `View`, or an `Id` on a set without `Assets`; a parameter or texture index out of range; a value outside its range | `ArgumentException`; `ArgumentOutOfRangeException` naming the parameter |
| More than `MaxMaterials`, `MaxShapes`, 65,536 polygon points; a second set or mirror | `InvalidOperationException` naming the option or object |
| An inline icon that doesn't resolve | Counted in `UnresolvedIcons`; the placeholder in development builds, nothing in release |
| Wrong thread; use after `Dispose`; `Dispose` of an asset-owned material or shader | `WrongThreadException`; `ObjectDisposedException`; `InvalidOperationException` |

## 11. Testing

In `tests/BrutalEngine.Rendering2D.Tests` and `tests/BrutalEngine.Rendering2D.Golden`, on Windows and Linux CI; the material importer's tests in `tests/BrutalEngine.Importers.Tests`.

- **Pure tests** (no GPU): the handle encoding (index 0, generations skipping 0, stale handles after dispose and slot reuse, `MaxMaterials` and one more, a slot freed at generation 65,535 retired and never reused, and the table running out of slots as `InvalidOperationException` naming it); parameter declarations (every type's slot packing, colours made linear, `Int` limits, each range edge on both sides, non-finite values); the typed text blocks round-tripping through `ApplyTo` and `Read`; the `SHDR` reader with one row per rule of the pipeline note's table, on both sides of each limit; section 3's reflection rules, one row per rule with a fixture payload breaking only it; the `MATL` reader with one row per field and per side of each limit, and the worked example's 107 bytes as a fixture; `ParseSource` with each property's errors and the built-in names; `Write` then the reader round-tripping; the material word's bits; glyph quads, UVs, colours, snapping (halves away from zero, negative positions) and the chunked resolve with a layout longer than `MaxGlyphsPerCall` (every glyph checked); shadows before faces in packet order; the icon table's sorted lookup and ids, and an unresolved icon; selection and caret quads against the text note's queries; shape distances per kind against hand-computed values, picking order and tolerance, grid spacing doubling past `MaxLines`, a filled concave polygon refused.
- **Growth rows**: a shape store, the point store and the packet each grown well past their initial capacity in one frame, every entry checked.
- **Allocation tests** (`GC.GetAllocatedBytesForCurrentThread`, background GC off in the project): 1,000 steady frames of text (cached and new glyphs, shadows, icons, selections), shapes and custom-material sprites (with an asset texture and a raw view) through extract, prepare and record over the conformance device allocate 0 bytes and rebuild no bind group; `LoadTimeWork` is set exactly on the first frame of a material per format, of a new page, and after a group-1 input changed.
- **GPU tests** (`[Trait("Category", "Gpu")]`, lavapipe in CI, the RTX 2070 SUPER locally, recorded in each PR): a custom material from the committed fixture shader (`dissolve`) drawn and read back, its varyings' locations and the flat `MaterialData` checked by value, which pins the `[[vk::location]]` interface and the `main` entry name; a material whose reflection breaks a rule refused; a material drawn into both sRGB formats; parameters changed between frames; glyph pages written by dirty regions, written whole after eviction (a page reset by the text note's eviction) and after device loss through the device's fault seam, after which materials, pages and shapes draw again; a code-made material with a raw view after `Recover` (drawn white, `ResetTextureViews` and the one warning, then drawn with the view its owner sets again from its `OnDeviceRecreated`, registered before and after the set); an asset material whose texture is recreated by `Recover`, and one whose texture hot-reloads (group 1 rebuilt with the new view, nothing stale bound, the old group destroyed); an asset texture that doesn't resolve at the first `Record` (drawn white) and loads later (group 1 rebuilt with its view); a code-made material set with `SetTexture(int, AssetId)` across that texture's hot reload, drawn after the swap: it has no reload of its own, so only the object check rebuilds its group (the row that kills the mutant skipping that check, which an asset material can survive when its own dependant reload lands before the draw); a raw view its owner destroyed, after which `Record` throws `StaleHandleException` with the pass ended and the frame still submits; a stale handle after a material's reload. Each test project keeps one test without the trait (`.github/scripts/gpu-tests.sh:16-17`).
- **Golden images** in `tests/BrutalEngine.Rendering2D.Golden` (`docs/04-repo-layout.md:58`), compared with TestUtilities' `ImageDiff` (`tests/TestUtilities/ImageDiff.cs:24`), references produced on lavapipe and real GPUs at the wider tolerance (`docs/05-testing-strategy.md:35`): each built-in material; each shape kind filled and outlined, with both caps, rounded corners, feathering, at zooms 0.5, 1, 2.5 and integer scales 1 to 3 in pixel-perfect views, plus a grid; bitmap text at exact pixels compared at **zero** tolerance in a `Screen` view at display scales 1 and 2 and a `PixelPerfect` view at scale 3; SDF text at 12, 24, 48 and 96 pixels with outlines, dilation and soft shadows; a custom material; rich text with colours, sizes, underlines and an icon; selection highlights and a caret.

Mutation self-checks, for example: read the SDF sign the wrong way round, drop the half-pixel coverage offset, append shadows after faces, keep a pipeline layout across device loss, keep a raw view across device loss, skip the asset texture's object check, skip rebinding group 0 after a material pipeline, round snapping towards zero.

## Levels of control

What each level offers ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`):

- **Use.** Sprites with the built-in sprite material; text through `TextRenderer2D.AddText` with the built-in bitmap and SDF materials; materials picked in the editor as `AssetRef<Material>` on `SpriteRenderer2D`; debug shapes through one `ShapeRenderer2D` hook.
- **Configure.** Built-in material parameters (SDF outline, softness, dilation, shadows; bitmap shadows) in material assets or with `SdfTextParameters` on a `CreateInstance` copy; blend and filter; `MaterialData` per sprite; shape styles, units and spaces; the options' capacities.
- **Extend.** These are level-3 extension points, public API under semver, documented and tested (section 11): **custom materials**, a Slang fragment shader against section 3's interface and rules, with declared parameters and textures, as assets or from code (`CreateShader`, `CreateMaterial`); **icon sources**, `SpriteIconSource2D` or any `IInlineIconSource` the game writes (Text's extension point, which `AddText` resolves only through `SpriteIconSource2D`; a game's own source draws its icons itself from `PositionedGlyph`); **shapes at any hook point**, as many renderers as layers need.
- **Replace.** Draw your own text from Text's pages and glyphs with your own hook and pipeline (Text references no Graphics type); draw your own shapes or effects in a render hook; or skip this note entirely and use the 2D renderer's sprites. Every type here takes a renderer and no host, and every test drives it without `GameHost`, so this level is tested by construction.

## Editor needs

What the editor needs from materials, shapes and text drawing ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2):

- **Materials as assets.** `.material.json` files are created and edited by the editor's material inspector; scenes reference them as `AssetRef<Material>` (the GUID). The inspector shows each parameter by name, type and range (section 1) with matching widgets (sliders between `Min` and `Max`, colour pickers), the shader and entry point, blend and filter, and a texture slot per reflected set-1 texture binding. Edits apply live through `SetParameter` on the loaded asset and are saved to the source, which re-imports and hot-reloads (section 3).
- **Gizmos, selection outlines and grids** through a `ShapeRenderer2D` in the Scene view's `Overlay` hook at constant pixel thickness, and gizmo picking with `Pick` (section 5).
- **Crisp editor text** in bitmap mode at each window's display scale under the camera rule (section 6), and SDF text in game views.
- **Several worlds and windows.** Materials and the text mirror belong to the renderer and device, not a world: the edit and play worlds' packets use the same materials and pages.
- **Game-code reload** ([ADR-0021](../adr/0021-reload-game-code.md)): materials and shaders the game made from code, the game's icon sources and its shape renderers are game objects: the editor disposes them (and clears the hooks) before game code reloads. Asset materials survive, because the database owns them.

## What the UI core needs

The UI core draws through Rendering2D from M3 ([ADR-0024](../adr/0024-ui-core.md), decision 1: "anti-aliased shapes, rounded corners, borders, shadows, images, clipping", text display and editing). Requirements only; the UI core's note designs its side:

- **Rounded rectangles and borders:** `RoundedRect` filled and outlined, in `World` units in a `Screen` view (content units). Met.
- **Shadows:** a feathered filled rounded rectangle under a panel. Met.
- **Text with carets and selection highlights:** `AddText`, `AddSelection` and `AddCaret` over Text's queries, bitmap text crisp at any display scale. Met.
- **Images:** sprites and atlas regions (the 2D renderer note). Met.
- **Painter's order mixing shapes with images and text inside one layer:** not met in M2. Shapes draw at hook points, after a whole layer; M3 adds shapes as packet entries (a built-in shape material on the instance path, `World` units only), which is additive.
- **Clipping to a rectangle:** M3, through the 2D renderer note's reserved clip bits and a scissor per clip change, for packet entries and shapes alike.
- **Nine-slice drawing:** M3, as nine sprites from a region's `NineSlice` data (the 2D renderer note, section 5); no new primitive is needed.

## 12. Issue split

Every row is counted the way the [2D renderer note's split](rendering2d.md#14-issue-split) counts: source with every XML doc section, in its units measured on `main`; one `PublicAPI.Unshipped.txt` line per public type and member, compiler-generated record members included; tests at the measured ratio of the row's closest analogue, plus any fixed part the row names.

| Unit | Lines | Measured on `main` |
|------|------:|--------------------|
| `D`: a data member (property, factory, small method) | 13 | `src/BrutalEngine.Platform/Vfs/VfsPath.cs`: 188 for 14 members |
| `L`: a member with an algorithm or a device call behind it | 24 | `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`: 291 for 12 members |
| `R`: one behaviour or format rule | 24 | `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs`: 307 for its 13 failure kinds |
| `C`: one checked field or limit, with its message | 20 | `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`: 565 for 29 checks |
| `V`: a positional record struct of up to 4 fields | 35 | `src/BrutalEngine.Platform/MouseWheelData.cs`: 35 |
| `E`*n*: an enum of *n* members | 11 + 4*n* | `src/BrutalEngine.Platform/MouseButton.cs`: 35 for 6 members |
| `SH`: a shader with its manifest and loader | 129 | `samples/SpriteStress/Shaders/sprite.slang`: 80, `samples/SpriteStress/Shaders/shaders.cook.json`: 13 and `samples/SpriteStress/Rendering/SpriteShaders.cs`: 36 |

| Tests | Ratio or lines | Measured on `main` |
|-------|---------------:|--------------------|
| Values and parsing | 1.6 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs` 597 and `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` 204, for the 495 of `src/BrutalEngine.Platform/Vfs/VfsPath.cs` and `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` |
| Checks | 1.6 × src | `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs` 390, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs` 273 and `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs` 258, for `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`'s 565 |
| Stateful services | 1.5 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs` 438, for `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`'s 291 |
| GPU renderers | 2.0 × src | `tests/SpriteStress.Tests/Rendering/SpriteRendererTests.cs` 465, `tests/SpriteStress.Tests/Rendering/SpriteRendererGpuTests.cs` 145, `tests/SpriteStress.Tests/Rendering/SpriteRig.cs` 280 and `tests/SpriteStress.Tests/Rendering/LossProbe.cs` 59, for the 481 of `samples/SpriteStress/Rendering/SpriteRenderer.cs`, `samples/SpriteStress/Rendering/SpriteInstance.cs` and `samples/SpriteStress/Rendering/SpriteShaders.cs` |
| `G`: a golden-image test class | 80 | `tests/BrutalEngine.Graphics.Conformance/Passes/GoldenTests.cs` |

In the Scope column each term is its lines, then its unit in parentheses; Src is their sum; "Tests from" is the row's ratio times its source, plus any fixed part; Counted is Src + API + Tests. The rows share the Rendering2D project and its `PublicAPI.Unshipped.txt` (M16 is in Importers), so they run one at a time in this order unless their blockers allow otherwise. `R`, `T`, `A` and `P` numbers are the split rows of the 2D renderer, text, asset database and asset pipeline notes.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests from | Tests | Counted |
|-------|------------|---------------------|----:|----:|------------|------:|--------:|
| M1 feat(rendering2d): add material kinds, blends and parameter values | R2, R17; A1 | `MaterialKind` 23 (E3); `MaterialBlend` 23 (E3); `MaterialParameterType` 31 (E5); `MaterialParameter2D` 65 (5 D); its value and range rules 24 (R); `MaterialTextureEntry` 52 (4 D) | 218 | 50 | 1.6 × 218 | 349 | 617 |
| M2 feat(rendering2d): add shader descriptions | R1 | `Shader2D`'s members 117 (9 D); `ShaderEntryPoint2D` 35 (V); `ShaderBinding2D` 78 (6 D) | 230 | 42 | 1.6 × 230 | 368 | 640 |
| M3 feat(rendering2d): read shader payload headers | M2 | the reader 24 (L); checks: the length, version, flags, the three counts, push-constant size and stages, matrix layout, the string table's bounds, the compiler tag, reserved bytes 180 (9 C) | 204 | 0 | 1.6 × 204 | 326 | 530 |
| M4 feat(rendering2d): check shader payload tables | M3 | checks: each entry point's stage, name and code range with the SPIR-V magic; each binding's order, type, count and visibility; each vertex input's order and format; names as UTF-8 200 (10 C) | 200 | 0 | 1.6 × 200 | 320 | 520 |
| M5 feat(rendering2d): add the material set | M1, R11 | `MaterialSet2DOptions` 39 (3 D); their validation 24 (R); `Create`, `Dispose` 48 (2 L); `Renderer`, `Statistics` 26 (2 D); `MaterialSet2DStatistics` 52 (4 D); the handle table 24 (L); rules: index 0 is the sprite material, generations that skip 0 and retire a slot at the maximum, the `MaxMaterials` limit 72 (3 R) | 285 | 39 | 1.5 × 285 | 428 | 752 |
| M6 feat(rendering2d): add materials and their options | M5, M2 | `MaterialOptions2D` 104 (8 D); their validation 24 (R); `Material`'s `Handle`, `Name`, `Kind`, `Blend`, `Filter`, `Shader`, `EntryPoint`, `IsDisposed` 104 (8 D); `MaterialSet2D.TryGet` 13 (D) | 245 | 35 | 1.5 × 245 | 368 | 648 |
| M7 feat(rendering2d): create shaders and custom materials from reflection | M6, M4 | `CreateShader` 24 (L); `CreateMaterial` 24 (L); rules: the fragment entry point by name, set 0 inside the renderer's group, the set-1 bindings allowed, no set above 1, no push constants, parameters need binding 0, texture names match set-1 bindings 168 (7 R); group 1's layout, buffer and sampler 24 (L) | 240 | 2 | 2.0 × 240 | 480 | 722 |
| M8 feat(rendering2d): set material parameters and textures | M7, R13 | `ParameterCount`, `GetParameter`, `TryFindParameter`, `SetParameter`, `TextureCount`, `GetTexture`, `SetTexture`, `Dispose` 104 (8 D); rules: one slot per parameter with colours made linear, dirty blocks written at `Record`, a texture change marking group 1 for a rebuild, values outside the range refused, a stale handle refused in `Prepare` 120 (5 R); `CreateInstance` 24 (L) | 248 | 9 | 1.5 × 248 | 372 | 629 |
| M9 feat(rendering2d): draw material batches | M8, R14 | the `material2d` shader with its manifest and loader 129 (SH); pipeline layouts at first use 24 (L); pipelines per target format at first use 24 (L); rules: groups 0 and 1 and the push constants set again after a material pipeline, the group-1 bind group made at first use with the current `WhiteTexture` and rebuilt when a bound input changes, a stale view's exception leaving `Record` with the pass ended, the blend mapping with additive as One/One 72 (3 R) | 249 | 0 | 2.0 × 249 | 498 | 747 |
| M10 feat(rendering2d): add the built-in text materials | M9 | `BitmapText`, `SdfText` 26 (2 D); `SdfTextParameters`' fields 91 (7 D); `BitmapTextParameters`' fields 26 (2 D); their `ApplyTo` and `Read` 96 (4 L) | 239 | 40 | 1.6 × 239 | 382 | 661 |
| M11 feat(rendering2d): recreate materials after device loss | M9 | `OnDeviceLost`, `OnDeviceRecreated` 48 (2 L); rules: code-made materials recreated in place with their handles; pipeline layouts, pipelines and group-1 bind groups made again at first use with the new `WhiteTexture`; raw texture views reset at the loss, counted, warned once and set again by their owners in any owner order 72 (3 R); `MaterialSet2DStatistics.ResetTextureViews` 13 (D) | 133 | 1 | 2.0 × 133 | 266 | 400 |
| M12 feat(rendering2d): read material payloads | M1 | the reader 24 (L); checks: the length, version, kind, blend, filter, the two counts, reserved bytes, the shader id by kind, the entry point's length, the exact total 200 (10 C) | 224 | 0 | 1.6 × 224 | 358 | 582 |
| M13 feat(rendering2d): check material parameters and textures and write payloads | M12 | checks: parameter names, their uniqueness, types, finite values, values inside the range, colours; texture names and ids 140 (7 C); `MaterialPayload.Write` 24 (L); `MaterialPayloadContent` 91 (7 D) | 255 | 26 | 1.6 × 255 | 408 | 689 |
| M14 feat(rendering2d): parse material sources | M13 | `MaterialPayload.ParseSource` 24 (L); `MaterialSourceDocument` 78 (6 D); rules: the JSON shape and version, the shader reference, parameter declarations, the texture list, blend and filter names, unknown properties refused 144 (6 R) | 246 | 22 | 1.6 × 246 | 394 | 662 |
| M15 feat(rendering2d): load shaders and materials as assets | M8, M14, R27; A14, A16, A30, A35 | `ShaderLoader` 65 (5 D); `MaterialLoader` 65 (5 D); rules: dependencies through the load context, device-loss recreation and release reasons, the owner-thread pairing 72 (3 R); `SpriteRenderer2D.Material` 13 (D); the extractor's material resolution 24 (R); `MaterialSet2DOptions.Assets` 13 (D); `SetTexture` by asset id 13 (D); asset textures resolved at each group-1 build and compared by object, an id without `Assets` refused 24 (R) | 289 | 13 | 1.5 × 289 | 434 | 736 |
| M16 feat(importers): import materials | M14; P10 | the importer and its import 24 (L); rules: built-in names or `.slang` paths, `.png` and `.tga` texture paths, sidecars resolved and listed as dependencies, `BEC2801` to `BEC2803`, the payload written through `MaterialPayload.Write` 120 (5 R) | 144 | 0 | 1.6 × 144 | 230 | 374 |
| M17 feat(rendering2d): add text drawing types | M10; T5 | `TextRenderer2DOptions` without `Icons` 52 (4 D); their validation 24 (R); `TextDraw2D` 78 (6 D); `TextRenderer2DStatistics` 78 (6 D) | 232 | 58 | 1.6 × 232 | 371 | 661 |
| M18 feat(rendering2d): mirror glyph pages | M17; T10 | `Create`, `Dispose` 48 (2 L); `Upload` 24 (L); `Text`, `Statistics` 26 (2 D); rules: page textures at first use, dirty-region writes, whole writes for a page back in use or after recreation, freed pages destroyed, one mirror per system 120 (5 R) | 218 | 5 | 2.0 × 218 | 436 | 659 |
| M19 feat(rendering2d): draw laid-out text | M18; T20 | `AddText` 24 (L); rules: glyph quads from bearings and scale, resolving in chunks, colour multiplication, the material word, the material and mode check, snapping in bitmap mode, shadows first, underlines 192 (8 R) | 216 | 1 | 2.0 × 216 | 432 | 649 |
| M20 feat(rendering2d): draw inline icons, carets and selections | M19, R18, R29; A16, A35, T21, T22 | `SpriteIconSource2D` 65 (5 D); `SpriteIcon2D` 52 (4 D); `TextRenderer2DOptions.Icons` 13 (D); rules: the sorted name table, icon quads from regions, the placeholder in development 72 (3 R); `AddSelection`, `AddCaret` 48 (2 L) | 250 | 29 | 1.6 × 250 | 400 | 679 |
| M21 feat(rendering2d): add shape styles | R1 | `ShapeStyle2D` 104 (8 D); `ShapeFill` 19 (E2); `ShapeUnits` 19 (E2); `ShapeSpace` 19 (E2); `LineCap` 19 (E2) | 180 | 36 | 1.6 × 180 | 288 | 504 |
| M22 feat(rendering2d): add shape geometry values and options | M21, R3, R10 | `ShapeRect2D` 35 (V); `ShapeGrid2D` 35 (V); `ShapeHit2D` 35 (V); `ShapePick2D` 35 (V); `ShapeRenderer2DOptions` 52 (4 D); their validation 24 (R) | 216 | 57 | 1.6 × 216 | 346 | 619 |
| M23 feat(rendering2d): collect shapes | M22 | `Count`, `Clear`, `Line`, `Rect`, `RoundedRect`, `Circle`, `Polygon`, `Polyline`, `Grid` 117 (9 D); rules: growth up to `MaxShapes`, the point store and its limits 48 (2 R); `Statistics` 13 (D); `ShapeRenderer2DStatistics` 39 (3 D) | 217 | 23 | 1.5 × 217 | 326 | 566 |
| M24 feat(rendering2d): draw shapes in render hooks | M23, R25 | the `shapes2d` shader with its manifest and loader 129 (SH); `Create`, `Dispose` 48 (2 L); `Record` 24 (L); rules: positions and thicknesses in the pass's pixels, instance packing 48 (2 R) | 249 | 3 | 2.0 × 249 | 498 | 750 |
| M25 feat(rendering2d): pick shapes, draw grids and recover shapes after device loss | M24 | `Pick` 24 (L); rules: per-kind pixel distances with the tolerance, topmost first, grid lines with the density cap, culling against the pass's area, device-loss recreation 120 (5 R) | 144 | 1 | 2.0 × 144 | 288 | 433 |
| M26 test(rendering2d): add material, text and shape golden images | M11, M20, M25; R30 | golden-image test classes only | 0 | 0 | 2.0 × 0 + G 80 + G 80 + G 80 + G 80 + G 80 + G 80 | 480 | 480 |

Rows below 400 are kept where merging two would pass 800: M16, the importer (with M14, 1,036; with M15, 1,110). The rows come to about 15,900 counted lines, every row under the ~800-line PR cap. M15 adds `SpriteRenderer2D`'s `Material` field and its resolution, which R27 leaves out (the 2D renderer note's split), and asset textures in materials, which need the database. M20 adds `TextRenderer2DOptions.Icons` with `SpriteIconSource2D`, an additive `init` property. Every type and member a row uses is added by a row in its blocker closure, across the four sibling splits. M9 and M24 add their shaders to a committed `shaders.cook.json`, so the cook job re-cooks them. Each issue's CHANGELOG entry goes under `## [Unreleased]`.

## Consistency with docs/03, ADR-0012 and the graphics note

| They say | This note | Why |
|----------|-----------|-----|
| "A small set of built-in materials (unlit, lit, SDF text, custom)" (3.9) | Sprite (unlit), bitmap text, SDF text and custom in M2; no lit material | Lighting and normal maps are M6 (3.9's lighting bullet) |
| "Custom materials are Slang shaders with declared parameters" (3.9) | Fragment-only custom shaders; parameters declared in the material, textures by the shader's bindings | The `SHDR` binding table doesn't reflect a uniform block's members (section 3) |
| "Lines, rectangles, circles and polygons (anti-aliased)" (3.9) | All four, filled and outlined; filled polygons convex | Analytic coverage needs a convex distance; concave fills wait for a need |
| "Bitmap (pixel fonts, exact pixel output) and SDF ... with outlines and shadows" (3.12) | Both, with the camera rule for exact pixels | The text note leaves the rule here |
| "Cooked SPIR-V plus reflection data" (3.8) | Built-in shaders keep C# layouts; custom materials use reflection | ADR-0012 and the graphics note's deviation, kept until their ADR |

Every ADR-0012 rule holds: the built-in shaders are committed Slang and SPIR-V, re-cooked by CI, with C#-declared layouts. Every graphics-note contract is used as written: one shader module per stage, pipeline layouts from bind group layout handles, render-target formats baked into pipelines (`docs/design/graphics.md:566`), frame and persistent bind groups (`docs/design/graphics.md:619`), `WriteBuffer` and `WriteTexture`, transient allocations, and owners for device loss. Nothing deviates from an ADR, and no Graphics change is needed.

**Changes to the merged notes,** both from the clarification on #293 (comment 7841865718): the 2D renderer note's section 7 (`SpriteRenderer2D` is 80 bytes with `uint MaterialData` and `AssetRef<Material> Material`; the extractor resolves the material) and its R27 row; the asset pipeline note's importer table (the `material` row) and diagnostics table (the `BEC28xx` row).

## Not verified

- The note is design only; nothing in it has run. The worked `MATL` example was produced and checked by a scratch writer and reader written from section 4, outside the repository.
- The Slang interface rules are observed in part. The cooked example of section 3 (`tests/BrutalEngine.Rendering2D.Tests/Shaders/dissolve.slang`) has the locations and bindings that its `[[vk::location]]` and `[[vk::binding]]` attributes give, and the entry name `main`; a device with validation accepts it. That its varyings match `material_vertex`, `nointerpolation` included, is cited from Slang's documentation, not observed; M9's GPU tests pin it.
- FreeType's SDF sign convention is read from its header documentation, not observed; M10's golden images show it.
- Vulkan's interface matching between separately compiled vertex and fragment modules by location is from the specification ("Shader Interfaces", https://docs.vulkan.org/spec/latest/chapters/interfaces.html), not observed here.
- A later `SHDR` version that reflects uniform members would let the loader check a material's parameter block against its shader; that is a follow-up for the asset pipeline note's format.
