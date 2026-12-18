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

