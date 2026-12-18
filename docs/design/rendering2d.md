# Design: 2D renderer (`BrutalEngine.Rendering2D`)

## Purpose

`BrutalEngine.Rendering2D` draws a game's 2D frame: orthographic cameras, sprites sorted by layer and order, instanced batches, atlases, render layers, render textures, and the extract that copies sprites out of a world ([Architecture 3.9](../03-architecture.md#39-2d-renderer-brutalenginerendering2d); [roadmap M2](../09-roadmap.md#m2-2d-essentials-03)). It is an L3 library (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:27`) over the render interface ([graphics note](graphics.md)), and it promotes SpriteStress's instanced path (`samples/SpriteStress/Rendering/SpriteRenderer.cs:15-19`, "the simple instanced path the M1 roadmap names") into the engine.

This note is the API sketch for the Rendering2D code issues (section 14). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). Materials, custom shaders, debug shapes and text drawing are the companion note's (#293), which builds on this one: here a material is only the opaque `MaterialHandle`. Glyph atlases and layout are the text note's (#290), tile data the tilemap note's (#291).

- Decision (maintainer, 2026-11-27): **asset layering.** Assets owns identity, handles, the database and the loader contract ([asset database note](assets.md)); Rendering2D registers its own loader through a listed same-layer edge `Rendering2D -> Assets` (section 5). Assets never references Rendering2D.
- Decision (maintainer, 2026-11-27): **the world edge.** A listed same-layer edge `Rendering2D -> World`, justified by Architecture 3.2 (`renderer.Extract(world, alpha)`; "Extract is the only phase that reads the world", [frame loop](../03-architecture.md#frame-loop-fixed-step-simulation-variable-rate-rendering)). The renderer's core API takes no World type: cameras and sprites go into a frame packet (section 1), so the renderer works without a world. Only the ECS components and the extractor (section 7) reference World. World never references Rendering2D.
- Decision (maintainer, 2026-11-27): **shaders** follow [ADR-0012](../adr/0012-m1-shader-cooking.md): committed `.slang` and SPIR-V, the Linux re-cook byte check, C#-declared layouts (section 4). Custom materials use the cooker's reflection (#293).
- Decision (maintainer, 2026-11-27): **textures** are uncompressed `Rgba8UnormSrgb` in M2 (`R8Unorm` for glyph pages, #293).
- Decision (maintainer, 2026-11-27): **host-agnostic.** The note names the calls a host makes each frame and maps them to the Runtime's frame phases (section 9).
- Decision (maintainer, 2026-11-26): **the budget** is measured on the reference machine (RTX 2070 SUPER): 100,000 moving sprites, a CPU frame of at most 8.3 ms, 0 managed bytes over 1,000 steady frames; min-spec stays unverified ([open questions](../09-roadmap.md#open-questions-to-resolve-during-milestones)).
- The clarification on #289 (comment 7837528883) adds: cameras render into any target (section 6), several worlds in one frame (section 7), a render-pass extension point (section 9), the Levels of control and Editor needs sections, and what the UI core needs.

**The project (ADR-0016).** `src/BrutalEngine.Rendering2D/BrutalEngine.Rendering2D.csproj` declares exactly `<BrutalEngineMilestone>2</BrutalEngineMilestone>` and never sets `IsPackable` or `BrutalEngineReleaseMilestone` ([ADR-0016](../adr/0016-trunk-based-milestones.md), decision 3). The release milestone is 2 (`src/Directory.Build.props:30`), so the ship gate packs Rendering2D in 0.3.0. Its CHANGELOG entries go under `## [Unreleased]`. It references Core, Platform (none of its types appear in the API) and Graphics, the listed `Rendering2D -> Text` edge (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:62`, used by #293), and the two new edges above; no BRUTAL package and no new NuGet package. Nothing here needs a change in Graphics, World or Runtime.

**Coordinates.** World space is **y-down**: +x right, +y down, the same orientation as framebuffer pixels, texture rows and the UI, so one convention serves sprites, tilemaps and screen-space drawing. Rotations are radians as `Matrix3x2.CreateRotation` gives them: positive turns clockwise on screen. Matrices use `System.Numerics`' row-vector convention, as the world note's transforms do (`docs/design/world.md:447`): `a * b` applies `a` first. Clip space is y-up (`docs/design/graphics.md:568`); each camera's `WorldToClip` does the flip.

## 1. Public types

The renderer service, created from a `GraphicsDevice`:

```csharp
namespace BrutalEngine.Rendering2D;

public sealed record Renderer2DOptions
{
    public required GraphicsDevice Device { get; init; }         // not owned; outlives the renderer
    public required Logger Logger { get; init; }                 // category "Rendering2D"
    public INativeAllocator? Allocator { get; init; }            // null: a HeapAllocator; not owned
    public int MaxInstancesPerFrame { get; init; } = 262_144;    // 1..16,777,216: drawn sprites of every view together
    public int MaxViews { get; init; } = 32;                     // 1..256 views per Prepare
    public Filter SpriteFilter { get; init; } = Filter.Nearest;  // the built-in sprite material's sampler
}

public sealed class Renderer2D : IDisposable
{
    public static Result<Renderer2D> Create(Renderer2DOptions options);
    public GraphicsDevice Device { get; }
    public TextureViewHandle WhiteTexture { get; }               // 1x1 opaque white; current after device recovery
    public LayerSortMode GetLayerSort(RenderLayer layer);
    public void SetLayerSort(RenderLayer layer, LayerSortMode mode);
    public Result<RenderTexture2D> CreateRenderTexture(RenderTexture2DOptions options);
    public Result<RetainedBatch2D> CreateRetainedBatch(RetainedBatch2DOptions options);
    public void Prepare(ReadOnlySpan<RenderView2D> views);
    public Result Record(CommandList commands, ReadOnlySpan<SwapchainFrame2D> swapchainImages);
    public Result<ScreenCapture2D> RequestCapture(RenderTarget2D target);
    public int Pick(in RenderView2D view, Vector2 targetPixel, Span<PickHit2D> hits);
    public Renderer2DStatistics Statistics { get; }
    public void Dispose();
}

public readonly record struct SwapchainFrame2D(SwapchainHandle Swapchain, SwapchainImage Image);

public readonly record struct Renderer2DStatistics
{
    public int Views { get; init; }              // recorded this frame
    public int ViewsSkipped { get; init; }       // swapchain views with no image this frame
    public int Submitted { get; init; }          // packet entries over all views (an entry seen by two views counts twice)
    public int Culled { get; init; }
    public int Drawn { get; init; }              // instances recorded, retained ones included
    public int DrawCalls { get; init; }
    public long InstanceBytes { get; init; }     // transient instance bytes this frame
    public long RetainedUploadBytes { get; init; }
    public int Replans { get; init; }            // views prepared again in Record after a resize (section 6)
    public bool LoadTimeWork { get; init; }      // Record created or grew something: the host marks the frame non-steady
}
```

- `Create` validates the options (`ArgumentNullException`, `ArgumentOutOfRangeException` naming the option), captures Core's `ThreadAffinity` as the owner thread (it must be the device's thread), allocates the planner's scratch for `MaxInstancesPerFrame` from `Allocator`, creates the GPU objects of section 10 and registers with the device as an owner. Expected failures are the device's (`Unsupported`, `OutOfMemory`, `Unavailable` on a lost device) and `Unsupported` when `GraphicsLimits.MaxPushConstantBytes` is below the 64 bytes section 4 pushes. It is all or nothing: a failure destroys what was created and frees the scratch.
- The camera, view, sprite and packet types are in sections 2, 3 and 6; atlases in section 5; the extract in section 7; retained batches in section 8; hooks in section 9. Sort keys are internal: section 3 gives their layout.

Identity types shared by every section:

```csharp
public readonly record struct Rect2D(float X, float Y, float Width, float Height)   // y-down: (X, Y) is the top-left
{
    public float MaxX { get; }                    // X + Width
    public float MaxY { get; }
    public bool IsEmpty { get; }                  // Width <= 0 or Height <= 0
    public bool Contains(Vector2 point);          // min inclusive, max exclusive
    public bool Intersects(in Rect2D other);
    public static Rect2D FromMinMax(Vector2 min, Vector2 max);
    public static Rect2D Transform(in Rect2D rect, in Matrix3x2 matrix);   // the AABB of the transformed rectangle
}

public readonly record struct TexelRect(int X, int Y, int Width, int Height)
{
    public bool IsEmpty { get; }
}

public readonly struct RenderLayer : IEquatable<RenderLayer>
{
    public RenderLayer(int value);                // 0..63, else ArgumentOutOfRangeException
    public int Value { get; }                     // default is layer 0, the back-most
    public bool Equals(RenderLayer other);
    // plus ==, != and GetHashCode
}

public readonly struct MaterialHandle : IEquatable<MaterialHandle>     // opaque; defined by the materials note (#293)
{
    public bool IsDefault { get; }                // default: the built-in sprite material
    public bool Equals(MaterialHandle other);
    // plus ==, != and GetHashCode
}

public enum LayerSortMode { Batched = 0, Submission, YSort }
[Flags] public enum SpriteFlags : byte { None = 0, FlipX = 1, FlipY = 2 }
```

- Values: immutable, any thread, no allocation. `RenderLayer` is one byte in a sprite. Layer names are project data (the project note, #684): the renderer knows only ids. `MaterialHandle` is 4 bytes; #293 adds its creation and everything else, and the built-in material is `default`, so this note's API needs nothing from #293.

## 2. Cameras

```csharp
public struct Camera2D                          // unmanaged plain data: a component or a scene can hold it
{
    public Vector2 Position;                    // world units: the view's centre (Screen: its top-left)
    public float Rotation;                      // radians, clockwise on screen; 0 in Screen and PixelPerfect
    public float Zoom;                          // > 0; 2 shows half as much
    public CameraScaling Scaling;
    public Vector2 ReferenceSize;               // HD: world units seen at zoom 1; PixelPerfect: the virtual resolution
    public float PixelsPerUnit;                 // PixelPerfect: virtual pixels per world unit, > 0
    public Rect2D Limits;                       // world units the view stays inside; empty: no limits
    public bool SubpixelSmoothing;              // PixelPerfect only
    public static Camera2D Default { get; }     // Screen, Zoom 1, everything else 0
    public readonly CameraView2D ComputeView(int targetWidth, int targetHeight, in Rect2D normalizedViewport);
}

public enum CameraScaling { Screen = 0, HdLetterbox, HdCrop, HdExpand, PixelPerfect }

public readonly record struct CameraView2D
{
    public Matrix3x2 WorldToClip { get; init; }     // for the view's pass: the virtual target's clip space in PixelPerfect
    public Matrix3x2 WorldToPixels { get; init; }   // the final target's pixels, top-left origin
    public Matrix3x2 PixelsToWorld { get; init; }
    public Rect2D VisibleBounds { get; init; }      // world AABB of what the view shows: the culling bounds
    public ScissorRect Viewport { get; init; }      // the drawn area in target pixels, inside any bars
    public ScissorRect Area { get; init; }          // the view's whole area in target pixels, bars included
    public int VirtualWidth { get; init; }          // PixelPerfect, else 0
    public int VirtualHeight { get; init; }
    public float UpscaleFactor { get; init; }       // PixelPerfect: whole numbers from 1 up; below 1 when the area is smaller
    public Vector2 SubpixelOffset { get; init; }    // PixelPerfect with smoothing: virtual pixels, each in [-0.5, 0.5)
}

public readonly record struct CameraFollowSettings(float HalfLife, Vector2 DeadZone)   // seconds > 0; world units >= 0
{
    public Vector2 Follow(Vector2 position, Vector2 target, float deltaSeconds);
}
```

- **Cameras are data the game sets**; `ComputeView` is a pure function of a camera, the target's size in pixels and the view's normalised viewport (section 6). It is what `Prepare` calls, and what tests, picking and editor tools call directly. Any thread, no allocation. Invalid input throws `ArgumentException` naming the field: a non-finite value, `Zoom <= 0`, a non-zero `Rotation` in `Screen` or `PixelPerfect`, a `PixelPerfect` `ReferenceSize` that isn't whole numbers in 1..8,192 or a `PixelsPerUnit <= 0`, an HD `ReferenceSize` not positive, a viewport outside 0..1.
- **The area.** The view's area is the normalised viewport times the target size, each edge rounded to the nearest pixel (`x0 = round(nx * W)`, `x1 = round((nx + nw) * W)`), so two views that share an edge share it exactly; an empty viewport is the whole target.
- **Screen**: one world unit is `Zoom` pixels, `Position` is the area's top-left in world units. It is the mode for UI and editor overlays: `Zoom = IWindow.DisplayScale` lays out in content units, the platform note's single scale from pixels (`docs/design/platform.md:125`).
- **HD modes** are resolution-independent: `ReferenceSize / Zoom` world units are what the area must show, `s = min(Aw / Rw, Ah / Rh) * Zoom` pixels per unit (HdCrop uses `max`). **HdLetterbox** draws an `Rw * s / Zoom` by `Rh * s / Zoom` pixel rectangle, rounded, centred in the area, and leaves bars; **HdCrop** fills the area and cuts the longer side off; **HdExpand** fills the area and shows more world along the longer side, so nothing is cut and there are no bars.
- **PixelPerfect** renders into a virtual target of `ReferenceSize` pixels (`VirtualWidth` x `VirtualHeight`) at `PixelsPerUnit * Zoom` virtual pixels per unit, then upscales it in a second pass (section 6). The scale is chosen from the target's **pixel** size: `n = min(floor(Aw / Vw), floor(Ah / Vh))`. With `n >= 1` the drawn rectangle is `n * Vw` by `n * Vh` pixels at `(Ax + floor((Aw - n * Vw) / 2), Ay + floor((Ah - n * Vh) / 2))`, with letterbox bars around it. With `n = 0` (an area smaller than the virtual resolution, such as a small editor panel) the factor is the fraction `min(Aw / Vw, Ah / Vh)`, the rectangle is rounded and centred, and the image is no longer pixel-exact. A window at 200 % display scale has twice the pixels, so it simply gets twice the integer scale: DPI needs no rule of its own.
- **Snapping** (PixelPerfect): the camera position is rounded to the nearest virtual pixel (`round(p * k) / k`, halves away from zero, `k` the virtual pixels per unit) before the view is computed, and `Prepare` rounds each sprite's and retained draw's translation the same way when it writes instances (section 4), so sprites never shimmer against each other. Rotated or fractionally scaled sprites still rasterise at the virtual resolution with nearest sampling. **Sub-pixel camera smoothing** (`SubpixelSmoothing`): the camera's rounding remainder `r` (virtual pixels, each component in [-0.5, 0.5)) becomes `SubpixelOffset`; the virtual target is 2 pixels larger per axis, and the upscale samples the centred `Vw` x `Vh` window shifted by `r`, so a slow camera pans smoothly at the output resolution while the scene stays on its pixel grid.
- **Limits** are applied before snapping: `Position` is moved the least distance that keeps `VisibleBounds` inside `Limits`; an axis on which the visible span is larger than the limits is centred on them. Empty limits mean none.
- **Follow** is a helper, not renderer state: `CameraFollowSettings.Follow` moves `position` towards `target` once the target leaves the dead zone (a half-extent box around the position), by exponential smoothing that is frame-rate independent: `p' = t' + (p - t') * 2^(-dt / HalfLife)`, `t'` the nearest point to the target with it on the dead zone's edge. Invalid settings or a negative `deltaSeconds` throw `ArgumentOutOfRangeException`. Pure, any thread.
- **Several cameras per frame** are several views (section 6), recorded in their `Order`. **On resize** (`Recreated`, a new window size) nothing is kept from the old size: every view is computed from the target's size at `Prepare` (section 6 covers a resize between `Prepare` and `Record`).

## 3. Sprites and sort keys

```csharp
public struct Sprite2D                          // 88 bytes; one packet entry
{
    public Matrix3x2 Transform;                 // pivot space to world: the pivot is the origin
    public TextureViewHandle Texture;           // Rgba8UnormSrgb, premultiplied alpha
    public Rect2D Uv;                           // texture coordinates of the quad's top-left and size
    public Rect2D Quad;                         // the quad in pivot space, world units, y-down
    public uint Color;                          // 0xRRGGBBAA, sRGB, straight alpha; 0xFFFFFFFF draws the texture as is
    public SpriteFlags Flags;
    public RenderLayer Layer;
    public short Order;
    public MaterialHandle Material;             // default: the built-in sprite material
    public uint MaterialData;                   // one word per instance for #293's materials; 0 for the built-in one
    public ulong PickId;                        // returned by Pick; the extractor writes the entity's raw value
}
```

- **Fields.** `Quad` and `Uv` come from an atlas region (`SpriteAtlas.CreateSprite`, section 5) or are set by hand. `FlipX` and `FlipY` mirror the quad about the pivot (a `-1` scale between `Quad` and `Transform`), so a flipped sprite turns about its pivot. Colour is multiplied with the texel after both are linear and premultiplied (section 6).
- **The sort key** is a 64-bit value built in `Prepare`; packet order breaks ties, so equal keys keep their submission order and the order is deterministic:

| Bits | Field | Value |
|------|-------|-------|
| 63-58 | layer | `Layer.Value` |
| 57-42 | order | `Order + 32768` |
| 41-10 | third | by the layer's `LayerSortMode`: `Batched`: `(materialSlot << 16) \| textureSlot`; `YSort`: the order-preserving bits of the pivot's world y (`Transform.M32`; `f >= 0 ? bits ^ 0x8000_0000 : ~bits`); `Submission`: 0 |
| 9-0 | reserved | 0; the UI core's clip id (section "What the UI core needs") |

- Texture and material slots are dense per-frame ids given in first-seen packet order (a per-frame table in the planner's scratch), so `Batched` groups equal textures within a layer and order without depending on handle values. `YSort` draws larger y (lower on screen) later, so it lands in front. `Submission` is the painter's order the UI core needs. Each layer's mode defaults to `Batched` and is set with `SetLayerSort` (owner thread, takes effect at the next `Prepare`).
- **Sorting** is a stable LSD radix sort of (key, packet index) pairs, 16 bits per pass, skipping passes whose 16 bits are equal in every key, in the planner's scratch: no allocation, no comparison callbacks.
- **Transparency without a depth buffer.** There is no depth buffer: every sprite is blended with `BlendState.PremultipliedAlpha` (`docs/design/graphics.md:549`) in key order, back to front (the painter's algorithm), so overlapping translucent sprites are always right and the order is the key's. An opaque front-to-back pass with depth is a later optimisation behind the same API; it would change no result.

## 4. Batching and the instanced path

**One instance per sprite, 48 bytes**, in the vertex buffer of an instance-rate binding (`VertexStepMode.Instance`, `docs/design/graphics.md:562`):

| Offset | Format | Location | Content |
|-------:|--------|---------:|---------|
| 0 | `Float32x2` | 0 | row 0 of the quad matrix `Q * F * Transform` (`Q` maps the unit square onto `Quad`, `F` the flips) |
| 8 | `Float32x2` | 1 | row 1 |
| 16 | `Float32x2` | 2 | row 2: the translation, snapped in PixelPerfect (section 2) |
| 24 | `Float32x4` | 3 | `Uv`: U0, V0, U1, V1 |
| 40 | `Unorm8x4` | 4 | `Color`, read in memory order as (A, B, G, R), as SpriteStress does (`samples/SpriteStress/Shaders/sprite.slang:39-40`) |
| 44 | `Uint32` | 5 | `MaterialData` |

- The vertex shader makes the quad's six corners from the vertex index (no corner buffer), as SpriteStress's does (`samples/SpriteStress/Shaders/sprite.slang:62-66`): corner `c` in the unit square goes to `c.x * row0 + c.y * row1 + row2`, then through the push constants' model and view matrices; its texture coordinate is `(lerp(U0, U1, c.x), lerp(V0, V1, c.y))`.
- **Push constants**, 64 bytes, vertex and fragment stages: the view's `WorldToClip` (24 bytes, declared `float2x3` in Slang as SpriteStress declares its projection, `samples/SpriteStress/Shaders/sprite.slang:8-14`), the draw's model matrix (24; identity for sprites, the retained draw's transform in section 8), a colour multiplier (4, `0xRRGGBBAA`; white for sprites) and 12 reserved bytes. `Create` fails `Unsupported` when the device's `MaxPushConstantBytes` is below 64.
- **The transient instance ring.** At `Record`, each view takes one `AllocateTransient(drawn * 48, TransientUsage.Vertex, ...)` (`src/BrutalEngine.Graphics/PublicAPI.Unshipped.txt:611`; the graphics note names sprite instances as transient data, `docs/design/graphics.md:463`) and writes its instances straight into ring memory in sorted order, gathering from the packet: there is no second copy. 100,000 sprites take 4.8 MB, inside the default 8 MiB `UploadRingBytesPerFrame` (`docs/design/graphics.md:104`); more spills to an overflow block for the frame, which the device counts and logs (`docs/design/graphics.md:466`).
- **What breaks a batch:** a change of texture view, material, or draw kind (a retained draw, section 8), the view (each view is its own pass and allocation), and a render hook between layers (section 9). A layer change alone doesn't: layers only order. Each batch is one `SetBindGroup` (only when the texture changed) and one `Draw(new DrawArguments(6, count, 0, first))` (`docs/design/graphics.md:678`), the vertex buffer bound once per view at the allocation's offset. `first` offsets the instance fetch: Vulkan computes an instance-rate attribute's address from the instance index, which runs from `firstInstance` (Vulkan specification, "Vertex Input Address Calculation", https://docs.vulkan.org/spec/latest/chapters/fxvertex.html). **The largest batch** is a whole view's run of one texture and material: no smaller cap exists, because the instance count is a 32-bit value and every instance is in one allocation.
- **Bind groups per texture**: group 0 holds the sprite texture (binding 0) and the sampler (binding 1), as SpriteStress's layout does (`samples/SpriteStress/Shaders/sprite.slang:24-28`). They are **frame** bind groups (graphics note section 8: created in the frame loop with no managed allocation, `docs/design/graphics.md:619`), one per distinct texture per frame, found again through the planner's per-frame texture table, so persistent per-texture state, its lifetime and its device-loss handling don't exist.
- **Planning and recording are split.** `Prepare` is pure CPU work over unmanaged scratch with no device call: compute each view, cull, build keys, sort, cut batches. Its core is an internal planner tested without a GPU (section 13). `Record` only allocates ring memory, writes the instances and encodes passes and draws.
- **From SpriteStress** (`samples/SpriteStress/Rendering/SpriteRenderer.cs:15-49`): kept are the corner-from-index quad, the instance-rate buffer in transient memory, the per-target-format pipelines, the C#-declared layout and the device-owner pattern. Changed: 48-byte instances with UVs, flips and material data instead of 32; premultiplied blending instead of straight alpha; sorting and batching by texture; several views, targets and passes; render textures; the world-free packet in place of a query inside the renderer; and the frame bind groups. SpriteStress itself stays on its own renderer until its own issue moves it.

## 5. Atlases and sprite regions

```csharp
namespace BrutalEngine.Rendering2D.Atlases;

public sealed class SpriteAtlas                          // immutable; any thread may read it
{
    public int PageCount { get; }
    public TextureAsset GetPage(int index);              // the page's current texture (section 9 of the asset note)
    public int RegionCount { get; }
    public ref readonly SpriteRegion GetRegion(int index);
    public string GetRegionName(int index);              // kept from the load: no allocation
    public bool TryFindRegion(SpriteRegionKey key, out int index);
    public int TagCount { get; }
    public ref readonly SpriteTag GetTag(int index);
    public string GetTagName(int index);
    public Sprite2D CreateSprite(int region, float pixelsPerUnit, in Matrix3x2 transform);
}

public readonly struct SpriteRegionKey : IEquatable<SpriteRegionKey>
{
    public SpriteRegionKey(uint value);
    public uint Value { get; }
    public static SpriteRegionKey FromName(ReadOnlySpan<char> name);   // FNV-1a (32-bit) of the UTF-8 bytes; no allocation
    public bool Equals(SpriteRegionKey other);
    // plus ==, != and GetHashCode
}

public readonly record struct SpriteRegion
{
    public SpriteRegionKey Key { get; init; }
    public int Page { get; init; }
    public TexelRect Texels { get; init; }               // in the page, after trimming
    public Rect2D Uv { get; init; }                      // Texels divided by the page size
    public int OffsetX { get; init; }                    // the trimmed rectangle's place in the source frame, texels
    public int OffsetY { get; init; }
    public int SourceWidth { get; init; }                // the untrimmed frame
    public int SourceHeight { get; init; }
    public Vector2 Pivot { get; init; }                  // source-frame texels from the top-left
    public TexelRect NineSlice { get; init; }            // the centre, source-frame texels; empty: none
    public int DurationMs { get; init; }                 // Aseprite frames; 0 otherwise
}

public readonly record struct SpriteTag(int FromRegion, int ToRegion, SpriteTagDirection Direction, int Repeat);
public enum SpriteTagDirection { Forward = 0, Reverse, PingPong, PingPongReverse }

public sealed class SpriteAtlasLoader : IAssetLoader<SpriteAtlas>    // stateless; thread-safe
{
    public SpriteAtlasLoader();
    public AssetKind Kind { get; }                                    // ATLS
    public AssetLoaderTraits Traits { get; }                          // Worker, Bytes
    public Result<SpriteAtlas> Load(in AssetLoadContext context);
    public void Release(SpriteAtlas asset, AssetReleaseReason reason); // no-op: the pages are the database's
}
```

- **An atlas** is the `ATLS` asset the asset database note reserves for Rendering2D ([asset note, section 1](assets.md#1-identity)), written by #283's `sprite-atlas` and `aseprite` importers. Its pages are `TXTR` assets, listed as the atlas's dependencies, so the database loads them first and the loader reads them with `context.GetDependency<TextureAsset>(id)` ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)). Pages must be `Rgba8UnormSrgb` and premultiplied, which #283's image pipeline writes.
- **`CreateSprite`** returns a sprite of the region at `pixelsPerUnit` texels per world unit: `Texture` the page's view, `Uv` the region's, `Quad = ((OffsetX - Pivot.X) / ppu, (OffsetY - Pivot.Y) / ppu, Texels.Width / ppu, Texels.Height / ppu)`, `Color` white, the rest default. A trimmed region keeps its place in the frame, so trimming never moves a sprite. An out-of-range region throws `ArgumentOutOfRangeException`.
- **Region keys** let scenes refer to a region by name and survive re-packing: the extractor stores keys, not indices (section 7). `TryFindRegion` is a binary search over a key index the loader sorts once; no allocation. FNV-1a 32-bit (offset basis 2166136261, prime 16777619; Fowler, Noll and Vo, IETF `draft-eastlake-fnv`).
- **Nine-slice in M2: data only.** The payload carries Aseprite's slice centre and `SpriteRegion.NineSlice` exposes it, so the format never changes for it; drawing nine-slices is #293's or the UI core's. Tags carry Aseprite's tag data for M5's animation clips; nothing here plays them.

**The cooked payload** (kind `ATLS`, version 1), little-endian; #283's importers write it, this loader reads it:

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 2 | Flags | 0 |
| 4 | 4 | PageCount | `u32`, 1..64 |
| 8 | 4 | RegionCount | `u32`, 1..65,535 |
| 12 | 4 | TagCount | `u32`, 0..4,096 |
| 16 | 4 | StringBytes | `u32`, the string table's length |
| 20 | 12 | Reserved | 0 |
| 32 | 24 x PageCount | Pages | per page: the texture's `AssetId` (16 canonical bytes), Width `u32`, Height `u32` |
| then | 48 x RegionCount | Regions | in source order (frames, then slices, then atlas members by name); table below |
| then | 16 x TagCount | Tags | NameOffset `u32`, NameLength `u16`, Direction `u8` (0-3, Aseprite's values), reserved `u8` 0, From `u16`, To `u16` (region indices), Repeat `u16` (0: forever), reserved `u16` 0 |
| then | StringBytes | Strings | UTF-8 names; the payload ends exactly here |

| Region offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 4 | Key | FNV-1a of the name's bytes |
| 4 | 4 | NameOffset | into the string table |
| 8 | 2 | NameLength | 1..255 |
| 10 | 2 | Page | < PageCount |
| 12 | 8 | X, Y, Width, Height | `u16` each, inside the page; Width or Height 0: an empty (fully trimmed) region that draws nothing |
| 20 | 4 | OffsetX, OffsetY | `u16` each; the trimmed rectangle lies inside the source frame |
| 24 | 4 | SourceWidth, SourceHeight | `u16` each, 1..16,384 |
| 28 | 8 | PivotX, PivotY | `f32` each, finite, source-frame texels |
| 36 | 8 | Slice X, Y, Width, Height | `u16` each, inside the source frame; all 0: none |
| 44 | 4 | DurationMs | `u32` |

The loader checks, in order, and fails with `InvalidData` naming the field: the length at least 32; version and flags; the counts; the exact total `32 + 24P + 48R + 16T + S`; reserved bytes 0; each page's id listed in `context.Dependencies`, its texture `Rgba8UnormSrgb` and its width and height equal to the page table's; each region's page, rectangles, pivot and slice; every name and tag name inside the strings, valid UTF-8 and 1..255 bytes; region names unique and each `Key` equal to its name's hash (so keys are unique too); each tag's `From <= To < RegionCount` and direction 0-3. Names are decoded once at load.

A worked example: one 16 x 16 page and one region `hero`, a 12 x 14 rectangle at (2, 1) in the page, trimmed from a 16 x 16 frame at offset (2, 1), its pivot at the frame's bottom centre (8, 16), no slice, no tags; 108 bytes:

```text
0000  01 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00
0010  04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0020  0f 8f ad 5b d9 cb 46 9f a1 65 70 86 77 28 95 0e
0030  10 00 00 00 10 00 00 00 59 5c 3b 1b 00 00 00 00
0040  04 00 00 00 02 00 01 00 0c 00 0e 00 02 00 01 00
0050  10 00 10 00 00 00 00 41 00 00 80 41 00 00 00 00
0060  00 00 00 00 00 00 00 00 68 65 72 6f
```

The key `0x1B3B5C59` is FNV-1a of `hero`. `CreateSprite(0, 1, Matrix3x2.Identity)` gives `Quad = (-6, -15, 12, 14)` and `Uv = (0.125, 0.0625, 0.75, 0.875)`.

- **Padding and bleeding with nearest sampling.** UVs are the region's exact texel edges; the renderer never insets them. At whole-number scales nearest sampling reads texel centres and never leaves the region; rotation, fractional scales and `Filter.Linear` can read up to half a texel outside, which #283's packer covers with its padding and edge extrusion (defaults 2 and 1 texels). M2 textures have one mip level, so there is no mip bleeding.
- **Hot reload.** A re-imported atlas or page is swapped by the database behind the same handle ([asset note, section 7](assets.md#7-development-mode)); a page swap reloads the atlas, its dependant, so `GetPage` never returns a released texture. The extractor reads the current atlas through the handle every frame and finds regions by key, so a re-packed atlas draws correctly the next frame.

## 6. Render layers and targets

```csharp
namespace BrutalEngine.Rendering2D;

public readonly record struct RenderView2D
{
    public required Camera2D Camera { get; init; }
    public required RenderTarget2D Target { get; init; }
    public required FramePacket2D Packet { get; init; }
    public Rect2D Viewport { get; init; }               // normalised, of the target; empty: the whole target
    public ulong Layers { get; init; }                  // bit n draws RenderLayer n; 0: every layer
    public ColorValue? Clear { get; init; }             // linear; null: keep the target's contents
    public RenderHooks2D? Hooks { get; init; }          // section 9
    public int Order { get; init; }                     // views record by Order, then span index
    public DebugLabel Label { get; init; }              // names the view's passes
}

public readonly struct RenderTarget2D : IEquatable<RenderTarget2D>
{
    public static RenderTarget2D Swapchain(SwapchainHandle swapchain);
    public static RenderTarget2D Texture(RenderTexture2D texture);
    public bool IsSwapchain { get; }
    public SwapchainHandle SwapchainHandle { get; }
    public RenderTexture2D? RenderTexture { get; }
    public bool Equals(RenderTarget2D other);
}

public sealed record RenderTexture2DOptions
{
    public required int Width { get; init; }            // 1..GraphicsLimits.MaxTextureDimension2D
    public required int Height { get; init; }
    public string? DebugName { get; init; }
}

public sealed class RenderTexture2D : IDisposable       // owner thread; owned by the caller of CreateRenderTexture
{
    public int Width { get; }
    public int Height { get; }
    public TextureFormat Format { get; }                // Rgba8UnormSrgb
    public TextureHandle Texture { get; }               // current: changes on Resize and after device recovery
    public TextureViewHandle View { get; }
    public int Version { get; }                         // +1 whenever Texture changes
    public Result Resize(int width, int height);
    public void Dispose();
}
```

- **Render layers** are ids 0..63 drawn in ascending order, back to front, inside each view; `Layers` selects which a view draws. Per-layer targets are views: a view that draws only layer 5 into a render texture, and a later view that draws that texture as a sprite, give a layer its own target for an effect.
- **Rendering into any target.** A view's target is the frame's swapchain image or a `RenderTexture2D`: `ColorTarget | Sampled | CopySource`, `Rgba8UnormSrgb`, one mip, created through `CreateTexture` (`docs/design/graphics.md:300`) and destroyed by `Dispose`. That is render-to-texture for games, and the editor's Scene and Game views, which are render textures shown in editor panels at the panel's own pixel size and scale (`Resize` when the panel resizes). Contents are undefined after creation, `Resize` and recovery until a view clears them. `CreateRenderTexture` and `Resize` allocate and may fail like `CreateTexture` (`Unsupported`, `OutOfMemory`, `Unavailable`); a failed `Resize` keeps the old texture.
- **Several cameras and targets in one frame.** `Prepare` orders the views by `Order` (then span index) and `Record` records each as its own render pass, plus an upscale pass for PixelPerfect, in that order. Views can share a target (split screen, a minimap): the first one's `Clear` clears its whole area, bars included, with `LoadOp.Clear` when the area is the whole target and with a clear quad (the `WhiteTexture`, opaque, tinted) otherwise; a view with `Clear = null` loads. A view that samples a render texture must come after the views that draw it: the frame graph orders passes by recording order (`docs/design/graphics.md:708`), and sampling a texture that is the same pass's attachment is refused by the device.
- **Swapchain targets** take their size from `GetSwapchainInfo` at `Prepare`; `Record` takes the images the host acquired, as `SwapchainFrame2D`s, so a host with several windows (the editor) passes one per swapchain. A swapchain view with no image this frame (`Minimised`, `Skipped`, `SurfaceLost`) is skipped and counted. If an image's size differs from what `Prepare` used (`Recreated`), `Record` prepares that view again first (`Replans`), so a resize never draws one frame at the old size; that frame recreated a swapchain, which the Runtime already marks non-steady.
- **The pixel-perfect virtual target** is a transient texture (`CommandList.CreateTransientTexture`, `src/BrutalEngine.Graphics/PublicAPI.Unshipped.txt:619`) of the virtual size (2 pixels larger per axis with smoothing), `Rgba8UnormSrgb`, `ColorTarget | Sampled`, cleared to the view's `Clear` (or transparent black). Its upscale pass draws it into the drawn rectangle as one opaque quad with nearest sampling, after clearing the bars when `Clear` is set. The device's pool keeps it across frames, so only the first frame of a new size allocates (`LoadTimeWork`).
- **Colour space.** Every target is sRGB: render textures and virtual targets are `Rgba8UnormSrgb`, and a swapchain must use `SwapchainFormat.Srgb` (`Bgra8UnormSrgb` or `Rgba8UnormSrgb`); `Prepare` throws `InvalidOperationException` for a `Unorm` swapchain, naming the format. Textures are sampled as linear values, the sprite colour is decoded from sRGB in the vertex shader, and blending happens in linear space, because Vulkan linearises an sRGB attachment's destination colour before blending and encodes the result (Vulkan specification, "Blending", https://docs.vulkan.org/spec/latest/chapters/framebuffer.html). `Clear` is linear, like Graphics' `ColorValue` (`docs/design/graphics.md:648`).

### Screen capture

```csharp
public sealed class ScreenCapture2D : IDisposable       // owner thread; owned by the caller of RequestCapture
{
    public int Width { get; }
    public int Height { get; }
    public CaptureState State { get; }
    public bool TryRead(Span<byte> rgba);               // Width * Height * 4 bytes, rows top to bottom; never blocks
    public void Dispose();
}

public enum CaptureState { Pending = 0, Ready, Lost }
```

- `RequestCapture` creates a `Readback` buffer (allocates; `LoadTimeWork`) and takes effect at the next `Record`, which copies the target after its views with `CopyTextureToBuffer` (rows padded to 256 bytes, `docs/design/graphics.md:476`). A swapchain image can't be a copy source (its usage is `ColorTarget`, plus `CopyDestination` at most, `docs/design/graphics.md:234`), so a swapchain capture records that target's views a second time into a transient `ColorTarget | CopySource` texture of the same size and copies that; the host's debug overlay, recorded after the renderer, isn't in it.
- **It never blocks:** `TryRead` returns false until the device's `CompletedFrameNumber` passes the copy's frame (`TryReadBuffer`, `docs/design/graphics.md:467`), then copies the pixels, removing the row padding: sRGB, premultiplied, as the target holds them. A device loss first makes it `Lost`. Writing a file is the caller's: Rendering2D encodes no image format (BRUTAL's `Stb.WritePng` is a binding that only backends may use). A host's capture key or the editor encodes the bytes and writes the file where it chooses, typically under `user://`, the per-user writable root the Runtime mounts (`EngineContext.Files`).

## 7. World extract, culling and interpolation

The frame packet, which a game fills itself or the extractor fills from a world:

```csharp
public sealed record FramePacket2DOptions
{
    public INativeAllocator? Allocator { get; init; }    // null: a HeapAllocator; not owned
    public int InitialCapacity { get; init; } = 1024;    // 1..MaxCapacity entries
    public int MaxCapacity { get; init; } = 1 << 20;     // 1..16,777,216
    public string Name { get; init; } = "Packet";        // 1..64 characters, for messages
}

public sealed class FramePacket2D : IDisposable          // the creating thread only
{
    public FramePacket2D(FramePacket2DOptions options);
    public string Name { get; }
    public int Count { get; }
    public int Capacity { get; }
    public ReadOnlySpan<Sprite2D> Sprites { get; }       // valid until the next change
    public int RetainedCount { get; }
    public void Clear();
    public void Add(in Sprite2D sprite);
    public Span<Sprite2D> Append(int count);             // count new default entries to fill; valid until the next change
    public void AddRetained(RetainedBatch2D batch, in RetainedDraw2D draw);   // section 8
    public void Dispose();
}
```

- A packet is unmanaged memory from its allocator. It grows by doubling up to `MaxCapacity`, unmanaged only, so growth allocates no managed bytes; past it `Add`, `Append` and `AddRetained` throw `InvalidOperationException` naming the packet and the option. Packets aren't reset by the renderer: whoever fills one clears it, so a packet can also be kept and drawn unchanged for many frames (a static UI layer).

The ECS part, in `BrutalEngine.Rendering2D.Extract`: the only Rendering2D namespace that references World.

```csharp
namespace BrutalEngine.Rendering2D.Extract;

[Component]
public partial struct SpriteRenderer2D                   // 48 bytes; serialised in scenes (ADR-0022)
{
    public AssetRef<SpriteAtlas> Atlas;                  // with Region; or none
    public AssetRef<TextureAsset> Texture;               // the whole texture, when Atlas is none
    public SpriteRegionKey Region;
    public uint Color;                                   // 0xRRGGBBAA, sRGB, straight alpha
    public SpriteFlags Flags;
    public RenderLayer Layer;
    public short Order;
    public MaterialHandle Material;
}

[Component]
public partial struct InterpolatedTransform2D            // opt-in: interpolate this entity between fixed steps
{
    public Matrix3x2 Previous;                           // the world matrix before the last fixed step
}

public sealed record SpriteExtractorOptions
{
    public required EcsWorld World { get; init; }
    public required AssetDatabase Assets { get; init; }
    public float PixelsPerUnit { get; init; } = 1;       // texels per world unit, > 0
}

public sealed class SpriteExtractor : IDisposable        // one per world; the world's owner thread
{
    public SpriteExtractor(SpriteExtractorOptions options);
    public EcsWorld World { get; }
    public int Unresolved { get; }                       // sprites the last Extract skipped (section 12)
    public int Extract(FramePacket2D packet, float alpha);   // appends; returns the entries added
    public void Dispose();
}

public sealed class TransformHistorySystem : ISystem     // first in FixedUpdate
{
    public const string SystemName = "Rendering2D.TransformHistory";
    public void Configure(SystemBuilder builder);
    public void Run(in SystemContext context);
}
```

- **The query** (built at construction, disposed by `Dispose`): `Read<WorldTransform2D>`, `Read<SpriteRenderer2D>`, `OptionalRead<InterpolatedTransform2D>` (`docs/design/world.md:427-439`, section 5's builder). Per chunk it resolves each sprite's atlas or texture with `AssetDatabase.TryGet(reference, out asset)` (one hash lookup, no reference taken, [asset note, section 3](assets.md#3-the-database)), caching the last id and region key so runs of equal sprites cost one lookup, then writes the entry with `CreateSprite`'s rules plus the component's colour, flags, layer, order, material and `PickId = entity.RawValue`. A whole-texture sprite has its pivot at the centre. The extractor holds no asset reference: the scene's load group keeps the assets alive.
- **Interpolation.** `TransformSystem` runs once, last in `PostUpdate` (`docs/design/world.md:449`), and "interpolation between fixed steps belongs to the Runtime and renderer" (`docs/design/world.md:456`). An entity that opts in with `InterpolatedTransform2D` is drawn at `Lerp(Previous, WorldTransform2D.Matrix, alpha)` (element-wise; `alpha` is `FrameContext.Timing.Alpha`, `docs/design/runtime.md:347`). `TransformHistorySystem`, which the game adds first to `FixedUpdate`, writes `Previous = WorldTransform2D.Matrix` for those entities before each step. With 0 or 1 fixed steps per frame (the 60 Hz default on a 60 Hz or faster display) this is exactly the last two fixed states. With 2 or more, `WorldTransform2D` is propagated once per frame, so `Previous` is the state before the frame's first step: motion is still continuous but spans those steps; a game that needs it exact adds a `TransformSystem` to `FixedUpdate`, which the world note allows (`docs/design/world.md:449`). Element-wise interpolation shrinks a sprite slightly mid-rotation (by `1 - cos(θ / 2)` at a per-step turn of θ: under 1 % up to 15°). To teleport, set `Previous` to the new matrix.
- **Culling** is per view in `Prepare`, not in the extract: an entry is drawn when the AABB of its transformed quad (`Rect2D.Transform`) intersects the camera's `VisibleBounds`, so one packet serves every camera.
- **Static chunks aren't skipped.** The packet is rebuilt every frame, so the extract reads every sprite, at a copy's cost (88 bytes each); `Changed<T>` filters aren't used, because a skipped chunk would leave its sprites out of the packet. Content that is large and static (tile layers, backgrounds) uses retained batches (section 8), which upload only when changed.
- **Main thread in M2.** Extract, culling, sorting and planning run on the main thread: the engine has no job system until World's parallel schedules exist, and SpriteStress's whole 100,000-sprite frame measured a CPU median of 0.818 ms against the 8.3 ms budget ([roadmap M1](../09-roadmap.md#m1-core-runtime-and-renderer-02)). The benchmark of section 13 measures the added sort and planning; moving culling and instance writing to workers is internal (the graphics note already lets workers write transient memory the main thread allocated, `docs/design/graphics.md:814`).

### Several worlds

The renderer draws any number of worlds in a frame without shared mutable state between them: each world has its own extractor (its query and caches) and fills its own packet, and each view names the packet it draws. In the editor the edit world fills one packet drawn by the Scene view and the play world another drawn by the Game view; Stop disposes the play world's extractor and packet and nothing of the edit world's changes. The renderer keeps no per-world state: its per-frame scratch is reset for each view.

## 8. Retained batches for Tilemaps

```csharp
public sealed record RetainedBatch2DOptions
{
    public required int Capacity { get; init; }          // instances, 1..65,536
    public string? DebugName { get; init; }
}

public sealed class RetainedBatch2D : IDisposable        // owner thread; owned by the caller of CreateRetainedBatch
{
    public int Capacity { get; }
    public int Count { get; }
    public Rect2D LocalBounds { get; }                   // batch space: the union of the instances' quads
    public bool IsDirty { get; }                         // changed since its last upload
    public void SetInstances(ReadOnlySpan<Sprite2D> instances);   // Transform, Quad, Uv, Color, Flags, MaterialData
    public void SetInstance(int index, in Sprite2D instance);      // index < Count
    public void Dispose();
}

public readonly record struct RetainedDraw2D
{
    public required TextureViewHandle Texture { get; init; }   // every instance's texture: the current page view
    public Matrix3x2 Transform { get; init; }                   // batch space to world
    public RenderLayer Layer { get; init; }
    public short Order { get; init; }
    public uint Color { get; init; }                            // multiplies every instance; 0 is read as white
    public MaterialHandle Material { get; init; }
    public ulong PickId { get; init; }
}
```

- **A retained batch** is a GPU buffer (`GpuOnly`, `Vertex | CopyDestination`) of up to `Capacity` instances in section 4's layout, with an unmanaged CPU copy. `SetInstances` and `SetInstance` write the CPU copy (instances in batch space; texture, layer, order and material come from each draw) and widen a dirty range. At the next `Record` that draws it, the dirty range goes up with one `WriteBuffer` (`docs/design/graphics.md:398`), which lands before the frame's passes (`docs/design/graphics.md:462`); an unchanged batch uploads nothing. So a Tilemaps chunk is uploaded once and again only when edited, whether or not it is drawn every frame.
- **Drawing.** `FramePacket2D.AddRetained` adds the draw as one packet entry with one sort key, built like a sprite's from its layer, order, texture and material, and, in a `YSort` layer, its transform's translation y. A tile layer therefore sorts against sprite layers by `RenderLayer` and `Order` like any sprite; tiles that must y-sort one by one against characters (tall trees) are emitted as sprites, not retained (#291 decides which). In sorted order the planner closes the current batch, binds the retained buffer, pushes the draw's transform as the model matrix (snapped in PixelPerfect) and its colour, and draws all `Count` instances in one call.
- **Culling** is per view, by `Rect2D.Transform(LocalBounds, Transform)` against `VisibleBounds`; a culled draw isn't recorded or uploaded.
- **What Tilemaps consumes:** one retained batch per chunk, created at load (allocates), edited with `SetInstance`, drawn with `AddRetained` each frame from its extract, texture from the tileset's atlas page (`SpriteAtlas.GetPage`), and `Pick` for chunk-level picking (the tile under the pointer is Tilemaps' own lookup). Animated tiles are #291's choice: rewriting instances (`SetInstance`), or #293's `MaterialData`. Nothing in this section changes for #291.

