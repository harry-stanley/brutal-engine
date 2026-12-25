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
    public TextureViewHandle PlaceholderTexture { get; }         // 8x8 magenta and black checker, for unresolved sprites (section 7)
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

- `Create` validates the options (`ArgumentNullException`, `ArgumentOutOfRangeException` naming the option), captures Core's `ThreadAffinity` as the owner thread (it must be the device's thread), allocates the planner's memory from `Allocator` (28 bytes for each of `MaxInstancesPerFrame` sprites and a fixed part) and room for `MaxViews` views, creates the GPU objects of section 10 and registers with the device as an owner. Expected failures are the device's (`Unsupported`, `OutOfMemory`, `Unavailable` on a lost device) and `Unsupported` when `GraphicsLimits.MaxPushConstantBytes` is below the 64 bytes section 4 pushes. It is all or nothing: a failure destroys what was created and frees the scratch.
- The camera, view, sprite and packet types are in sections 2, 3 and 6; atlases in section 5; the extract in section 7; retained batches in section 8; hooks in section 9. Sort keys are internal: section 3 gives their layout.

Identity types shared by every section:

```csharp
public readonly record struct Rect2D(float X, float Y, float Width, float Height)   // y-down: (X, Y) is the top-left
{
    public float MaxX { get; }                    // X + Width
    public float MaxY { get; }
    public bool IsEmpty { get; }                  // Width <= 0 or Height <= 0
    public bool Contains(Vector2 point);          // min inclusive, max exclusive
    public bool Intersects(in Rect2D other);       // false when any compared value is NaN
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

- Values: immutable, any thread, no allocation. `RenderLayer` is one byte in a sprite. **Layer names** are project data: `brutal.project.json` gains `renderLayers`, an array of 1 to 64 unique names (`[A-Za-z0-9 ._-]{1,32}`, the index is the id, default `["Default"]`), arriving in M3 with the project file's format version 2 and `startScene` (`docs/design/project.md:114`; [project note, schema](project.md#schema)), so M2 games name their layers in code. The editor's layer pickers read it; the renderer knows only ids, so a game without a project file names its layers in code too. `MaterialHandle` is 4 bytes; #293 adds its creation and everything else, and the built-in material is `default`, so this note's API needs nothing from #293.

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
    public Vector2 SubpixelOffset { get; init; }    // PixelPerfect with smoothing: virtual pixels, each in [-0.5, 0.5]
}

public readonly record struct CameraFollowSettings(float HalfLife, Vector2 DeadZone)   // seconds > 0; world units >= 0
{
    public Vector2 Follow(Vector2 position, Vector2 target, float deltaSeconds);
}
```

- **Cameras are data the game sets**; `ComputeView` is a pure function of a camera, the target's size in pixels and the view's normalised viewport (section 6). It is what `Prepare` calls, and what tests, picking and editor tools call directly. Any thread, no allocation. Invalid input throws `ArgumentException` naming the field: a target below 1 pixel, a non-finite value (in `Limits` too, whether or not they are empty), `Zoom <= 0`, a non-zero `Rotation` in `Screen` or `PixelPerfect`, a `PixelPerfect` `ReferenceSize` that isn't whole numbers in 1..8,192 or a `PixelsPerUnit <= 0`, an HD `ReferenceSize` not positive, a viewport outside 0..1.
- **The area.** The view's area is the normalised viewport times the target size, each edge rounded to the nearest pixel, halves away from zero (`x0 = round(nx * W)`, `x1 = round((nx + nw) * W)`), so two views that share an edge share it exactly; an empty viewport is the whole target. A view left with no pixel along an axis shows nothing: its bounds are empty, and it is kept with nothing to draw.
- **Screen**: one world unit is `Zoom` pixels, `Position` is the area's top-left in world units. It is the mode for UI and editor overlays: `Zoom = IWindow.DisplayScale` lays out in content units, the platform note's single scale from pixels (`docs/design/platform.md:125`).
- **HD modes** are resolution-independent: `ReferenceSize / Zoom` world units are what the area must show, `s = min(Aw / Rw, Ah / Rh) * Zoom` pixels per unit (HdCrop uses `max`). **HdLetterbox** draws an `Rw * s / Zoom` by `Rh * s / Zoom` pixel rectangle, rounded, centred in the area, and leaves bars; **HdCrop** fills the area and cuts the longer side off; **HdExpand** fills the area and shows more world along the longer side, so nothing is cut and there are no bars.
- **PixelPerfect** renders into a virtual target of `ReferenceSize` pixels (`VirtualWidth` x `VirtualHeight`) at `PixelsPerUnit * Zoom` virtual pixels per unit, then upscales it in a second pass (section 6). The scale is chosen from the target's **pixel** size: `n = min(floor(Aw / Vw), floor(Ah / Vh))`. With `n >= 1` the drawn rectangle is `n * Vw` by `n * Vh` pixels at `(Ax + floor((Aw - n * Vw) / 2), Ay + floor((Ah - n * Vh) / 2))`, with letterbox bars around it. With `n = 0` (an area smaller than the virtual resolution, such as a small editor panel) the factor is the fraction `min(Aw / Vw, Ah / Vh)`, the rectangle is rounded and centred, and the image is no longer pixel-exact; the rounding can then make the scales along the two axes differ. A window at 200 % display scale has twice the pixels, so it simply gets twice the integer scale: DPI needs no rule of its own.
- **Snapping** (PixelPerfect): the camera position is rounded to the nearest virtual pixel (`round(p * k) / k`, halves away from zero, `k` the virtual pixels per unit) before the view is computed, and the corner a sprite's quad starts at (row 2 of its instance, section 4) and a retained draw's translation are rounded the same way when the instances are written, so sprites never shimmer against each other. Rotated or fractionally scaled sprites still rasterise at the virtual resolution with nearest sampling. **Sub-pixel camera smoothing** (`SubpixelSmoothing`): the camera's rounding remainder `r` (virtual pixels, each component in [-0.5, 0.5], both ends included because halves round away from zero) becomes `SubpixelOffset`; the virtual target is 2 pixels larger per axis, and the upscale samples the centred `Vw` x `Vh` window shifted by `r`, so a slow camera pans smoothly at the output resolution while the scene stays on its pixel grid. `VisibleBounds` and `WorldToClip` cover the whole virtual target, the extra pixels included, while `WorldToPixels` follows the shown window.
- **Limits** are applied before snapping: `Position` is moved the least distance that keeps the shown window inside `Limits`; an axis on which it is larger than the limits is centred on them. The extra pixels of `SubpixelSmoothing` don't count, so smoothing doesn't change where the camera stops. Empty limits mean none.
- **Follow** is a helper, not renderer state: `CameraFollowSettings.Follow` moves `position` towards `target` once the target leaves the dead zone (a half-extent box around the position), by exponential smoothing that is frame-rate independent: `p' = t' + (p - t') * 2^(-dt / HalfLife)`, `t'` the nearest point to the target with it on the dead zone's edge. Invalid settings (a `HalfLife` that isn't finite and above 0, a negative or non-finite `DeadZone`) or a negative `deltaSeconds` throw `ArgumentOutOfRangeException`. Pure, any thread.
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
| 41-10 | third | by the layer's `LayerSortMode`: `Batched`: `(materialSlot << 16) \| textureSlot`; `YSort`: the order-preserving bits of the pivot's world y (`Transform.M32`, with -0.0 made +0.0 by `y + 0f`; then `(bits & 0x8000_0000) == 0 ? bits ^ 0x8000_0000 : ~bits`); `Submission`: 0 |
| 9-0 | reserved | 0; the UI core's clip id (section "What the UI core needs") |

- Texture and material slots are dense per-frame ids given in first-seen packet order (a per-frame table in the planner's scratch, cleared once per frame and shared by its views in drawing order), so `Batched` groups equal textures within a layer and order without depending on handle values. `YSort` draws larger y (lower on screen) later, so it lands in front. The sign-bit test orders every negative y below every positive one, and making -0.0 into +0.0 first gives the two zeros one key, as the reference sort's float comparison does. A NaN y is culled before it reaches a key: a NaN in an entry's transform makes its bounds NaN, which intersect no view's bounds (`Rect2D.Intersects` is false), so the entry is culled in every view. `Submission` is the painter's order the UI core needs. Each layer's mode defaults to `Batched` and is set with `SetLayerSort` (owner thread, takes effect at the next `Prepare`).
- **The slot limit.** Slots are 16 bits, 65,536 values: the first 65,535 distinct textures of a frame get slots 0 to 65,534, and every later one shares slot 65,535 (the same for materials). Batches break on the real texture and material, never on the slot, so a frame with more than 65,535 distinct textures still draws correctly; only the grouping of the shared slot's textures within a layer and order is lost.
- **Sorting** is a stable LSD radix sort of (key, packet index) pairs, 16 bits per pass, skipping passes whose 16 bits are equal in every key, in the planner's scratch: no allocation, no comparison callbacks. Each pass clears and sums 65,536 counters however few the sprites, which adds up over many small views, so up to 64 pairs go through a stable insertion sort instead, with the same result.
- **Transparency without a depth buffer.** There is no depth buffer: every sprite is blended with `BlendState.PremultipliedAlpha` (`docs/design/graphics.md:549`) in key order, back to front (the painter's algorithm), so overlapping translucent sprites are always right and the order is the key's. An opaque front-to-back pass with depth is a later optimisation behind the same API; it would change no result.

## 4. Batching and the instanced path

**One instance per sprite, 48 bytes**, in the vertex buffer of an instance-rate binding (`VertexStepMode.Instance`, `docs/design/graphics.md:562`):

| Offset | Format | Location | Content |
|-------:|--------|---------:|---------|
| 0 | `Float32x2` | 0 | row 0 of the quad matrix `Q * F * Transform` (`Q` maps the unit square onto `Quad`, `F` the flips) |
| 8 | `Float32x2` | 1 | row 1 |
| 16 | `Float32x2` | 2 | row 2: the corner the quad starts at (its `Quad.X`, `Quad.Y` after the flips, transformed), the point that snaps in PixelPerfect (section 2) |
| 24 | `Float32x4` | 3 | `Uv`: U0, V0, U1, V1 |
| 40 | `Unorm8x4` | 4 | `Color`, read in memory order as (A, B, G, R), as SpriteStress does (`samples/SpriteStress/Shaders/sprite.slang:39-40`) |
| 44 | `Uint32` | 5 | `MaterialData`; the built-in pipelines leave this attribute out, because their shader doesn't read it and the validation layer warns about an attribute that no shader reads. The stride is 48 bytes either way |

- The vertex shader makes the quad's six corners from the vertex index (no corner buffer), as SpriteStress's does (`samples/SpriteStress/Shaders/sprite.slang:62-66`): corner `c` in the unit square goes to `c.x * row0 + c.y * row1 + row2`, then through the push constants' model and view matrices; its texture coordinate is `(lerp(U0, U1, c.x), lerp(V0, V1, c.y))`.
- **Push constants**, 64 bytes, vertex and fragment stages: the view's `WorldToClip` (24 bytes, declared `float2x3` in Slang as SpriteStress declares its projection, `samples/SpriteStress/Shaders/sprite.slang:8-14`), the draw's model matrix (24; identity for sprites, the retained draw's transform in section 8), and a colour multiplier (16 bytes at offset 48: four floats, linear and premultiplied; white for sprites). It isn't an 8-bit colour, because clearing part of a target draws a quad in the view's `Clear` colour, which must come out as a real clear does. The vertex shader decodes the instance's colour from sRGB, premultiplies it by its alpha and multiplies it with this colour; the fragment shader multiplies the texel with the result. `Create` fails `Unsupported` when the device's `MaxPushConstantBytes` is below 64.
- **The transient instance ring.** At `Record`, each view takes one `AllocateTransient(drawn * 48, TransientUsage.Vertex, ...)` (`src/BrutalEngine.Graphics/PublicAPI.Unshipped.txt:611`; the graphics note names sprite instances as transient data, `docs/design/graphics.md:463`) and writes its instances straight into ring memory in sorted order, gathering from the packet: there is no second copy. 100,000 sprites take 4.8 MB, inside the default 8 MiB `UploadRingBytesPerFrame` (`docs/design/graphics.md:104`); more spills to an overflow block for the frame, which the device counts and logs (`docs/design/graphics.md:466`).
- **What breaks a batch:** a change of texture view, material, or draw kind (a retained draw, section 8), the view (each view is its own pass and allocation), and a render hook between layers (section 9). A layer change alone doesn't: layers only order. Each batch is one `SetBindGroup` (only when the texture changed) and one `Draw(new DrawArguments(6, count, 0, first))` (`docs/design/graphics.md:678`), the vertex buffer bound once per view at the allocation's offset. `first` offsets the instance fetch: Vulkan computes an instance-rate attribute's address from the instance index, which runs from `firstInstance` (Vulkan specification, "Vertex Input Address Calculation", https://docs.vulkan.org/spec/latest/chapters/fxvertex.html). **The largest batch** is a whole view's run of one texture and material: no smaller cap exists, because the instance count is a 32-bit value and every instance is in one allocation.
- **Bind groups per texture**: group 0 holds the sprite texture (binding 0) and the sampler (binding 1), as SpriteStress's layout does (`samples/SpriteStress/Shaders/sprite.slang:24-28`). They are **frame** bind groups (graphics note section 8: created in the frame loop with no managed allocation, `docs/design/graphics.md:619`), one per distinct texture per frame, found again in a table by texture that `Record` empties when it ends, so persistent per-texture state, its lifetime and its device-loss handling don't exist.
- **Planning and recording are split.** `Prepare` is pure CPU work over unmanaged scratch with no device call: check and order the views, then for each compute the camera, cull, build keys, sort and cut batches. Its core is an internal planner tested without a GPU (section 13). The planner's scratch holds one view's plan at a time, so each view's sorted indices and batches are copied into storage for the whole frame: 4 bytes a sprite, 1 MiB at the default limit, where a scratch per view would cost six times as much. A plan holds indices into the packet, so it also keeps the packet's version, an internal counter that `Clear`, `Add`, `Append` and `AddRetained` raise: another version means that the indices no longer name the same entries. `Record` only allocates ring memory, writes the instances and encodes passes and draws.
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
    public bool TryFindMember(AssetId member, out int index);         // an atlas member's own id (below)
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
    public SpriteRegionKind Kind { get; init; }
    public AssetId Member { get; init; }                 // Member regions: the member image's own id; else none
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
public enum SpriteRegionKind { Member = 0, Frame, Slice }

public sealed class SpriteAtlasLoader : IAssetLoader<SpriteAtlas>    // the database's owner thread
{
    public SpriteAtlasLoader();
    public AssetKind Kind { get; }                                    // ATLS
    public AssetLoaderTraits Traits { get; }                          // OwnerThread, Bytes
    public SpriteMemberLookup Members { get; }                        // member id -> atlas id; filled by Load, emptied on unload
    public Result<SpriteAtlas> Load(in AssetLoadContext context);
    public void Release(SpriteAtlas asset, AssetReleaseReason reason); // removes its member entries; the pages are the database's
}

public sealed class SpriteMemberLookup                 // owner thread; owned by its loader
{
    public int Count { get; }                           // member ids of the loaded atlases
    public bool TryFind(AssetId member, out AssetId atlas);           // the atlas's id; resolve it with TryGet
}
```

- **An atlas** is the `ATLS` asset the asset database note reserves for Rendering2D ([asset note, section 1](assets.md#1-identity)), written by #283's `sprite-atlas` and `aseprite` importers. Its pages are `TXTR` assets, listed as the atlas's dependencies, so the database loads them first and the loader reads them with `context.GetDependency<TextureAsset>(id)` ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)). Pages must be `Rgba8UnormSrgb` and premultiplied, which #283's image pipeline writes.
- **`CreateSprite`** returns a sprite of the region at `pixelsPerUnit` texels per world unit: `Texture` the page's view, `Uv` the region's, `Quad = ((OffsetX - Pivot.X) / ppu, (OffsetY - Pivot.Y) / ppu, Texels.Width / ppu, Texels.Height / ppu)`, `Color` white, the rest default. A trimmed region keeps its place in the frame, so trimming never moves a sprite. An out-of-range region throws `ArgumentOutOfRangeException`.
- **Region keys** let scenes refer to a region by name and survive re-packing: the extractor stores keys, not indices (section 7). `TryFindRegion` is a binary search over a key index the loader sorts once; no allocation. FNV-1a 32-bit (offset basis 2166136261, prime 16777619; Fowler, Noll and Vo, IETF `draft-eastlake-fnv`).
- **Atlas members and their ids.** #283's `sprite-atlas` importer records, per region, the member image's own id (`docs/design/asset-pipeline.md:80`, `:397`): "a member's own id names its sprite, not a texture", and the asset database never catalogues it, so `Load` by it is `NotFound`. A region of kind `Member` carries that id in `Member`; Aseprite's `Frame` and `Slice` regions have none (`default`). `SpriteAtlas.TryFindMember` finds a member's region in one atlas (a binary search over an id index the loader sorts once; no allocation).
- **The member lookup** answers which atlas holds a member id, which the database can't. It maps a member id to its atlas's `AssetId`, never to an atlas object, and the caller resolves the live object with `AssetDatabase.TryGet(new AssetRef<SpriteAtlas>(atlas), out a)` and then `a.TryFindMember(member, out region)`: the database's live version is the truth, and the lookup only says where to look. `SpriteAtlasLoader` is an `OwnerThread` loader ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)): its `Load` runs on the owner thread in `ProcessCompletions` or `LoadNow`, parses the payload there (load-time work; atlas payloads are small), and sets `member -> context.Id` for each member it holds. **`Load` only adds or overwrites entries, and `Release` with `Replaced` changes nothing**, so a reload whose result is discarded ("an object the loader returned is released with `Replaced`, and the request goes back on the queue", `docs/design/assets.md:198`) can't remove a live atlas's entries: it wrote the same atlas id, and if the retry then fails the old version stays live and still resolves. An entry left behind by a member that a later version dropped names an atlas whose `TryFindMember` misses, which is a lookup miss. So on hot reload the lookup needs no work beyond the new version's `Load`. `Release` with `Unloaded` or `DatabaseDisposed` removes every entry naming its atlas's id. The lookup also keeps each atlas id's member set from its latest `Load` (dropped on unload), which tells a stale entry from a live duplicate. Two atlases with one member id (an error the cooker reports as `BEC2102`, possible mid-edit in development) log a `Warning` naming both only when both are live and both list it in their latest sets, and the later load's entry wins; when the entry's atlas unloads and another live atlas's set lists the member, the entry re-points to that atlas (the first by id) instead of being removed. **A lookup miss** (`TryFind` false, or the named atlas not loaded or not holding the member) means no loaded atlas holds the id: its atlas isn't loaded yet, or the id isn't a member (a member a definition stops matching becomes a standalone texture with the same id, `docs/design/asset-pipeline.md:80`, which a `Sprite` reference doesn't resolve to); the extractor treats the sprite as unresolved (section 7). `TryFind` allocates nothing; entries are added at load.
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
| then | 64 x RegionCount | Regions | in source order (frames, then slices, then atlas members by name); table below |
| then | 16 x TagCount | Tags | NameOffset `u32`, NameLength `u16`, Direction `u8` (0-3, Aseprite's values), reserved `u8` 0, From `u16`, To `u16` (region indices), Repeat `u16` (0: forever), reserved `u16` 0 |
| then | StringBytes | Strings | UTF-8 names; the payload ends exactly here |

| Region offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 4 | Key | FNV-1a of the name's bytes |
| 4 | 4 | NameOffset | into the string table |
| 8 | 1 | NameLength | `u8`, 1..255 |
| 9 | 1 | Kind | `u8`: 0 an atlas member, 1 an Aseprite frame, 2 an Aseprite slice |
| 10 | 2 | Page | < PageCount |
| 12 | 8 | X, Y, Width, Height | `u16` each, inside the page; Width or Height 0: an empty (fully trimmed) region that draws nothing |
| 20 | 4 | OffsetX, OffsetY | `u16` each; the trimmed rectangle lies inside the source frame |
| 24 | 4 | SourceWidth, SourceHeight | `u16` each, 1..16,384 |
| 28 | 8 | PivotX, PivotY | `f32` each, finite, source-frame texels |
| 36 | 8 | Slice X, Y, Width, Height | `u16` each, inside the source frame; all 0: none |
| 44 | 4 | DurationMs | `u32`; kind 1: 1..2,147,483,647; kinds 0 and 2: 0 |
| 48 | 16 | MemberId | Kind 0: the member's `AssetId` (canonical bytes), non-zero and unique within the atlas; kinds 1 and 2: all zero |

The loader checks, in order, and fails with `InvalidData` naming the field: the length at least 32; version and flags; the counts; the exact total `32 + 24P + 64R + 16T + S`; reserved bytes 0; page by page, its texture's id not none, listed in `context.Dependencies` and no earlier page's, and its width and height 1 to 16,384; then each page's loaded texture, `Rgba8UnormSrgb` and exactly of the page's width and height; then region by region: its kind and page; its rectangle inside the page, also when it is empty; the source frame's sides, and the rectangle at its offset inside the frame; a finite pivot; the slice, for any kind, all 0 or with a width and a height and inside the source frame; the duration that goes with the kind; the name, 1..255 bytes inside the strings and valid UTF-8; `Key` equal to the name's hash; and the member id, non-zero for kind 0 and all zero otherwise. Then over all regions: no two with one key, and after that no two members with one id. The error names the region with the lowest index that repeats an earlier one's value, and the first region with that value. Equal names have equal keys, so this finds shared names, and also two different names with one hash, which 32 bits allow: such an atlas is refused too, because the key couldn't tell the two regions apart. Then tag by tag: its name in the same way, its direction 0-3, `From <= To < RegionCount`, and the reserved fields 0. Two tags may have one name, and a tag may hold regions of any kind. Names are decoded once at load. Names may overlap in the string table, and bytes that no name uses are allowed.

A worked example: one 16 x 16 page and one region `hero`, a 12 x 14 rectangle at (2, 1) in the page, trimmed from a 16 x 16 frame at offset (2, 1), its pivot at the frame's bottom centre (8, 16), no slice, no tags, an atlas member whose id is `3e2a91c4-7b0d-4f52-8a61-b093d417e825`; 124 bytes:

```text
0000  01 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00
0010  04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0020  0f 8f ad 5b d9 cb 46 9f a1 65 70 86 77 28 95 0e
0030  10 00 00 00 10 00 00 00 59 5c 3b 1b 00 00 00 00
0040  04 00 00 00 02 00 01 00 0c 00 0e 00 02 00 01 00
0050  10 00 10 00 00 00 00 41 00 00 80 41 00 00 00 00
0060  00 00 00 00 00 00 00 00 3e 2a 91 c4 7b 0d 4f 52
0070  8a 61 b0 93 d4 17 e8 25 68 65 72 6f
```

The key `0x1B3B5C59` is FNV-1a of `hero`. `CreateSprite(0, 1, Matrix3x2.Identity)` gives `Quad = (-6, -15, 12, 14)` and `Uv = (0.125, 0.0625, 0.75, 0.875)`.

- **Padding and bleeding with nearest sampling.** UVs are the region's exact texel edges; the renderer never insets them. At whole-number scales nearest sampling reads texel centres and never leaves the region; rotation, fractional scales and `Filter.Linear` can read up to half a texel outside, which #283's packer covers with its padding and edge extrusion (defaults 2 and 1 texels). M2 textures have one mip level, so there is no mip bleeding.
- **Hot reload.** A re-imported atlas or page is swapped by the database behind the same handle ([asset note, section 7](assets.md#7-development-mode)); a page swap reloads the atlas, its dependant, so `GetPage` never returns a released texture. The extractor reads the current atlas through the handle every frame and finds regions by member id or key, so a re-packed atlas draws correctly the next frame, and the member lookup follows the swap as above.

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
    // plus ==, != and GetHashCode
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
- **Several cameras and targets in one frame.** `Prepare` orders the views by `Order` (then span index) and `Record` records each as its own render pass, plus an upscale pass for PixelPerfect, in that order. Views can share a target (split screen, a minimap): the first one's `Clear` clears its whole area, bars included, with `LoadOp.Clear` when the area is the whole target and with a clear quad (the `WhiteTexture`, opaque, tinted) otherwise; a view with `Clear = null` loads. A view that samples a render texture must come after the views that draw it: the frame graph orders passes by recording order (`docs/design/graphics.md:708`), and sampling a texture that is the same pass's attachment is refused by the device. Pixels that no view covers, and those of a view without a `Clear`, keep what the target held; on a swapchain image that nothing else drew in this frame, that is undefined. A view with an empty area (its `Viewport` rounds to no pixel) records no pass and counts as drawn.
- **Swapchain targets** take their size from `GetSwapchainInfo` at `Prepare`; `Record` takes the images the host acquired, as `SwapchainFrame2D`s, so a host with several windows (the editor) passes one per swapchain. A swapchain view with no image this frame (`Minimised`, `Skipped`, `SurfaceLost`) is skipped and counted. If an image's size differs from what `Prepare` used (`Recreated`), `Record` prepares that view again first (`Replans`), as a new `Prepare` would plan it, while the other views keep their plans, so a resize never draws one frame at the old size; that frame recreated a swapchain, which the Runtime already marks non-steady.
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

- `RequestCapture` creates a `Readback` buffer (allocates; `LoadTimeWork`) and takes effect at the next `Record`, which copies the target after its views with `CopyTextureToBuffer` (rows padded to 256 bytes, `docs/design/graphics.md:476`). A swapchain image can't be a copy source (its usage is `ColorTarget`, plus `CopyDestination` at most, `docs/design/graphics.md:234`), so a swapchain capture records that target's views a second time into a transient `ColorTarget | CopySource` texture of the same size and copies that. Its first pass clears to transparent black whatever the first view's `Clear`, because a transient texture's first use in a frame can't load (`docs/design/graphics.md:715`); so anything drawn on that swapchain image before the renderer's views isn't in the capture, and neither is the host's debug overlay, recorded after the renderer.
- **It never blocks:** `TryRead` returns false until the device's `CompletedFrameNumber` passes the copy's frame (`TryReadBuffer`, `docs/design/graphics.md:467`), then copies the pixels, removing the row padding: sRGB, premultiplied, as the target holds them. A device loss first makes it `Lost`. Writing a file is the caller's: Rendering2D encodes no image format (BRUTAL's `Stb.WritePng` is a binding that only backends may use). A host's capture key or the editor encodes the bytes and writes the file where it chooses, typically under `user://`, the per-user writable root the Runtime mounts (`EngineContext.Files`).

## 7. World extract, culling and interpolation

The frame packet, which a game fills itself or the extractor fills from a world:

```csharp
public sealed record FramePacket2DOptions
{
    public INativeAllocator? Allocator { get; init; }    // null: a HeapAllocator; not owned
    public int InitialCapacity { get; init; } = 1024;    // 1..MaxCapacity sprites
    public int MaxCapacity { get; init; } = 1 << 20;     // 1..16,777,216 sprites and retained draws together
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

- A packet's sprites are unmanaged memory from its allocator, which grows by doubling, so their growth allocates no managed bytes. Its retained draws refer to their batches, so they are a managed list: room for 16 with the first one, doubled when it's full. `Clear` keeps that room and drops the references, so a frame allocates only when it has more retained draws than any before, and a packet keeps no batch alive that it no longer draws. Sprites and retained draws keep the order they were added in. `MaxCapacity` counts both, `Count`, `Capacity` and `Sprites` only the sprites; past `MaxCapacity` `Add`, `Append` and `AddRetained` throw `InvalidOperationException` naming the packet and the option. Packets aren't reset by the renderer: whoever fills one clears it, so a packet can also be kept and drawn unchanged for many frames (a static UI layer).

The ECS part, in `BrutalEngine.Rendering2D.Extract`: the only Rendering2D namespace that references World.

```csharp
namespace BrutalEngine.Rendering2D.Extract;

[Component]
public partial struct SpriteRenderer2D                   // 80 bytes; serialised in scenes (ADR-0022)
{
    public AssetRef<SpriteAtlas> Atlas;                  // the atlas the scene loads; or none
    public AssetId Sprite;                               // an atlas member's id; or none
    public AssetRef<TextureAsset> Texture;               // the whole texture, when Atlas and Sprite are none
    public SpriteRegionKey Region;                       // a frame or slice by name, when Sprite is none
    public uint Color;                                   // 0xRRGGBBAA, sRGB, straight alpha
    public SpriteFlags Flags;
    public RenderLayer Layer;
    public short Order;
    public uint MaterialData;                            // the sprite's material word (Sprite2D.MaterialData)
    public AssetRef<Material> Material;                  // none: the built-in sprite material (#293)
}

[Component]
public partial struct InterpolatedTransform2D            // opt-in marker (a tag): interpolate this entity between fixed steps
{
}

[Component]
public partial struct TransformHistory2D                 // runtime only: added and removed by TransformHistoryAttachSystem
{
    public Matrix3x2 Previous;                           // the world matrix before the last fixed step
    public bool Written;                                 // false until a fixed step after the add: drawn at WorldTransform2D
}

public sealed record SpriteExtractorOptions
{
    public required EcsWorld World { get; init; }
    public required AssetDatabase Assets { get; init; }
    public float PixelsPerUnit { get; init; } = 1;       // texels per world unit, > 0
    public SpriteMemberLookup? Members { get; init; }    // the atlas loader's; null: Sprite without Atlas is unresolved
    public Renderer2D? Renderer { get; init; }           // its PlaceholderTexture, in development mode; null: none
}

public sealed class SpriteExtractor : IDisposable        // one per world; the world's owner thread
{
    public SpriteExtractor(SpriteExtractorOptions options);
    public EcsWorld World { get; }
    public int Unresolved { get; }                       // sprites the last Extract couldn't resolve (section 12)
    public bool LoggedThisExtract { get; }               // the last Extract logged a warning: the host marks the frame non-steady
    public int Extract(FramePacket2D packet, float alpha);   // appends; returns the entries added
    public void Dispose();
}

public sealed class TransformHistorySystem : ISystem     // FixedUpdate, ordered before any FixedUpdate TransformSystem
{
    public const string SystemName = "Rendering2D.TransformHistory";
    public void Configure(SystemBuilder builder);
    public void Run(in SystemContext context);
}

public sealed class TransformHistoryAttachSystem : ISystem   // PostUpdate; adds and removes TransformHistory2D
{
    public const string SystemName = "Rendering2D.TransformHistoryAttach";
    public void Configure(SystemBuilder builder);
    public void Run(in SystemContext context);
}
```

- **The query** (built at construction, disposed by `Dispose`): `Read<WorldTransform2D>`, `Read<SpriteRenderer2D>`, `OptionalRead<TransformHistory2D>` (`docs/design/world.md:427-439`, section 5's builder). Per chunk it resolves each sprite, caching the last ids and key so runs of equal sprites cost one lookup: with `Sprite` set, through `Atlas` and `SpriteAtlas.TryFindMember`, and when `Atlas` is none, isn't loaded or doesn't hold the member, it falls back to the member lookup (`Members.TryFind`, then `TryGet` and `TryFindMember`); without it, `Atlas` and `Region`, or else `Texture`. Atlases and textures come from `AssetDatabase.TryGet(reference, out asset)` (one hash lookup, no reference taken, [asset note, section 3](assets.md#3-the-database)). It then writes the entry with `CreateSprite`'s rules plus the component's colour, flags, layer, order, `MaterialData` and `PickId = entity.RawValue`, and the material: none is the built-in sprite material (`default`); otherwise `AssetDatabase.TryGet(Material, out material)` through the same per-run cache, writing `material.Handle`. A material that doesn't resolve (missing, failed or still loading) draws the sprite with the built-in sprite material, not the placeholder, and counts it in `Unresolved` ([materials note, section 4](rendering2d-materials.md#loaders)); code-created materials reach sprites through packets (`Sprite2D.Material`). A whole-texture sprite has its pivot at the centre. The extractor holds no asset reference: the scene's load group keeps the assets alive, so a scene refers to a member sprite by `Atlas` (which it loads) and `Sprite` (which survives re-packing and moves). A member moved into another atlas resolves through the fallback while that atlas is loaded; the editor then rewrites the scene's stale `Atlas` (Editor needs). `Sprite` alone resolves only while something else keeps its atlas loaded.
- **Unresolved sprites** (a missing, failed or still-loading asset, an unknown member id or region key) are counted in `Unresolved`; nothing throws. In development builds (`AssetDatabase.IsDevelopmentMode`) with `Renderer` set, each is drawn as the renderer's `PlaceholderTexture` at `16 / PixelsPerUnit` world units square, centred on its transform, so a mistyped name or missing file is visible in a code-first game, and the first time a reference fails the extractor logs a `Warning` naming the entity and the unresolved ids or key, once per reference: a set of 1,024 references allocated at construction remembers them, so steady frames allocate nothing (the frame that logs allocates its message and sets `LoggedThisExtract`; past 1,024 one last warning says that further references aren't logged). Release builds skip and count them, as does any build without `Renderer`.
- **Interpolation.** `TransformSystem` runs once, last in `PostUpdate` (`docs/design/world.md:449`), and "interpolation between fixed steps belongs to the Runtime and renderer" (`docs/design/world.md:456`). An entity whose `TransformHistory2D` is `Written` is drawn at `Lerp(Previous, WorldTransform2D.Matrix, alpha)` (element-wise; `alpha` is `FrameContext.Timing.Alpha`, `docs/design/runtime.md:347`). Before each step `TransformHistorySystem` writes `Previous = WorldTransform2D.Matrix` and `Written = true` for entities with the marker and a history; it adds nothing.
- **The baseline: history only over a written world matrix.** Games spawn `WorldTransform2D` unwritten beside `LocalTransform2D` (`docs/design/world.md:456`), and only a `TransformSystem` writes it, last in `PostUpdate`; a frame runs `FixedUpdate` once per step, then `Update`, then `PostUpdate` (`docs/design/runtime.md:319-324`). So an entity spawned in `IGame.Initialize`, loaded from a scene, or spawned by a fixed step with another step to come meets its next fixed step with an all-zero `WorldTransform2D`. History is therefore never added in `FixedUpdate`: `TransformHistoryAttachSystem` runs in `PostUpdate` and records an `Add` of `TransformHistory2D` (with `Written` false) in its command buffer (`docs/design/world.md:331`) for each entity with the marker but no history yet (spawned with it, given it later with `Add`, or loaded from a scene), and a `Remove` for each history without the marker. The world note pins `TransformSystem` last in `PostUpdate` and refuses a system ordered `After` it (`docs/design/world.md:449`, `docs/design/world.md:565`), so the attach system runs before it, as every `PostUpdate` system does; its buffer is played at the implicit sync point just before `TransformSystem` (`docs/design/world.md:449`), which then writes the entity's world matrix in the same `PostUpdate`. The next fixed step copies that first real matrix into `Previous` and sets `Written`. Until then, the frame of the add and any frames with no step included, the entity is drawn at `WorldTransform2D.Matrix` with no interpolation, so it is never drawn interpolated from an all-zero or stale matrix. The history is a separate, runtime-only component: no author adds it, so scenes hold only the marker and need no rule for skipping fields, and an entity loaded from a scene starts without history. To teleport, set `Previous` to the new matrix, or remove the history. The game adds the attach system to `PostUpdate` with `new SystemOptions { Name = TransformHistoryAttachSystem.SystemName }`.
- **Its place in `FixedUpdate`.** Movers write `LocalTransform2D`; `WorldTransform2D` is "written by the transform system" (`docs/design/world.md:436`), so within `FixedUpdate` the history system reads the same matrix whichever order movers run in. The order that matters is the history system **before any `FixedUpdate` `TransformSystem`** (or other system writing `WorldTransform2D`) the game adds: such a system run first would put the post-step matrix into `Previous`, and the entity would snap from step to step. It is an explicit schedule constraint, not insertion order, which `Build` uses only to break ties (`docs/design/world.md:382`): the game adds the history system with `new SystemOptions { Name = TransformHistorySystem.SystemName }` and gives its `FixedUpdate` `TransformSystem` `After = [TransformHistorySystem.SystemName]` (or names it in the history system's `Before`). The history system's `Configure` declares `Reads<WorldTransform2D>` and `Writes<TransformHistory2D>`, so an unordered `FixedUpdate` `TransformSystem` appears in `ScheduleReport.UnorderedConflicts`.
- **Steps per frame.** With 0 or 1 fixed steps per frame (the 60 Hz default on a 60 Hz or faster display) `Previous` and `WorldTransform2D` are exactly the last two fixed states. With 2 or more, `WorldTransform2D` is propagated once per frame, so `Previous` is the state before the frame's first step: motion is still continuous but spans those steps; a game that needs it exact adds a `TransformSystem` to `FixedUpdate`, which the world note allows (`docs/design/world.md:449`). Element-wise interpolation shrinks a sprite slightly mid-rotation (by `1 - cos(θ / 2)` at a per-step turn of θ: under 1 % up to 15°).
- **Culling** is per view in `Prepare`, not in the extract: an entry is drawn when the AABB of its transformed quad (`Rect2D.Transform`) intersects the camera's `VisibleBounds`, so one packet serves every camera. In `PixelPerfect` the bounds first grow by one virtual pixel on each side, because snapping can move a sprite half a pixel into the view. An entry whose transformed bounds aren't finite (a NaN, an infinity, or a transform so large that they overflow) is culled in every view.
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

- **A retained batch** is a GPU buffer (`GpuOnly`, `Vertex | CopyDestination`) of up to `Capacity` instances in section 4's layout, with an unmanaged CPU copy. `SetInstances` and `SetInstance` write the CPU copy (instances in batch space; texture, layer, order and material come from each draw) and widen a dirty range, which never reaches past `Count`: a new batch and one set to no instances have nothing to upload. An instance whose bounds or texture coordinates aren't finite (the bounds by the rule that culls a sprite, section 7) is refused with an `ArgumentException` that names its place, before anything is written, so one bad tile can't hide its whole batch. `LocalBounds` takes in the corners of every instance, also of one without an area, and is worked out when it's read after a change, so many single edits cost one pass. At the next `Record` that draws it, the dirty range goes up with one `WriteBuffer` (`docs/design/graphics.md:398`), which lands before the frame's passes (`docs/design/graphics.md:462`); an unchanged batch uploads nothing. So a Tilemaps chunk is uploaded once and again only when edited, whether or not it is drawn every frame.
- **Drawing.** `FramePacket2D.AddRetained` adds the draw as one packet entry with one sort key, built like a sprite's from its layer, order, texture and material, and, in a `YSort` layer, its transform's translation y. Entries with equal keys keep the order they were added in, sprites and retained draws alike, so a draw between sprites of one texture splits their batch in two; the instances of both parts still lie side by side in the view's instance memory, and `MaxInstancesPerFrame` counts sprites only. A tile layer therefore sorts against sprite layers by `RenderLayer` and `Order` like any sprite; tiles that must y-sort one by one against characters (tall trees) are emitted as sprites, not retained (#291 decides which). In sorted order the planner closes the current batch, binds the retained buffer, pushes the draw's transform as the model matrix (snapped in PixelPerfect) and its colour, and draws all `Count` instances in one call.
- **Culling** is per view, by `Rect2D.Transform(LocalBounds, Transform)` against the bounds that sprites are culled by (section 7), so a batch without instances, a transform that isn't finite and the zero matrix of a draw that sets none are culled in every view; a culled draw isn't recorded or uploaded.
- **Edits** show at `Record`, which reads the batch: one made after `Prepare` is drawn, but culling used the old bounds, and a batch that was emptied has no draw. All writes of a device frame come before its commands, so when a batch is recorded, edited and recorded again in one frame, both draws show the edit.
- **What Tilemaps consumes:** one retained batch per chunk, created at load (allocates), edited with `SetInstance`, drawn with `AddRetained` each frame from its extract, texture from the tileset's atlas page (`SpriteAtlas.GetPage`), and `Pick` for chunk-level picking (the tile under the pointer is Tilemaps' own lookup). Animated tiles are #291's choice: rewriting instances (`SetInstance`), or #293's `MaterialData`. Nothing in this section changes for #291.

## 9. Host integration

The calls per frame, each on the owner thread, and the Runtime's frame phases they belong to (`IFrameModule`, `docs/design/runtime.md:231-238`):

| Phase | Calls | Notes |
|-------|-------|-------|
| `Extract` | for each world: `packet.Clear()`, `extractor.Extract(packet, frame.Timing.Alpha)`; then the game's own `Add`s | "The only phase that reads the world" (`docs/design/runtime.md:234`) |
| `Prepare` | `renderer.Prepare(views)` | CPU only; no device call |
| `Record` | `renderer.Record(commands, images)` | only with an image, or with render-texture views (below) |
| `EndFrame` | read `renderer.Statistics`; `MarkFrameNonSteady()` when `LoadTimeWork` or the extractor's `LoggedThisExtract` | |

- **Order against other modules.** Rendering2D records in its module's start order; the debug overlay is recorded after every module (`docs/design/runtime.md:269`), so it draws on top. A module that draws into a render texture another module's view samples starts before it (`DependsOn`).
- **Swapchain statuses** (`RenderTarget(AcquireStatus, SwapchainImage)`, `docs/design/runtime.md:352`): with `Acquired` or `Recreated` the module passes `new SwapchainFrame2D(context.Swapchain, target.Image)`; with `Minimised` or `Skipped` it passes none, and render-texture views still draw. Minimised iterations run no `Extract`, `Prepare` or `Record` (`docs/design/runtime.md:360`), so the renderer does nothing then. `Record` returns `Unavailable` on a lost device (encoders record nothing then, `docs/design/graphics.md:772`) and `OutOfMemory` when an instance allocation failed (that view draws nothing this frame); the module logs it, and the host's loss handling follows.
- **The game-side module** until the Runtime installs a 2D renderer by default (the roadmap's M2 defaults are Input, Audio and Assets, `docs/09-roadmap.md:95`):

```csharp
public sealed class Game2DRenderModule(FramePacket2D packet, SpriteExtractor extractor) : EngineModule(new ModuleInfo { Name = "Game.Renderer2D" })
{
    private Renderer2D? _renderer;
    private RenderView2D[] _views = [];
    private LogCategory _log;

    public override Result Start(EngineContext context)
    {
        _log = context.Logger.CreateCategory("Game.Renderer2D");
        Result<Renderer2D> created = Renderer2D.Create(new Renderer2DOptions { Device = context.Graphics!, Logger = context.Logger });
        if (!created.TryGetValue(out _renderer)) return created.Error;
        _views = [new RenderView2D { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(context.Swapchain), Packet = packet }];
        return Result.Success;
    }

    public override void Extract(in FrameContext frame) { packet.Clear(); extractor.Extract(packet, frame.Timing.Alpha); }
    public override void Prepare(in FrameContext frame) => _renderer!.Prepare(_views);
    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        bool image = target.Status is AcquireStatus.Acquired or AcquireStatus.Recreated;
        SwapchainFrame2D swapchainFrame = new(frame.Engine.Swapchain, target.Image);
        if (_renderer!.Record(commands, image ? new ReadOnlySpan<SwapchainFrame2D>(in swapchainFrame) : default).TryGetError(out EngineError error))
        {
            _log.Warning($"2D frame not drawn: {error.Message}");   // allocates only on a failure
        }
    }

    public override void EndFrame(in FrameContext frame) { if (_renderer!.Statistics.LoadTimeWork || extractor.LoggedThisExtract) frame.Engine.MarkFrameNonSteady(); }
    public override void Stop(EngineContext context) => _renderer?.Dispose();
}
```

- Once the Runtime gains a default 2D module (a Runtime issue drafted from the runtime note's revision, after this note's GPU rows), it makes these same calls with its own packet and views, and the game configures it through the Runtime's options hook; this module remains the way to replace it. A host the renderer doesn't own (the editor) makes the same calls in its own loop.

### The render-pass extension point

```csharp
public interface IRenderHook2D
{
    void Record(in RenderHookContext2D context);         // owner thread, inside Record
}

public enum RenderHookPoint { BeforeLayers = 0, AfterLayer, AfterLayers, Overlay }

public sealed class RenderHooks2D                        // owner thread; set up at load time
{
    public RenderHooks2D();
    public int Count { get; }
    public void Add(IRenderHook2D hook, RenderHookPoint point, RenderLayer layer = default);   // layer: AfterLayer only
    public void Remove(IRenderHook2D hook);              // every registration of it
    public void Clear();
}

public readonly ref struct RenderHookContext2D
{
    public CommandList Commands { get; }
    public RenderPassEncoder Pass { get; }               // the view's open pass
    public RenderHookPoint Point { get; }
    public RenderLayer Layer { get; }                    // AfterLayer: the layer just drawn
    public TextureFormat TargetFormat { get; }           // the pass's attachment format, for the hook's pipelines
    public CameraView2D View { get; }                    // the virtual target's at the first three points in PixelPerfect
    public FramePacket2D Packet { get; }
    public long FrameNumber { get; }
    public void PushDebugGroup(DebugLabel label);        // on Pass, counted for this hook call
    public void PopDebugGroup();                         // InvalidOperationException when none of this call's groups is open
}
```

- **A level-3 extension point** ([ADR-0019](../adr/0019-levels-of-control.md)): a game or the editor adds its own drawing at a defined point of a view's frame: `BeforeLayers` (after the clear), `AfterLayer` (after the last batch of one layer, which closes the batch there), `AfterLayers`, and `Overlay`, in the final target at its full resolution (after the upscale in PixelPerfect: the editor's gizmo and selection pass, #293's shapes). Hooks of one point run in `Add` order. A view's `Hooks` names its set, so the editor's gizmo hook runs only in the Scene view.
- **The contract.** The hook records into the open pass with its own pipelines (made for `TargetFormat`), bind groups (frame groups for per-frame data), viewport and scissor, and may allocate transient memory through `Commands`; it must not end the pass (the renderer's next encoder call then throws `InvalidOperationException`) or begin another. **Debug groups** go through the context's `PushDebugGroup` and `PopDebugGroup`, which call the pass encoder's and count them; the raw encoder's debug groups are not allowed in hooks, because the renderer can't see their depth and `End` throws while a pass has an open group (`src/BrutalEngine.Graphics/Recording/EncodingState.cs:458-461`; "groups an encoder opens close before its `End`", `docs/design/graphics.md:688`). A hook returns with its count back at zero, or `Record` throws `InvalidOperationException` naming the hook. Frame groups on `Commands` can't be opened from a hook: `CommandList.PushDebugGroup` throws while a pass is open (`src/BrutalEngine.Graphics/Recording/EncodingState.cs:384-386`), so a hook can't leave the frame unbalanced either (`src/BrutalEngine.Graphics/Recording/EncodingState.cs:105`). After it returns, the renderer sets its own pipeline, bind group, vertex buffer, viewport and scissor again before its next draw. It is called every frame, so it must allocate nothing in steady frames (ADR-0019, decision 6). **An exception from a hook** propagates out of `Record` after `Record`, in a `finally`, pops what remains of the hook's counted groups, then its own pass-encoder debug groups (the renderer opens no `Commands` group around a view, because a frame group can't be popped while a pass is open, `src/BrutalEngine.Graphics/Recording/EncodingState.cs:423-425`), and ends the view's open pass, so the command list holds no open pass or group and `SubmitFrame` accepts it (`docs/design/graphics.md:684`): a host that survives game-code exceptions (the editor during Play, [ADR-0020](../adr/0020-editor-before-1-0.md)) can still submit the frame, with the views recorded so far. Under `GameHost` the exception reaches `Execute`'s catch and ends the run as a crash, with no further GPU call and no submit (`docs/design/runtime.md:461-462`). Hooks are game types: a host clears them (`Clear`) before game code reloads ([ADR-0021](../adr/0021-reload-game-code.md)). **A full-screen effect** uses today's API: one view draws the scene into a `RenderTexture2D`, and a later view on the final target runs a `BeforeLayers` hook that draws that texture with the game's own pipeline and a frame bind group. The frame graph derives the sampled read from the bind group (`docs/design/graphics.md:701`) and orders the passes by recording order (`docs/design/graphics.md:708`), so no hook outside a pass is needed. Multi-pass chains inside one view and compute passes are M6's work on the frame graph.

## 10. GPU resources and device loss

**What `Create` makes** (all destroyed by `Dispose`): the sprite shader's two modules (`src/BrutalEngine.Rendering2D/Shaders/sprite2d.slang`, its `shaders.cook.json` and SPIR-V committed beside it and embedded, re-cooked by CI's cook job, `.github/workflows/ci.yml:267-269`), one bind group layout (texture, sampler), one pipeline layout (that group, 64 bytes of push constants), a nearest and a linear clamp-to-edge sampler, the 1 x 1 white texture and the 8 x 8 placeholder, and pipelines for each sRGB target format (`Rgba8UnormSrgb`, `Bgra8UnormSrgb`): the sprite pipeline (premultiplied alpha) and the opaque pipeline (no blend: upscale and clear quads). Formats are baked into pipelines (`docs/design/graphics.md:566`), and those are the only formats a view may target (section 6), so no pipeline is ever made on first use by this note; #293's materials make theirs on first use of a format. Render textures, retained batches' buffers and capture buffers are made by their calls.

- **Device loss.** `Create` registers an internal `IGpuResourceOwner` (`docs/design/graphics.md:765-769`) with `RegisterOwner` (`docs/design/graphics.md:749`), as the graphics note expects of "the sprite renderer" (`docs/design/graphics.md:782`); `Dispose` disposes the registration. `OnDeviceLost` drops every handle without a device call: the objects above, every render texture's texture, every retained batch's buffer, and pending captures (`Lost`). `OnDeviceRecreated` makes them again in creation order: the objects of `Create`, each render texture at its size (`Version` + 1, contents undefined until a view clears it), each retained batch's buffer, re-uploaded whole from its CPU copy at the next `Record`. The first failure is returned and `Recover` treats it as fatal (`docs/design/graphics.md:774`). The retained batches have one owner together, a list the renderer registers with its first batch, behind its own objects: `Recover` looks up each owner in a list, so an owner for every batch would cost the square of a large map's chunks. Until `Recover` calls the owners, the device still counts the buffers of a lost device, so a batch disposed before that destroys its buffer, as the renderer does its objects; one disposed between that and its new buffer makes no device call.
- **The asset database's owner** recreates textures and reloads the atlases that depend on them ([asset note, section 9](assets.md#9-gpu-resources-and-audio)). The renderer holds no texture of an asset across frames (sprites carry views in packets, bind groups are per frame), so the two owners' order doesn't matter. Packets filled before the loss hold stale views; the extract refills them every frame from the reloaded assets, and a game that keeps a packet across frames refills it after the database's `Reloaded` event with `DeviceRecreated`. A stale view reaching `Record` throws the device's `StaleHandleException`.

## 11. Threading, ownership and allocation

**Threads.** `Renderer2D` and everything it creates (`RenderTexture2D`, `RetainedBatch2D`, `ScreenCapture2D`, `RenderHooks2D`) are owner-thread only, the device's thread: every member checks `ThreadAffinity` in every build and throws `WrongThreadException` naming the API, as Graphics does. A `FramePacket2D` belongs to the thread that created it (checked the same way), the main thread in a host, where the extract runs. No Rendering2D type starts a thread in M2.

| Type | Threads | Ownership | Allocation |
|------|---------|-----------|------------|
| `Camera2D`, `CameraView2D`, `Rect2D`, `TexelRect`, `RenderLayer`, `MaterialHandle`, `Sprite2D`, `SpriteRegion`, `SpriteRegionKey`, `SpriteTag`, `RenderView2D`, `RenderTarget2D`, `RetainedDraw2D`, `SwapchainFrame2D`, `PickHit2D`, `Renderer2DStatistics`, `CameraFollowSettings`, the enums | any (values) | values | none; `ComputeView` and `Follow` allocate nothing |
| Options records | any (immutable) | the caller's | at creation |
| `Renderer2D` | owner thread | the caller of `Create`; it owns its GPU objects and scratch | below |
| `RenderTexture2D`, `RetainedBatch2D`, `ScreenCapture2D` | owner thread | the caller of the creating call; disposing the renderer disposes them | creation, `Resize` |
| `FramePacket2D` | its creating thread | the caller | creation and growth: unmanaged for sprites, managed for retained draws |
| `SpriteAtlas` | any (immutable) | the asset database's | at load |
| `SpriteAtlasLoader`, `SpriteMemberLookup` | the database's owner thread | the caller registers the loader; the loader owns its lookup | entries at load; `TryFind` none |
| `SpriteExtractor`, `TransformHistorySystem`, `TransformHistoryAttachSystem`, `TransformHistory2D` | the world's owner thread | the caller; the schedule holds the system | creation |
| `RenderHooks2D`, hooks | owner thread | the caller's; the view only names them | `Add` |

**Zero managed bytes per steady frame at 100,000 sprites.** These allocate nothing (a test measures each across 1,000 frames): `Prepare`, `Record` (after the first frame in each frame slot), `Pick`, `Statistics`, `ComputeView`, `FramePacket2D.Clear`, `Add`, `Append` and `AddRetained` within capacity, `SpriteExtractor.Extract`, `TransformHistorySystem.Run`, `TransformHistoryAttachSystem.Run` (its adds reuse an existing archetype after the first), `RetainedBatch2D.SetInstance` and `SetInstances` (they copy into memory reserved at creation), `SpriteAtlas` lookups, `SpriteMemberLookup.TryFind`, `SpriteRegionKey.FromName`, `ScreenCapture2D.TryRead`, every hook context member. **These allocate** and belong to load time: `Create`, `CreateRenderTexture`, `Resize`, `CreateRetainedBatch`, `RequestCapture`, the extractor's and packet's construction, atlas loads (and their lookup entries), the extractor's first warning for each unresolved reference, `RenderHooks2D.Add`, and inside `Record` the device's first transient allocation in each frame slot (it makes the slot's upload ring, as SpriteStress found, `samples/SpriteStress/Rendering/SpriteRenderer.cs:43-47`), a new size of virtual target, and a frame bind-group pool's growth; `Record` reports those in `LoadTimeWork`. The growth of the planner and of a packet's sprites is unmanaged only, that of its retained draws managed (section 7).

**Unmanaged memory** (packets, the planner's keys, indices and texture tables, retained batches' CPU copies) comes from the given `INativeAllocator`; tests pass a `TrackingAllocator` and call `ThrowIfLeaks()` after disposing.

## 12. Failure modes

| Failure | Result |
|---------|--------|
| The device can't create an object; push constants under 64 bytes; a lost device at creation | `Create`, `CreateRenderTexture`, `Resize`, `CreateRetainedBatch`, `RequestCapture`: `Unsupported`, `OutOfMemory`, `Unavailable`; all or nothing |
| An instance allocation or the upload of a retained batch fails in `Record` | The device's error, `OutOfMemory` for example: that view draws nothing this frame; the rest record. The batch stays dirty, so the next `Record` that draws it uploads it; batches uploaded before the failure stay clean |
| The device is lost during a frame | `Record` returns `Unavailable`; recovery recreates everything (section 10); a failed recreation is returned to `Recover` (fatal) |
| An atlas payload breaks a rule of section 5 | The loader's `InvalidData` naming the field; a newer version `Unsupported`; the asset is `Failed` |
| A sprite's atlas, texture, member id or region doesn't resolve (missing, failed, still loading, a lookup miss, no such key) | Counted in `Unresolved`; nothing throws. Development builds draw the placeholder and warn once per reference; release builds skip it. The editor shows the reference as missing |
| Two loaded atlases claim one member id | The later load's entry wins; a `Warning` names both |
| A hook throws | `Record` ends the open pass, then rethrows (section 9) |
| More than `MaxInstancesPerFrame` drawn, more than `MaxViews` views, a packet past `MaxCapacity` | `InvalidOperationException` naming the option |
| An invalid camera; a viewport outside 0..1; a view without a packet or target; a render texture of another renderer; a `Unorm` swapchain | `ArgumentException` naming the view and field ("views[2]: ..."); `InvalidOperationException` for the swapchain format |
| Several invalid views | The first one given, whatever its `Order`: all are checked, in the order given, before the first is planned. After a failed `Prepare` there is no plan |
| A packet entry, drawn or not, with a material handle that isn't live | `StaleHandleException` naming the view, the packet and the entry; until materials exist, every handle but `default` |
| A retained draw, drawn or not, whose batch was disposed after `AddRetained` | `Prepare` throws `ObjectDisposedException` naming the view, the packet and the draw; there is no plan. Disposed after `Prepare`, `Record` throws it before the first pass, naming the packet and the draw |
| A retained draw, drawn or not, whose batch another renderer made | `Prepare` throws `ArgumentException` naming the view, the packet and the draw, after all its other checks; there is no plan |
| A retained draw, drawn or not, whose batch has no buffer, because the last recovery of the device hasn't made it | `Record` throws `ArgumentException` naming the packet and the draw, before the first pass; it looks at each draw right after its look for a disposed batch. While the device is lost, `Record` returns `Unavailable` instead. The next recovery that succeeds makes the buffer |
| `Record` without a `Prepare` in the open frame, twice in a frame, or with a stale `CommandList` | `InvalidOperationException` (the device's own checks for the list) |
| A stale texture view in a packet or draw | The device's `StaleHandleException` at the bind group |
| Wrong thread; use after `Dispose`; a region index out of range | `WrongThreadException`; `ObjectDisposedException`; `ArgumentOutOfRangeException` |

## 13. Testing

In `tests/BrutalEngine.Rendering2D.Tests` and `tests/BrutalEngine.Rendering2D.Golden` (`docs/04-repo-layout.md:58`), on Windows and Linux CI.

- **Pure unit and property tests** (no GPU): `ComputeView` for every mode against hand-computed matrices and rectangles, including odd remainders, `n = 0`, 200 % pixel sizes, limits smaller and larger than the view, snapping and the smoothing offset; `Follow` against its formula; `Rect2D.Transform`; `Rect2D.Intersects` with NaN in each compared value (false); the key layout field by field; the planner's order against a reference sort written separately (CsCheck: random packets, layers and modes; ties keep packet order; the result is the same for every run; y values include NaN, -0.0 and +0.0, subnormals and the infinities, and NaN entries are culled); batch cutting (a texture change, a material change, a retained draw, a hook, never a layer change alone); culling at each edge; instance bytes against section 4's table; atlas payloads: every check of section 5 with one row per field and each side of every limit, and the worked example's 124 bytes as a fixture; member ids (non-zero and unique for members, zero for frames and slices); the member lookup through loads, hot-reload swaps (a member moved between atlases, one removed), a discarded reload followed by a failed retry (the member still resolves to the live first version), unloads, and a lookup miss; a member moved into another atlas resolving through the fallback; `SpriteRegionKey` against published FNV-1a vectors; interpolation for 0, 1 and 2 steps per frame and a teleport; an entity with the `InterpolatedTransform2D` marker spawned in `IGame.Initialize` with one fixed step in the first frame, one spawned in the first step of a 2-step frame, and a scene-loaded entity are each drawn at their written `WorldTransform2D` (never at a lerp from zero), get their history in that frame's `PostUpdate` and interpolate from the next fixed step on; an entity drawn before any fixed step is drawn at its `WorldTransform2D`; a `FixedUpdate` `TransformSystem` added before the history system and ordered after it by `After` interpolates (insertion order alone would run it first and the entity would snap); unresolved sprites drawn as the placeholder and warned once in development mode, skipped in release, with no allocation after the first warning.
- **Growth rows**: a packet and the per-frame texture table each grown well past their initial capacity in one frame, every entry checked.
- **Allocation tests** (`GC.GetAllocatedBytesForCurrentThread`, background GC off in the project): 1,000 steady frames of extract, prepare and record at 100,000 sprites over the conformance device allocate 0 bytes; `LoadTimeWork` is set exactly on the frames section 11 names.
- **GPU tests** (`[Trait("Category", "Gpu")]`, lavapipe in CI, the RTX 2070 SUPER locally, recorded in each PR): one draw per batch and instance data read back; device loss through the device's fault seam, after which render textures, retained batches and the next frame draw again; captures (`Pending` then `Ready`, row padding removed, the first pass cleared when the view loads, `Lost` after a loss); a hook that throws inside its own debug group (pushed through the context), after which `Record` has rethrown the hook's exception, no pass or group is open and `SubmitFrame` succeeds; a hook that returns with a group open, which throws. Each test project keeps at least one test without the trait, because the build-test job runs none of them and a project with nothing to run fails there (`.github/scripts/gpu-tests.sh:16-17`).
- **Golden images** in `tests/BrutalEngine.Rendering2D.Golden`, compared with TestUtilities' `ImageDiff` (`tests/TestUtilities/ImageDiff.cs:24`) as the conformance suite's golden tests do (`tests/BrutalEngine.Graphics.Conformance/Passes/GoldenTests.cs:10-21`): references produced on lavapipe, real GPUs at the wider `ImageDiff.RealGpu` tolerance (docs/05's rule, `docs/05-testing-strategy.md:35`): each camera mode with letterbox bars, pixel-perfect at scales 1 to 3 and below 1, flips and pivots, layer and y-sort order, premultiplied blending over each other and in sRGB, split-screen views, a render texture drawn as a sprite, a retained batch, the overlay hook.
- **The benchmark**: 100,000 moving sprites from four atlases through the extractor, on the reference machine, against the budget (CPU frame at most 8.3 ms, 0 managed bytes over 1,000 frames), beside SpriteStress's numbers.

Mutation self-checks, for example: drop the order field's bias, sort unstably, skip the batch break on a texture change, round snapping towards zero, forget to re-prepare a resized view.

## Levels of control

What each level offers ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`):

- **Use.** `SpriteRenderer2D` components with atlas references set in the editor, a camera, and the 2D module (the game's own until the Runtime installs one, section 9).
- **Configure.** `Renderer2DOptions` (instance budget, views, the sprite filter); each layer's sort mode (`SetLayerSort`); cameras: scaling mode, reference size, zoom, limits, pixel-perfect and smoothing; views: viewports, layers, clear and order; packet capacities; the extractor's pixels per unit.
- **Extend.** These are level-3 extension points, public API under semver, documented and tested (section 13): **render hooks** (`IRenderHook2D`, section 9); **custom materials** through `MaterialHandle` and `MaterialData` (#293); **your own extraction**: any code fills a `FramePacket2D`, with or without a world, and retained batches for static content (section 8); **picking data** through `PickId`.
- **Replace.** Skip `SpriteExtractor` and fill packets yourself, or skip Rendering2D and draw with the render interface in your own frame module, as SpriteStress does. The renderer takes a device, not a host, and every test drives it without `GameHost`, so this level is tested by construction.

## Editor needs

What the editor needs from the 2D renderer ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2):

- **Render-to-texture views.** The Scene and Game views are `RenderTexture2D`s drawn by views and shown in panels, resized with the panel, at the panel's pixel size (section 6).
- **Several worlds.** The edit world and the play world each fill their own packet (section 7, Several worlds); the Scene view draws the edit world's with the editor's camera, and the Game view the play world's with the game's cameras.
- **Picking.** `Pick` returns the entries under a pixel, front to back, with the `PickId` the extractor sets to the entity, so a click in the Scene view selects an entity without a GPU readback. It tests the quad, not alpha:

```csharp
public readonly record struct PickHit2D(ulong PickId, int PacketIndex, RenderLayer Layer);
```

  `Pick` writes the topmost `hits.Length` hits and returns how many entries matched; it allocates nothing.
- **Sprite references by member.** Dropping an atlas member image on a sprite field writes its atlas and its member id (section 7). The atlas comes from `SpriteMemberLookup` when the member's atlas is loaded; otherwise the editor loads the catalogued atlases it doesn't hold (`GetCatalogue`, `docs/design/assets.md:157`, entries of kind `ATLS`) and asks again. Membership is "a function of the files alone" (`docs/design/asset-pipeline.md:80`) and every atlas's output records its members, so the loaded atlases' members are the project's membership; an image none of them holds isn't a member and is dropped as a texture. The inspector shows a sprite whose `Atlas` doesn't hold its `Sprite` but resolves through the fallback, and rewrites `Atlas` to the atlas that does.
- **Gizmos and selection** draw through an `Overlay` hook on the Scene view only (section 9); what they draw is #293's.
- **A host the renderer doesn't own.** The editor creates one renderer for its lifetime and calls `Prepare` and `Record` from its own loop with one `SwapchainFrame2D` per window; nothing in Rendering2D refers to `GameHost`.
- **Inspected and saved data.** `Camera2D` and `SpriteRenderer2D` are unmanaged components with asset references, and `InterpolatedTransform2D` an empty marker, so scenes save them ([ADR-0022](../adr/0022-text-scenes.md)) and the inspector edits them; `TransformHistory2D` is runtime state that no author adds (section 7); layer names are project data (section 1).
- **Game-code reload.** Hooks and materials the game made are game types: the editor clears the hooks and releases those materials before game code reloads ([ADR-0021](../adr/0021-reload-game-code.md)).

## What the UI core needs

The UI core draws through Rendering2D from M3 ([ADR-0024](../adr/0024-ui-core.md): "Rendering2D (M2) must render into any target and draw the core's primitives efficiently"). Requirements only; the UI core's note designs its side:

- **Clipping:** a clip rectangle per draw, as scissor. Not in M2's API: the sort key's 10 reserved bits (section 3) hold a clip id, and a clip change breaks a batch; that is an additive change.
- **Painter's order** within a layer: `LayerSortMode.Submission`.
- **Screen-space views** in content units at any DPI: `CameraScaling.Screen` with `Zoom` set to the window's display scale (section 2).
- **Any target:** windows and render textures (section 6); several OS windows through several `SwapchainFrame2D`s.
- **Solid quads and images:** `WhiteTexture` with a colour, atlas regions; nine-slice data in `SpriteRegion.NineSlice`. Anti-aliased rounded shapes, borders, shadows and text are #293's.
- **No managed allocation** in steady frames (ADR-0024, decision 3): every per-frame call here meets it.

## 14. Issue split

Every row is counted the same way: source with every XML doc section, in units measured on `main`; one `PublicAPI.Unshipped.txt` line per public type and member, compiler-generated record members included; tests at the measured ratio of the row's closest analogue on `main`, plus any fixed part the row names. Project scaffolding has no tests of its own.

| Unit | Lines | Measured on `main` |
|------|------:|--------------------|
| `D`: a data member (property, factory, small method) | 13 | `src/BrutalEngine.Platform/Vfs/VfsPath.cs`: 188 for 14 members |
| `L`: a member with an algorithm or a device call behind it | 24 | `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`: 291 for 12 members |
| `R`: one behaviour or format rule | 24 | `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs`: 307 for its 13 failure kinds |
| `C`: one checked field or limit, with its message | 20 | `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`: 565 for 29 checks |
| `V`: a positional record struct of up to 4 fields | 35 | `src/BrutalEngine.Platform/MouseWheelData.cs`: 35 |
| `E`*n*: an enum of *n* members | 11 + 4*n* | `src/BrutalEngine.Platform/MouseButton.cs`: 35 for 6 members |
| `ID`: a value struct with equality, hash, `ToString` and operators | 105 | `src/BrutalEngine.World/Entity.cs`: 105 |
| `S`: project scaffolding | 35 | `src/BrutalEngine.Platform/BrutalEngine.Platform.csproj`: 11 and `tests/BrutalEngine.Platform.Tests/BrutalEngine.Platform.Tests.csproj`: 17, plus `PublicAPI.Shipped.txt`, the solution line, the Architecture.Tests reference and CHANGELOG, about 7 |
| `SH`: a shader with its manifest and loader | 129 | `samples/SpriteStress/Shaders/sprite.slang`: 80, `samples/SpriteStress/Shaders/shaders.cook.json`: 13 and `samples/SpriteStress/Rendering/SpriteShaders.cs`: 36 |

| Tests | Ratio or lines | Measured on `main` |
|-------|---------------:|--------------------|
| Values and parsing | 1.6 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs` 597 and `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` 204, for the 495 of `src/BrutalEngine.Platform/Vfs/VfsPath.cs` and `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` |
| Checks | 1.6 × src | `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs` 390, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs` 273 and `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs` 258, for `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`'s 565 |
| Stateful services | 1.5 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs` 438, for `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`'s 291 |
| GPU renderers | 2.0 × src | `tests/SpriteStress.Tests/Rendering/SpriteRendererTests.cs` 465, `tests/SpriteStress.Tests/Rendering/SpriteRendererGpuTests.cs` 145, `tests/SpriteStress.Tests/Rendering/SpriteRig.cs` 280 and `tests/SpriteStress.Tests/Rendering/LossProbe.cs` 59, for the 481 of `samples/SpriteStress/Rendering/SpriteRenderer.cs`, `samples/SpriteStress/Rendering/SpriteInstance.cs` and `samples/SpriteStress/Rendering/SpriteShaders.cs` |
| `P`: a property test class | 204 | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` |
| `M`: a reference-model property test | 358 | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemModelTests.cs` |
| `G`: a golden-image test class | 80 | `tests/BrutalEngine.Graphics.Conformance/Passes/GoldenTests.cs` |
| `B`: a benchmark class | 119 | `tests/BrutalEngine.Benchmarks/TransformBenchmarks.cs` |

In the Scope column each term is its lines, then its unit in parentheses; Src is their sum; "Tests from" is the row's ratio times its source without scaffolding, plus any fixed part; Counted is Src + API + Tests. The rows share one project and one `PublicAPI.Unshipped.txt`, so they run one at a time in this order unless their blockers allow otherwise. Every M1 dependency (the device, frame graph, transient memory, conformance device and image diff, World's queries and schedules, the Runtime's frame modules) is on `main`, so no row waits for M1 work.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests from | Tests | Counted |
|-------|------------|---------------------|----:|----:|------------|------:|--------:|
| R1 feat(rendering2d): add the Rendering2D project with rectangles | this note | project scaffolding 35 (S); `Rect2D` 35 (V); `MaxX`, `MaxY`, `IsEmpty`, `FromMinMax` 52 (4 D); `Contains`, `Intersects` (false on NaN), `Transform` 72 (3 L); `TexelRect` with `IsEmpty` 35 (V) | 229 | 42 | 1.6 × 194 | 310 | 581 |
| R2 feat(rendering2d): add layers, material handles and sprite flags | R1 | `RenderLayer` 105 (ID); `MaterialHandle` 105 (ID); `LayerSortMode` 23 (E3); `SpriteFlags` 23 (E3) | 256 | 25 | 1.6 × 256 | 410 | 691 |
| R3 feat(rendering2d): add camera and camera view types | R1 | `Camera2D`'s eight fields and `Default` 117 (9 D); `CameraScaling` 31 (E5); `CameraView2D` 130 (10 D) | 278 | 45 | 1.6 × 278 | 445 | 768 |
| R4 feat(rendering2d): compute screen and HD camera views | R3 | `ComputeView` 24 (L); rules: the rounded area, Screen, HdLetterbox, HdCrop, HdExpand, validation 144 (6 R) | 168 | 1 | 1.6 × 168 + P 204 | 473 | 642 |
| R5 feat(rendering2d): add pixel-perfect views, limits and camera following | R4 | rules: the integer scale, the fraction below 1, snapping, the sub-pixel offset, limits 120 (5 R); `CameraFollowSettings.Follow` 24 (L); `CameraFollowSettings` 35 (V) | 179 | 16 | 1.6 × 179 | 286 | 481 |
| R6 feat(rendering2d): add sprites and packet options | R2 | `Sprite2D`'s fields 143 (11 D); `FramePacket2DOptions` 52 (4 D); their validation 24 (R) | 219 | 30 | 1.6 × 219 | 350 | 599 |
| R7 feat(rendering2d): add frame packets | R6 | `FramePacket2D`'s constructor, `Name`, `Count`, `Capacity`, `Sprites`, `RetainedCount`, `Clear`, `Add`, `Dispose` 117 (9 D); `Append` 24 (L); rules: growth up to `MaxCapacity`, the owner-thread check 48 (2 R) | 189 | 10 | 1.5 × 189 | 284 | 483 |
| R8 feat(rendering2d): build and sort sprite keys | R7 | key building 24 (L); rules: the layer and order bias, texture and material slots with the shared last slot, the y bits with -0.0 and the sign bit, NaN entries culled first 96 (4 R); the radix sort 24 (L); the per-frame slot table 24 (L) | 168 | 0 | 1.6 × 168 + M 358 | 627 | 795 |
| R9 feat(rendering2d): cull sprites and plan batches | R8, R5 | culling 24 (L); batch cutting 24 (L); rules: breaks on a texture, a material, a retained draw and a hook 96 (4 R); instance writing 24 (L); snapping 24 (R) | 192 | 0 | 1.6 × 192 | 307 | 499 |
| R10 feat(rendering2d): create and dispose the 2D renderer | R9 | `Renderer2DOptions` 78 (6 D); their validation 24 (R); `Create`, `Dispose` 48 (2 L); `Device` 13 (D) | 163 | 22 | 2.0 × 163 | 326 | 511 |
| R11 feat(rendering2d): add the sprite shader, pipelines and device-loss recovery | R10 | `sprite2d.slang`, its manifest and its loader 129 (SH); layouts, samplers, pipelines and the white texture 24 (L); `WhiteTexture` 13 (D); `OnDeviceLost`, `OnDeviceRecreated` 48 (2 L); rules: recreation order, the first failure returned 48 (2 R) | 262 | 1 | 2.0 × 262 | 524 | 787 |
| R12 feat(rendering2d): add views and targets | R10 | `RenderView2D` 117 (9 D); `RenderTarget2D` 78 (6 D); `SwapchainFrame2D` 35 (V) | 230 | 50 | 1.6 × 230 | 368 | 648 |
| R13 feat(rendering2d): prepare and record views | R9, R11, R12 | `Prepare`, `Record` 48 (2 L); rules: view order, clears, skipped and re-prepared swapchain views, the sRGB swapchain rule 96 (4 R) | 144 | 2 | 2.0 × 144 | 288 | 434 |
| R14 feat(rendering2d): report statistics and pick sprites | R13 | `Renderer2DStatistics` 130 (10 D); `Statistics` 13 (D); `LoadTimeWork` 24 (R); `Pick` 24 (L); `PickHit2D` 35 (V); rules: front to back, the topmost hits kept 48 (2 R) | 274 | 42 | 1.6 × 274 | 438 | 754 |
| R15 feat(rendering2d): add render textures and pixel-perfect upscaling | R13 | `RenderTexture2DOptions` 39 (3 D); `RenderTexture2D` 91 (7 D); `CreateRenderTexture`, `Resize` 48 (2 L); the upscale pass 24 (L); rules: a failed `Resize` keeps the texture, the virtual target's size 48 (2 R) | 250 | 23 | 2.0 × 250 | 500 | 773 |
| R16 feat(rendering2d): add sprite region keys, kinds and tags | R1 | `SpriteRegionKey` 105 (ID); `FromName` 24 (L); `SpriteTag` 35 (V); `SpriteTagDirection` 27 (E4); `SpriteRegionKind` 23 (E3) | 214 | 32 | 1.6 × 214 | 342 | 588 |
| R17 feat(rendering2d): add sprite regions | R16; the asset note's A1 | `SpriteRegion`'s members, `Kind` and `Member` among them 169 (13 D) | 169 | 34 | 1.6 × 169 | 270 | 473 |
| R18 feat(rendering2d): add sprite atlases | R17, R6; the asset note's A30 | `SpriteAtlas`'s members 117 (9 D); `CreateSprite` 24 (L); `TryFindMember` and its sorted index 24 (L) | 165 | 12 | 1.6 × 165 | 264 | 441 |
| R19 feat(rendering2d): read atlas headers and pages | R18 | the reader 24 (L); checks: the length, version, flags, three counts, the total, reserved bytes; each page listed as a dependency, its format, its size 220 (11 C) | 244 | 0 | 1.6 × 244 | 390 | 634 |
| R20 feat(rendering2d): check atlas regions and tags | R19 | checks: each region's kind, page, rectangle, trimmed rectangle, source size, pivot, slice, name bounds and UTF-8, unique names, key, member id by kind, unique member ids; each tag's name, range, direction 280 (14 C) | 280 | 0 | 1.6 × 280 | 448 | 728 |
| R21 feat(rendering2d): load sprite atlases and look up members | R20; the asset note's A14 and A16 | `SpriteAtlasLoader` 78 (6 D); the key and member indexes sorted at load 24 (R); `SpriteMemberLookup`'s `Count`, `TryFind` 26 (2 D); rules: entries naming the atlas's id, written by `Load` and removed only on unload, each atlas id's member set from its latest `Load`, the duplicate warning only for two live listings, the entry re-pointed on unload 120 (5 R) | 248 | 10 | 1.5 × 248 | 372 | 630 |
| R22 feat(rendering2d): add retained draws to packets | R7, R9 | `RetainedDraw2D` 91 (7 D); `AddRetained` 24 (L); `RetainedBatch2DOptions` 26 (2 D); the retained key 24 (R) | 165 | 35 | 1.6 × 165 | 264 | 464 |
| R23 feat(rendering2d): draw retained batches | R22, R13 | `RetainedBatch2D`'s members 78 (6 D); `SetInstances` 24 (L); `CreateRetainedBatch` 24 (L); recording 24 (L); rules: dirty-range uploads, culling by bounds 48 (2 R) | 198 | 9 | 2.0 × 198 | 396 | 603 |
| R24 feat(rendering2d): add render hook types | R13 | `IRenderHook2D` 13 (D); `RenderHookPoint` 27 (E4); `RenderHooks2D` 65 (5 D); `RenderHookContext2D` with its counted debug groups 130 (10 D) | 235 | 21 | 1.6 × 235 | 376 | 632 |
| R25 feat(rendering2d): record render hooks | R24 | recording at the four points 24 (L); rules: state set again after a hook, the batch break after a layer, the hook's counted groups popped and the pass ended in a `finally` before a rethrow, a hook returning with a group open 96 (4 R) | 120 | 0 | 2.0 × 120 | 240 | 360 |
| R26 feat(rendering2d): capture targets without blocking | R13 | `Width`, `Height`, `State`, `Dispose` 52 (4 D); `TryRead` 24 (L); `CaptureState` 23 (E3); `RequestCapture` 24 (L); rules: swapchain targets recorded again behind a clearing first pass, row padding 48 (2 R) | 171 | 10 | 2.0 × 171 | 342 | 523 |
| R27 feat(rendering2d): extract sprites from a world | R18, R21, R7; the asset note's A35 | `SpriteRenderer2D` with `MaterialData`, its `Material` field and that field's resolution coming with the materials note's M15, 117 (9 D); `SpriteExtractorOptions` 65 (5 D); `SpriteExtractor`'s constructor, `World`, `Unresolved`, `LoggedThisExtract`, `Dispose` 65 (5 D); `Extract` 24 (L); resolution by member id, region key or texture, and its cache 24 (R) | 295 | 30 | 1.5 × 295 | 442 | 767 |
| R28 feat(rendering2d): interpolate sprites | R27 | `InterpolatedTransform2D`, `TransformHistory2D` with `Written` 39 (3 D); two `SystemName`s 26 (2 D); two `Configure`, `Run` pairs 96 (4 L); rules: the interpolation and steps per frame, the history attached in `PostUpdate` and written by the next fixed step, removed with the marker, the order before a `FixedUpdate` `TransformSystem`, whole-texture pivots 120 (5 R) | 281 | 10 | 1.5 × 281 | 422 | 713 |
| R29 feat(rendering2d): follow moved members and show unresolved sprites | R27, R11 | `PlaceholderTexture` 13 (D); rules: unresolved sprites counted, drawn as the placeholder in development, warned once per reference from the pre-sized set 72 (3 R); the fallback to the member lookup 24 (R) | 109 | 1 | 1.5 × 109 | 164 | 274 |
| R30 test(rendering2d): add golden-image tests and the 100,000-sprite benchmark | R15, R23, R25, R27 | the `BrutalEngine.Rendering2D.Golden` project 35 (S) | 35 | 0 | 2.0 × 0 + G 80 + G 80 + G 80 + G 80 + G 80 + G 80 + B 119 + B 119 | 718 | 753 |

Rows below 400 are kept where merging two would pass 800: R25, hook recording (with R24, 992; with R13, 874), and R29, unresolved sprites (with R28, 987; with R27, 1,041). The rows come to about 18,100 counted lines, every row under the ~800-line PR cap. R17 adds the `Rendering2D -> Assets` edge (`SpriteRegion.Member` is an `AssetId`, and R18's `SpriteAtlas` holds `TextureAsset` pages) and R27 the `Rendering2D -> World` edge, each to `EngineLayers`, its edge table and the project's references. R11's shader joins the cook job's re-cook check through its committed `shaders.cook.json`. Moving SpriteStress onto Rendering2D is a samples issue after R13, not counted here. The `renderLayers` project key (section 1) is a project-file issue, blocked by R2, under the project note's migration rule. Each issue's CHANGELOG entry goes under `## [Unreleased]`.

## Consistency with docs/03, ADR-0012 and the graphics note

| They say | This note | Why |
|----------|-----------|-----|
| "Large scenes are culled per camera in a job" (3.9) | Culled per view on the main thread in M2 | No job system exists yet; section 7 gives the measurement, and workers can take it later behind the same API |
| "100,000 sprites at 60 FPS on minimum-spec hardware" (3.9) | Measured on the reference machine | The maintainer's budget decision (Purpose); there is no min-spec machine |
| `renderer.Extract(world, alpha)`, `Prepare()`, `Submit()` (3.2) | `SpriteExtractor.Extract(packet, alpha)`, `Prepare(views)`, `Record(commands, images)` | The renderer's core takes no world (the world-edge decision); the host submits the frame |
| "Atlases are produced by the cooker" (3.9) | The `ATLS` payload here, written by #283's importers | Payload ownership follows the asset notes |

Every ADR-0012 rule holds: the sprite shader is committed Slang and SPIR-V, re-cooked by CI, with a C#-declared layout. Every graphics-note contract is used as written: transient memory, frame bind groups, transient textures, owners and recovery. Nothing deviates from an ADR, and no Graphics, World or Runtime change is needed.

**Layer edges this note needs**, each added to `EngineLayers` and to the [architecture tests](architecture-tests.md#the-layer-map) table by the first code PR that needs it:

| Edge | Reason | Added by |
|------|--------|----------|
| Rendering2D → Assets | the atlas loader (`ATLS`), `SpriteRegion.Member`, `SpriteAtlas`'s pages and the components' asset references (sections 5, 7) | R17 |
| Rendering2D → World | the components and the extractor (section 7) | R27 |

**Contracts with the other notes.** #293 defines `MaterialHandle`'s creation, `MaterialData`'s meaning, custom pipelines on first use of a format, shapes and text drawing, all through this note's keys, batches, views, hooks and owner, changing none. #290's Text references no Graphics type; its glyph pages are mirrored and drawn by #293. #291 draws tile chunks as retained batches (section 8). #283 records each atlas member's own id per region (`docs/design/asset-pipeline.md:397`); this note's `ATLS` regions carry it (`MemberId`) and the member lookup gives the 2D renderer side #283 asks for (section 5).

## Not verified

- The note is design only; nothing in it has run. The worked atlas example was produced and checked by a scratch reader and writer written from section 5, outside the repository.
- The Vulkan rules cited (instance-rate fetch from `firstInstance`, sRGB blending) are taken from the specification, not observed here; the GPU tests of section 13 observe them on lavapipe and the RTX 2070 SUPER.
- The cost of sorting and planning 100,000 sprites is estimated, not measured; R30's benchmark measures it.
- Aseprite's tag directions and slice data are from its file format document (`docs/ase-file-specs.md` in the Aseprite repository); #283's importer reads them.
