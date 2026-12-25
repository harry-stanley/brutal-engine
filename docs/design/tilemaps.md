# Design: tilemaps (`BrutalEngine.Tilemaps`)

## Purpose

`BrutalEngine.Tilemaps` gives a 2D game tile maps: tilesets with per-tile metadata, chunked tile layers that draw only visible chunks and rebuild only changed ones, animated tiles, auto-tiling, the runtime form of maps cooked from Tiled and LDtk, object layers, and the components that put a map into a world and through the 2D renderer ([Architecture 3.14](../03-architecture.md#314-tilemaps-brutalenginetilemaps); [roadmap M2](../09-roadmap.md#m2-2d-essentials-03)). It is an L4 library (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:34`): it references Core, Assets, Rendering2D and World, all below it, so it needs no new layer edge. The listed `Tilemaps -> Physics2D` edge (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:65`) is for M5's collision generation (section 10) and stays unused in M2.

This note is the API sketch for the Tilemaps code issues (section 13). Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). It builds on three merged notes and uses their decisions unchanged, citing them by section: the [asset database](assets.md) (identity, handles, the loader contract, hot reload), the [asset pipeline](asset-pipeline.md) (the `tiled` and `ldtk` importers, their limits and diagnostics) and the [2D renderer](rendering2d.md) (y-down world space, retained batches, render layers, picking, the extract). Where this note uses one of their contracts differently from how that note describes its use, it says so at the place and in the consistency table at the end.

- Decision (maintainer, 2026-11-27): **orientations.** Orthogonal (square-grid) maps only in M2; isometric, staggered and hexagonal maps slip to M5, as `docs/03-architecture.md:198` allows. The importers reject them (`BEC2601`, [pipeline section 3](asset-pipeline.md#3-importers)); section 10 says what the format and API reserve for them.
- Decision (maintainer, 2026-11-27): **parsers.** Tiled and LDtk are read by the importer library's in-house parsers with input limits and fuzz targets, and no new package ([pipeline section 6](asset-pipeline.md#6-security)). This note owns only the cooked payload (`TMAP`) and its loader ([pipeline, Purpose](asset-pipeline.md#purpose): "tile data (`TMAP`) the tilemap note's").
- Decision (maintainer, 2026-11-27): **host-agnostic.** Tilemaps names the calls a host makes each frame and their Runtime phases (section 11); a game makes them from its own frame module until the Runtime installs a 2D module.
- Decision (maintainer, 2026-11-27): **sample game 1** is a small top-down game with one Tiled level and CC0 art, each file's licence recorded; the Tiled path is exercised end to end, LDtk through fixtures (section 13).
- The clarification on #291 (comment 7841665007) adds: the editor's painting needs (Editor needs), what a text scene saves (section 9 and Editor needs), and the Levels of control section.

**The project (ADR-0016).** `src/BrutalEngine.Tilemaps/BrutalEngine.Tilemaps.csproj` declares exactly `<BrutalEngineMilestone>2</BrutalEngineMilestone>` and never sets `IsPackable` or `BrutalEngineReleaseMilestone` ([ADR-0016](../adr/0016-trunk-based-milestones.md), decision 3). The release milestone is 2 (`src/Directory.Build.props:30`), so the ship gate packs Tilemaps in 0.3.0, and its CHANGELOG entries go under `## [Unreleased]`. This docs PR adds no CHANGELOG entry. No BRUTAL package and no new NuGet package; nothing here needs a change in Rendering2D, Assets, World or Runtime.

**Units and coordinates.** Map space is y-down, like the renderer's world space ([2D renderer, Purpose](rendering2d.md#purpose)): +x right, +y down, cell (0, 0) at the map's origin with its top-left corner there. Tiled and LDtk store pixels; a map has a `PixelsPerUnit` (default 1, as the sprite extractor's), so a 16-pixel tile is 16 world units at the default and 1 unit at 16. Every size and position below says whether it is in pixels (source texels), cells, or world units. A map's world placement is its entity's `WorldTransform2D` (section 9) or the draw transform a game passes (section 5).

## 1. Public types

Every public type, by namespace; the members and their rules are in the sections named.

```csharp
namespace BrutalEngine.Tilemaps;

public readonly record struct TileCoord(int X, int Y);                        // a cell, or a chunk (section 3)

public readonly record struct TileRect(int X, int Y, int Width, int Height)   // cells; (X, Y) is the top-left
{
    public bool IsEmpty { get; }                     // Width <= 0 or Height <= 0
    public bool Contains(TileCoord cell);            // min inclusive, max exclusive
}

public readonly struct TileCell : IEquatable<TileCell>                         // 4 bytes: one stored cell (section 2)
{
    public TileCell(int tileset, int tile, TileTransform transform = TileTransform.None);
    public static TileCell Empty { get; }
    public bool IsEmpty { get; }
    public int Tileset { get; }                      // index into the map's tilesets; -1 when empty
    public int Tile { get; }                         // local tile id; -1 when empty
    public TileTransform Transform { get; }
    public uint RawValue { get; }                    // the cooked encoding (section 7)
    public static TileCell FromRawValue(uint value); // ArgumentException for reserved bits
    public bool Equals(TileCell other);
    // plus ==, != and GetHashCode
}

[Flags] public enum TileTransform : byte { None = 0, FlipX = 1, FlipY = 2, Diagonal = 4 }
public enum TileOrientation { Orthogonal = 0 }      // M5 adds Isometric = 1, Staggered = 2, Hexagonal = 3
public enum TileLayerKind { Tiles = 0, IntGrid, Objects }
public enum TileObjectShape { Rectangle = 0, Point, Ellipse, Polygon, Polyline, Tile }
public enum TilePropertyType { Bool = 0, Int, Float, String, Color, File, Object, Point, Tile }
public enum AutoTileModel { Edge4 = 0, Blob47 }
public readonly record struct TileFrame(int Tile, int DurationMs);
public readonly record struct TileChange(TileCoord Cell, TileCell Value);
```

- The values (`TileCoord`, `TileRect`, `TileCell`, `TileFrame`, `TileChange`, the enums) are immutable, any thread, no allocation. `TileCell`'s constructor throws `ArgumentOutOfRangeException` for a tileset outside 0..255, a tile outside 0..65,535 or a transform above 7; `TileCell.Empty` is `default`. The classes, by section: `Tileset`, `TileDefinition`, `TilesetOptions` (2); `Tilemap`, `TileLayer`, `TileLayerOptions`, `TileLayerStyle`, `TilemapOptions`, `TilemapStorage` (3); `TileChangeList` (4); `TilemapRenderer`, `TilemapRendererOptions`, `TilemapDraw2D`, `TilemapRendererStatistics` in `BrutalEngine.Tilemaps.Rendering` (5); `AutoTileRuleSet`, `AutoTileRuleSetOptions`, `AutoTileRule`, `AutoTiler` (6); `TilemapAsset`, `TileLayerDefinition`, `TilemapLoader` (7); `TileObject`, `TileProperty`, `TileProperties`, `TilemapLevel` (8); `Tilemap2D`, `TilemapExtractor`, `TilemapExtractorOptions` in `BrutalEngine.Tilemaps.Extract`, the only namespace that references World (9).
- No binding type appears anywhere: the public surface uses `System.Numerics`, Core, Assets (`AssetId`, `AssetRef<T>`, `AssetHandle<T>`, `AssetDatabase`, `TextureAsset`, the loader contract), Rendering2D's values and services, and, in `Extract` only, World.

## 2. Tilesets and tile ids

```csharp
namespace BrutalEngine.Tilemaps;

public sealed record TilesetOptions
{
    public required string Name { get; init; }                // 1..256 characters, for messages and lookups
    public required TextureAsset Texture { get; init; }       // Rgba8UnormSrgb, premultiplied; read by Create only
    public AssetHandle<TextureAsset> TextureHandle { get; init; }   // Texture's database handle; null: keep Texture
                                                              // Create can't check the pair: a mismatch is the caller's error
    public required int TileWidth { get; init; }              // texels, 1..4,096
    public required int TileHeight { get; init; }
    public int Margin { get; init; }                          // texels around the grid, 0..4,096
    public int Spacing { get; init; }                         // texels between tiles, 0..4,096
    public int Columns { get; init; }                         // 0: as many as fit the texture's width
    public int TileCount { get; init; }                       // 0: every cell of the grid that fits; else 1..65,536
    public int OffsetX { get; init; }                         // texels the tiles draw shifted by (Tiled's tileoffset)
    public int OffsetY { get; init; }
    public IReadOnlyList<TileDefinition> Tiles { get; init; } = [];   // per-tile data; tile ids unique
}

public sealed record TileDefinition
{
    public required int Tile { get; init; }                  // local id, < TileCount
    public string Class { get; init; } = "";                  // Tiled's class (type); LDtk's enum tag
    public IReadOnlyList<TileFrame> Frames { get; init; } = [];        // 0, or 1..1,024 frames: an animated tile
    public IReadOnlyList<TileObject> Collision { get; init; } = [];    // shapes in tile texels, kept for M5; cooked only
    public TileProperties Properties { get; init; }           // default: none; cooked only
}

public sealed class Tileset                                   // immutable; any thread
{
    public static Tileset Create(TilesetOptions options);     // ArgumentException naming the field
    public string Name { get; }
    public AssetHandle<TextureAsset> TextureHandle { get; }   // resolved at each draw; null for a kept texture
    public TextureAsset? Texture { get; }                     // the kept texture; null when TextureHandle is set
    public int TextureWidth { get; }                          // texels: the size the grid was checked against
    public int TextureHeight { get; }
    public int TileWidth { get; }
    public int TileHeight { get; }
    public int Columns { get; }
    public int TileCount { get; }
    public int Margin { get; }
    public int Spacing { get; }
    public int OffsetX { get; }
    public int OffsetY { get; }
    public int WangSetCount { get; }                          // cooked from Tiled (section 6)
    public TexelRect GetTexels(int tile);                     // ArgumentOutOfRangeException outside 0..TileCount-1
    public Rect2D GetUv(int tile);                            // GetTexels divided by TextureWidth, TextureHeight
    public TileDefinition? GetDefinition(int tile);           // null: a plain tile; no allocation
    public bool IsAnimated(int tile);
}
```

- **A tileset is a texture cut by a grid,** as Tiled defines one: tile `t` is the `TileWidth` x `TileHeight` texel rectangle at `x = Margin + (t % Columns) * (TileWidth + Spacing)`, `y = Margin + (t / Columns) * (TileHeight + Spacing)`, in a texture whose texels are `Rgba8UnormSrgb` and premultiplied, as every pipeline image is ([pipeline section 3](asset-pipeline.md#3-importers), images). `Create` throws `ArgumentException` naming the field when the grid of `TileCount` tiles doesn't fit the texture, a size is out of range, the texture's format is another, or two definitions share a tile id or a frame names a tile out of range. A tileset with a diagonal-flipped cell on it must have square tiles (section 3).
- **Not a sprite atlas.** A Tiled or LDtk tileset image is a standalone image source: the pipeline resolves it to its own texture's id with `ResolveAsset` ([pipeline section 3](asset-pipeline.md#3-importers), Tilemaps), so it needs its own sidecar, and a tileset image that a sprite atlas definition also packs is an atlas member whose id the database never catalogues, which fails the cook with `BEC3001` naming the atlas ([pipeline section 1](asset-pipeline.md#creating-missing-meta-files)). So tiles are grid cells of a `TXTR` texture, not regions of an `ATLS` atlas, and Tilemaps uses none of the atlas types ([2D renderer section 5](rendering2d.md#5-atlases-and-sprite-regions)). Seams are therefore section 5's question, not the packer's padding.
- **Tile ids.** A tile is named by the map's tileset index (0..255, the order of the map's tilesets) and its local id (0..65,535, Tiled's and LDtk's own tile id within the tileset), packed in `TileCell` with its transform. **Tiled's global ids** (`gid`) are resolved by the importer: the flip bits are read and cleared, the tileset is the one with the largest `firstgid` not above the id, and the local id is `gid - firstgid` (Tiled, "Global Tile IDs", https://doc.mapeditor.org/en/stable/reference/global-tile-ids/). Its horizontal, vertical and anti-diagonal bits become `FlipX`, `FlipY` and `Diagonal`; the 120° bit is `BEC2601` in M2 ([pipeline section 3](asset-pipeline.md#3-importers)) and has a reserved place in the cell (section 10). LDtk's two flip bits become `FlipX` and `FlipY`. Global ids never reach the runtime, so reordering a map's tilesets in Tiled changes only the cooked indices.
- **Per-tile metadata** is a `TileDefinition`, present only for tiles that have any: the class, typed custom properties (section 8), animation frames and collision shapes. Lookups go through a dense index the tileset builds once at creation (one `ushort` per tile, or one `int` above 65,535 definitions), so `GetDefinition` and `IsAnimated` cost one array read and allocate nothing.
- **Animation frames** name local tiles of the same tileset with a duration in milliseconds (1..86,400,000), as Tiled stores them; section 5 plays them.
- **Collision shapes are stored now** (decision: in format version 1, not a later version). Tiled's per-tile object groups and LDtk's IntGrid values are cooked today, because the importers already read them ([pipeline section 3](asset-pipeline.md#3-importers): "per-tile properties, animations and collision objects"), and M5's generator then needs no format change (section 10). M2 code only reads them back.
- **Textures: handles kept, objects resolved at each draw.** An object kept across a swap is the old version, already released ([asset note, section 2](assets.md#2-handles)), so a tileset never keeps a database texture's object. A cooked tileset keeps its texture's handle, which the loader takes with `context.GetDependencyHandle<TextureAsset>` and which needs no reference of its own, because the map's reference keeps the texture loaded ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)); `Create` reads `Texture` only to check the grid and the format and to record `TextureWidth` and `TextureHeight`; it has no database, so it can't check that a given `TextureHandle` names that `Texture`, and a mismatched pair is the caller's error, not detected. The renderer reads the current `TextureAsset` through the handle on every draw (section 5), so a re-imported or recreated texture is drawn from its swap on, before the map's own reload completes. A code-built tileset (a code-first game, a test, the editor before it has a tileset asset) passes a database texture's `TextureHandle` too, with the same effect, or leaves it null for a texture the game made itself, which the tileset keeps in `Texture`: the game then keeps that one current, creating a tileset with the same grid and putting it in place with `Tilemap.ReplaceTileset` (section 3). Cooked tilesets are replaced with their map (section 7).

## 3. Layers and chunks

```csharp
namespace BrutalEngine.Tilemaps;

public sealed record TilemapStorage
{
    public int ChunkSize { get; init; } = 32;                 // cells per chunk side: 8, 16, 32 or 64
    public float PixelsPerUnit { get; init; } = 1;            // texels per world unit, > 0 and finite
    public INativeAllocator? Allocator { get; init; }         // null: a HeapAllocator; not owned
    public string Name { get; init; } = "Tilemap";            // 1..64 characters, for messages
}

public sealed record TilemapOptions                           // a map built in code
{
    public required int TileWidth { get; init; }              // grid cell in texels, 1..4,096
    public required int TileHeight { get; init; }
    public IReadOnlyList<Tileset> Tilesets { get; init; } = [];        // 0..256
    public TilemapStorage Storage { get; init; } = new();
}

public sealed class Tilemap : IDisposable                    // the creating thread; owned by its creator
{
    public Tilemap(TilemapOptions options);                   // empty: add layers with AddLayer
    public static Tilemap FromAsset(TilemapAsset asset, TilemapStorage storage);   // copies every layer's cells
    public string Name { get; }
    public int TileWidth { get; }
    public int TileHeight { get; }
    public int ChunkSize { get; }
    public float PixelsPerUnit { get; }
    public TilemapAsset? Source { get; }                      // the asset it was built from; null for a code map
    public int TilesetCount { get; }
    public Tileset GetTileset(int index);
    public int LayerCount { get; }
    public TileLayer GetLayer(int index);
    public bool TryFindLayer(ReadOnlySpan<char> name, TileLayerKind kind, [NotNullWhen(true)] out TileLayer? layer);
    public TileLayer AddLayer(TileLayerOptions options);      // drawn above the existing layers; allocates
    public void ReplaceTileset(int index, Tileset tileset);   // same TileCount and tile size; no allocation
    public void Rebind(TilemapAsset asset);                   // section 7: same content, new tileset objects
    public TileCoord LayerToCell(Vector2 layerPoint);         // layer space (world units) to the cell holding it
    public Rect2D GetCellBounds(TileCoord cell);              // layer space
    public void Dispose();
}

public sealed record TileLayerOptions
{
    public required string Name { get; init; }               // 1..256 characters
    public TileLayerKind Kind { get; init; }                  // Tiles or IntGrid; Objects are asset data only
    public TileRect Bounds { get; init; }                     // empty: unbounded
    public TileLayerStyle Style { get; init; } = TileLayerStyle.Default;
}

public readonly record struct TileLayerStyle
{
    public static TileLayerStyle Default { get; }             // visible, opacity 1, tint white, parallax 1, no offset
    public bool Visible { get; init; }
    public Vector2 Offset { get; init; }                      // texels, Tiled's offsetx/offsety
    public Vector2 Parallax { get; init; }                    // factors; 1 moves with the map
    public float Opacity { get; init; }                       // 0..1
    public uint Tint { get; init; }                           // 0xRRGGBBAA, sRGB, straight alpha
    public RenderLayer? Layer { get; init; }                  // null: the draw's layer (section 5)
    public short? Order { get; init; }                        // null: the draw's order plus the layer index
    public bool YSort { get; init; }                          // draw cells as sprites, sorted one by one (section 5)
}

public sealed class TileLayer                                 // owned by its map; the map's thread
{
    public Tilemap Map { get; }
    public int Index { get; }                                 // draw order: 0 is the back-most
    public string Name { get; }
    public TileLayerKind Kind { get; }
    public bool IsBounded { get; }
    public TileRect Bounds { get; }                           // bounded: the cells it holds; else the stored extent
    public TileLayerStyle Style { get; set; }                 // takes effect at the next draw; only a YSort change rebuilds
    public TileProperties Properties { get; }                 // from the asset; none for a code layer
    public int Version { get; }                               // +1 per Apply, ApplyReverse or Fill that changed a cell
    public bool Contains(TileCoord cell);
    public TileCell GetTile(TileCoord cell);                  // Tiles
    public int GetValue(TileCoord cell);                      // IntGrid: 0 is empty
    // editing (section 4) and the chunk API (below)
}
```

- **Layers keep the asset's indices.** `FromAsset` makes one layer per asset layer, at the same index, so an index means the same layer in the asset, the map, the renderer and the extractor; an `Objects` layer holds no cells (its objects stay in the asset, section 8), and `GetTile` on it, or on an `IntGrid` layer, and `GetValue` on a tiles layer, throw `InvalidOperationException` naming the layer. `ReplaceTileset` swaps one tileset for another of the same `TileCount` and tile size (else `ArgumentException`) and, when the texture's size differs, adds one to every stored chunk's version so renderers rebuild their UVs.
- **Chunks.** A layer stores its cells in square chunks of `ChunkSize` x `ChunkSize` cells, chunk `(cx, cy)` holding cells `cx * n .. cx * n + n - 1` (and the same in y); cell to chunk is an arithmetic shift, so negative cells floor correctly. **Decision: 32 by default.** A chunk is the unit of storage, of rebuilding and of drawing (one retained batch per tileset in it, section 5), so its size trades draw calls against the cost of one edit: at 16-pixel tiles and zoom 1 a 1920 x 1080 view covers 120 x 68 cells, which is 5 x 4 chunks (20 draws per layer) at 32, 9 x 6 (54) at 16 and 3 x 3 at 64, while rebuilding a chunk writes 1,024 instances (48 KB of instance data, [2D renderer section 4](rendering2d.md#4-batching-and-the-instanced-path)) at 32 and 4,096 at 64. 8 to 64 are allowed for maps with other tile and view sizes (Levels of control); 64 x 64 is 4,096 instances, inside a retained batch's 65,536 ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)).
- **Sparse storage.** Only chunks that ever held a non-empty cell are stored: a chunk is a block of `ChunkSize`² `uint`s from the map's allocator, found through an open-addressing table keyed by its coordinate, which grows by doubling. Reading a cell of an unstored chunk gives `Empty`; writing one allocates the chunk (unmanaged only, so no managed bytes). Storage is about 4 bytes per cell of every stored chunk; a 256 x 256 map is 64 chunks and 256 KB.
- **Bounded and unbounded.** A layer from a finite Tiled map or an LDtk level is bounded to the map's size, and a code layer with non-empty `Bounds` to those; a Tiled infinite map's layers are unbounded. Every cell coordinate must lie in -1,048,576..1,048,575 on each axis (2^20; this keeps cell positions exact in `float`, below). Reading or writing a cell outside a bounded layer's `Bounds`, or outside that range, throws `ArgumentOutOfRangeException` naming the layer and the cell; `Contains` asks first.
- **Coordinates.** Layer space is map space shifted by the layer's offset (section 5 builds the draw from it). Cell `(x, y)` covers `x * w .. (x + 1) * w` and `y * h .. (y + 1) * h` in layer space, with `w = TileWidth / PixelsPerUnit` and `h = TileHeight / PixelsPerUnit`; `LayerToCell` is `(floor(p.X / w), floor(p.Y / h))` computed in `double`, so the minimum edge belongs to the cell and the maximum to the next, as `Rect2D.Contains` treats bounds ([2D renderer section 1](rendering2d.md#1-public-types)); a non-finite point throws `ArgumentException`. The y-down convention means row 0 is the top row, as in Tiled and LDtk, so no coordinate is flipped anywhere between the source and the screen.
- **Per-cell flags** are the three `TileTransform` bits. A `Diagonal` cell needs square tiles: a diagonal flip swaps a tile's width and height, which Tiled draws in a way that doesn't fit the grid, so `Apply` throws `ArgumentException` for it on a tileset whose tiles aren't square, the loader rejects it (`InvalidData`), and the importer reports it as `BEC2601` ("unsupported orientation or flag", [pipeline section 4](asset-pipeline.md#4-the-assets-command)).
- **Layer style.** Offset, opacity and tint come from Tiled's layer fields (group layers' values already combined by the importer, which flattens groups, [pipeline section 3](asset-pipeline.md#3-importers)) and LDtk's `__opacity` and total offsets; each layer's draw colour is its tint with its alpha multiplied by the opacity, then multiplied by the draw's colour (section 5). **Parallax is in M2**: factors from Tiled's `parallaxx`/`parallaxy` (1 for LDtk), applied per draw against a reference point the game passes (section 5). `Layer`, `Order` and `YSort` come from the Tiled layer properties `renderLayer` (int 0..63), `order` (int) and `ySort` (bool), which the importer copies into the layer record (section 7); LDtk layers have no custom properties, so theirs are null and false and a game sets them in code.
- **How layers order among render layers.** A tile layer is drawn in its style's render layer, or the draw's, at its style's order, or the draw's order plus the layer's index, so a map's layers keep their back-to-front order inside one render layer and a sprite at a higher order draws above all of them. **Order overflow saturates:** the draw's order plus the index is computed in `int` and capped at 32,767 (`Order` is a `short` and the index is never negative, so there is no lower end), so with 4,096 layers a base order above 28,672 puts the top layers all at 32,767, and nothing throws in the frame loop. Index order between a map's layers is guaranteed only while `Order + LayerCount - 1 <= 32,767`. Past that, the saturated layers share the layer and order fields of the sort key, and their order among themselves follows the renderer's third key, not their index: the material and texture slots in a `Batched` render layer, the translation's y in a `YSort` one ([2D renderer section 3](rendering2d.md#3-sprites-and-sort-keys); a retained draw's key is built like a sprite's, [2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)). `Draw` counts such layers in `SaturatedLayers`, and the extractor logs one `Warning` per map naming the map and the base order, the first time it happens, and counts the maps in `SaturatedLayerOrders`. Section 13 pins it. A layer meant to cover the player (roofs, treetops) sets `renderLayer` to a layer above the characters'. Layer ids are the renderer's 0..63; their names are project data ([2D renderer section 1](rendering2d.md#1-public-types)).
- **Exact edges.** Every tile instance of a layer is placed in layer space with one draw transform for the whole layer (section 5), never one per chunk, so two adjacent tiles' shared edge is computed from the same numbers and rasterises without a crack. Positions are exact in `float` while cell edges are whole multiples of a tile size that is itself exact (whole numbers, or a power-of-two fraction such as 0.25, of a world unit) and below 2^24 in magnitude; within the cell range above, that holds for 16-texel tiles at `PixelsPerUnit` 1. A `PixelsPerUnit` that makes tile sizes inexact (16 texels at 10 per unit is 1.6) is allowed but may show hairline cracks at fractional zoom, which the note states rather than hides; section 13 tests both.
- **The chunk API** for code that draws or analyses tiles itself (Levels of control, replace):

```csharp
public sealed class TileLayer
{
    public int ChunkCount { get; }                            // stored chunks
    public TileCoord GetChunkCoord(int slot);                 // 0..ChunkCount-1, in storage order
    public bool TryGetChunk(TileCoord chunk, out ReadOnlySpan<TileCell> cells);   // ChunkSize² cells, row-major
    public int GetChunkVersion(TileCoord chunk);              // 0 for an unstored chunk
}
```

  A chunk's span is valid until the next edit of the layer, and its version goes up by one with each edit that changes one of its cells. Chunks are never freed while the layer lives, so slots stay stable.

## 4. Editing and dirty rebuilds

```csharp
namespace BrutalEngine.Tilemaps;

public sealed class TileLayer
{
    public void Apply(ReadOnlySpan<TileChange> changes, TileChangeList? inverse = null);         // in order
    public void ApplyReverse(ReadOnlySpan<TileChange> changes, TileChangeList? inverse = null);  // last to first
    public void SetTile(TileCoord cell, TileCell value);                     // one change, no inverse
    public void SetValue(TileCoord cell, int value);                         // IntGrid: 0..65,535
    public void Fill(in TileRect area, TileCell value, TileChangeList? inverse = null);   // row-major
}

public sealed class TileChangeList : IDisposable              // the creating thread; unmanaged, grows by doubling
{
    public TileChangeList(INativeAllocator? allocator = null); // null: a HeapAllocator; not owned
    public int Count { get; }
    public ReadOnlySpan<TileChange> Changes { get; }           // valid until the next change to the list
    public void Add(TileCoord cell, TileCell value);
    public void Clear();
    public void Dispose();
}
```

- **Edits are commands.** A change is a cell and its new value; `Apply` writes a span of them in order, and when `inverse` is given appends, for each change, the cell and the value it replaced. Applying that inverse with `ApplyReverse` (last to first) restores every cell, including cells a span wrote twice, and its own `inverse` argument records the redo. That is the whole undo model: the editor keeps its own stacks of change lists (Editor needs), a game can record a level's edits for a save file, and an auto-tiling brush (section 6) produces its changes into a list first, so one undo step reverts a painted cell and the neighbours it re-tiled. `SetTile` and `SetValue` are one-change shorthands. Values are validated before anything is written: a cell out of range, a tileset index the map doesn't have, a tile at or above its tileset's `TileCount`, a `Diagonal` on non-square tiles, or a tile cell written to an `IntGrid` layer (and the reverse) throws, naming the layer, the change's index and the field, and leaves the layer unchanged.
- **What marks a chunk dirty.** Each stored chunk has a version; a change that writes a value different from the cell's current one stores it and adds one to its chunk's version and to the layer's `Version`. A change that writes the value already there changes no version (it is still recorded in `inverse`, so undo stays symmetric). Style changes (`Style`) dirty nothing: offset, parallax, opacity and tint live in the draw (section 5). There is no "clear dirty" call: each renderer remembers the version it built every chunk at, so several renderers of one map (the editor's Scene view and a minimap) never disagree about what is dirty.
- **When rebuilds run.** Edits happen in game code (systems in `Update`, scripts, editor tools) at any time on the map's thread. Rebuilds run in the renderer's draw (section 5), which the host calls in its `Extract` phase (section 11), so an edit made before `Extract` is drawn in the same frame and one made after it in the next. Only resident, visible chunks are rebuilt; an invisible chunk whose version moved is rebuilt when it next becomes visible.
- **The per-frame rebuild budget** (`TilemapRendererOptions.MaxRebuildsPerFrame`) is off by default (0, no limit), because a chunk rebuild is bounded (at most `ChunkSize`² cells, section 5) and an editor stroke must show at once. A game that edits many chunks per frame can cap it: rebuilds then run in chunk order (layer, then chunk row, then column) up to the cap, a chunk over the cap keeps drawing its previous contents and is rebuilt in a later frame, and a chunk that has never been built isn't drawn until it is (counted in `TilemapRendererStatistics.Deferred`).
- **Zero managed allocation in steady state.** `Apply`, `ApplyReverse`, `SetTile`, `SetValue`, `Fill` and `TileChangeList.Add` allocate no managed bytes: chunks, the chunk table and change lists are unmanaged and grow by doubling. Allocating a new chunk or growing a table is unmanaged work, not counted as load-time work; an allocation test runs 1,000 frames of edits and rebuilds at 0 bytes (section 13).
- **Flood fill and brushes** need nothing more: a flood fill is a walk over `GetTile` that collects its changes into a `TileChangeList` and applies them once; a stamp is a list of changes. The editor's tools are built that way on the public API (Editor needs).

## 5. Rendering and animated tiles

```csharp
namespace BrutalEngine.Tilemaps.Rendering;

public sealed record TilemapRendererOptions
{
    public required Renderer2D Renderer { get; init; }       // not owned; creates the retained batches
    public required Tilemap Map { get; init; }               // not owned; outlives the renderer; the same thread
    public int MaxResidentChunks { get; init; } = 512;       // retained batches kept, 1..65,536
    public int MaxRebuildsPerFrame { get; init; }            // 0: no limit (section 4)
    public INativeAllocator? Allocator { get; init; }        // scratch; null: a HeapAllocator; not owned
    public AssetDatabase? Assets { get; init; }               // not owned; resolves tilesets' TextureHandle at each draw
}

public readonly record struct TilemapDraw2D
{
    public Matrix3x2 Transform { get; init; }                // map space to world; default is read as the identity
    public RenderLayer Layer { get; init; }                  // for layers whose style sets none
    public short Order { get; init; }                        // the base order: layer i draws at Order + i
    public uint Color { get; init; }                         // multiplies every layer; 0 is read as white
    public MaterialHandle Material { get; init; }
    public ulong PickId { get; init; }
    public Vector2 ParallaxReference { get; init; }          // world point parallax is measured from: the camera's position
}

public sealed class TilemapRenderer : IDisposable            // the renderer's owner thread; owned by its creator
{
    public TilemapRenderer(TilemapRendererOptions options);
    public Tilemap Map { get; }
    public TimeSpan AnimationTime { get; set; }               // >= 0
    public void AdvanceAnimation(TimeSpan delta);             // delta >= 0
    public int Draw(FramePacket2D packet, in TilemapDraw2D draw, ReadOnlySpan<Rect2D> visibleBounds);  // entries added
    public Matrix3x2 GetLayerTransform(int layer);            // layer space to world, as last drawn
    public void InvalidateAll();                              // rebuild every resident chunk at its next draw
    public TilemapRendererStatistics Statistics { get; }
    public void Dispose();
}

public readonly record struct TilemapRendererStatistics      // the last Draw
{
    public int VisibleChunks { get; init; }                  // chunk and tileset pairs drawn
    public int Resident { get; init; }                       // retained batches holding a chunk
    public int Rebuilt { get; init; }
    public int Deferred { get; init; }                       // over MaxRebuildsPerFrame
    public int Skipped { get; init; }                        // visible, but over MaxResidentChunks
    public int AnimatedWritten { get; init; }                // instances rewritten for animation
    public int SortedSprites { get; init; }                  // y-sorted layers' cells added as sprites
    public int UnresolvedTextures { get; init; }             // chunk and tileset pairs not drawn: the texture didn't resolve
    public int SaturatedLayers { get; init; }                // layers drawn at order 32,767 because Order + index passed it
    public bool LoadTimeWork { get; init; }                  // created a retained batch or grew scratch: mark non-steady
}
```

- **The renderer and its map** live on one thread, the renderer's owner thread (the constructor throws `InvalidOperationException` when the map belongs to another), and a `TilemapRenderer` is disposed before its `Renderer2D`, which disposes the retained batches it created ([2D renderer section 11](rendering2d.md#11-threading-ownership-and-allocation)).
- **Chunks as retained batches.** Each visible chunk of a `Tiles` layer is drawn as one retained batch per tileset its cells use ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)), because a retained draw has one texture for all its instances and a tileset is one texture. Instances are the chunk's non-empty cells of that tileset in row-major order (Tiled's default `right-down` render order), in layer space, so overlapping tiles larger than the grid overlap as in Tiled; tiles of different tilesets in one layer draw tileset by tileset, which only matters for oversized tiles of two tilesets overlapping in one layer (use two layers). Every batch has `Capacity` `ChunkSize`², so an edit never outgrows it. `IntGrid` and `Objects` layers draw nothing.
- **One tile instance**, a `Sprite2D` handed to `SetInstances` in batch space ([2D renderer section 3](rendering2d.md#3-sprites-and-sort-keys)): with `w`, `h` the tileset's tile size in world units and the cell's bottom-left corner at `(x0, y1)`, the tile covers `target = (x0 + ox, y1 + oy - h, w, h)` (`ox`, `oy` the tileset's offset in world units): tiles larger than the grid extend up and to the right, anchored at the cell's bottom-left, as Tiled draws them (Tiled, "TMX Map Format": "Larger tiles will extend at the top and right (anchored to the bottom left)", https://doc.mapeditor.org/en/stable/reference/tmx-map-format/). The pivot `p` is the bottom centre of `target`. With `F` the flips and `D` the transpose `(x, y) -> (y, x)`, the instance is `Transform = D * Translate(p)` (`D` only for `Diagonal`), `Quad = F(D(target - p))`, `Flags = F`, `Uv = GetUv(tile)`, white, `MaterialData` 0. Because the renderer applies the quad, then the flips, then `Transform` (`Q * F * Transform`, [2D renderer section 4](rendering2d.md#4-batching-and-the-instanced-path)), the tile lands exactly on `target` whatever its flags, and its image is transformed by the flips and then the transpose. Tiled applies the diagonal flip first and then the horizontal and vertical flips (Tiled, "Global Tile IDs"); since a transpose turns a horizontal flip into a vertical one, `F` takes Tiled's vertical bit as `FlipX` and its horizontal bit as `FlipY` when `Diagonal` is set, and the bits unchanged otherwise. A row of section 13 checks all eight combinations against hand-computed corners.
- **The draw.** For each tile layer, `Draw` adds one `AddRetained` per visible chunk and tileset ([2D renderer section 7](rendering2d.md#7-world-extract-culling-and-interpolation)) with `Texture` the view of the tileset's texture resolved for this draw (below), `Transform = Translate(offset + shift) * draw.Transform`, where `offset` is the layer's offset in world units and `shift = (r - o) * (1 - parallax)` per axis (`r` the draw's `ParallaxReference` taken into map space, `o` the map's parallax origin, Tiled's formula, "Layers: Parallax Scrolling Factor", https://doc.mapeditor.org/en/stable/manual/layers/), the layer's render layer and order (section 3), `Color` the layer's colour times the draw's, and the draw's material and pick id. Every chunk of a layer shares that transform, which is what keeps edges exact (section 3); in `PixelPerfect` views the renderer snaps the draw's translation ([2D renderer section 2](rendering2d.md#2-cameras)), so the whole layer moves by whole virtual pixels and tile edges stay on the pixel grid.
- **The tileset textures at each draw.** `Draw` resolves each tileset's texture once per call, before any chunk: a tileset with a `TextureHandle` through `Assets.TryGet(handle, out texture)` (one lookup, no reference taken, [asset note, section 3](assets.md#3-the-database)), one without through its kept `Texture`; the retained draws and y-sorted sprites of that tileset then use that object's `View`. So the frame after a tileset image is re-imported, while the map's own reload is still queued on a worker ([asset note, section 7](assets.md#7-development-mode)), already draws the new texture, and no frame draws a released one. Until that reload rebinds the map (section 7), UVs still come from the tileset's `TextureWidth` and `TextureHeight`: an image re-imported at another size shows its new texels at the old grid for those frames, development builds only. If the image shrinks below the grid, the map's reload fails the loader's grid check and the database keeps the old map version ([asset note, section 7](assets.md#7-development-mode)), so the map keeps drawing the new texture at the old grid until the image is fixed: still development-only, and never a released object. A texture that doesn't resolve (`TryGet` false) leaves that tileset's chunks undrawn for the call, counted in `UnresolvedTextures`; a tileset with a handle and no `Assets` makes `Draw` throw `InvalidOperationException` naming the tileset and the option; a handle whose map asset was unloaded is stale, and the database's `StaleHandleException` reaches the caller (keeping the asset loaded while its map draws is the caller's part; the extractor does it, section 9). `TryGet` checks the database's owner thread, which is the main thread in a host, as is the renderer's.
- **Visible-chunk selection per camera.** `visibleBounds` are the world rectangles of the views that will draw the packet (each view's `CameraView2D.VisibleBounds`, [2D renderer section 2](rendering2d.md#2-cameras)). For each layer, `Draw` maps every rectangle into layer space through the inverse of its transform, grows the result by one cell (so a tile larger than the grid at the edge isn't cut, and a view resized between `Extract` and `Record` loses nothing), and visits the chunks it covers in row-major order, each once per frame even when two views overlap; when the covered chunk area is larger than the layer's stored chunk count (an editor zoomed far out), it walks the stored chunks instead. Unstored chunks cost nothing. The renderer then culls each retained draw again per view by its bounds ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)), so one packet still serves every camera. With no rectangles nothing is drawn.
- **Residency.** A chunk gets a retained batch the first time it is visible, from the renderer's pool, and keeps it while the pool has room, so revisiting an area costs nothing. A chunk that isn't visible keeps its batch until a newly visible chunk needs one and the pool is at `MaxResidentChunks`; then the least recently visible chunk gives its batch up (no allocation: the batch is refilled with `SetInstances`). Creating a batch allocates ([2D renderer section 11](rendering2d.md#11-threading-ownership-and-allocation)) and sets `LoadTimeWork`, so steady frames only reuse. If more chunk and tileset pairs are visible in one frame than `MaxResidentChunks` (an editor view of a whole large map), those past the limit aren't drawn, are counted in `Skipped`, and the first such frame logs one `Warning` naming the option. Memory is about `MaxResidentChunks x ChunkSize² x 48` bytes of GPU buffers and as much again of the batches' CPU copies: 24 MiB each at the defaults, reached only when the pool is full.
- **Rebuilding** a chunk is one `SetInstances` per tileset batch, built in a scratch buffer of `ChunkSize²` sprites (unmanaged, made at construction), so it allocates nothing; the renderer uploads only the batches' dirty ranges at its next `Record` ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)). A chunk is rebuilt when its version differs from the one it was built at, when it becomes resident, after `InvalidateAll`, and after a style change of `YSort`; a resized tileset texture reaches it as new chunk versions (section 3). Device loss needs nothing here: the renderer re-uploads every retained batch from its CPU copy ([2D renderer section 10](rendering2d.md#10-gpu-resources-and-device-loss)).
- **Seams at pixel-perfect integer scales.** With nearest sampling (the renderer's default sprite filter) and whole-number scales, a tile samples only texel centres inside its own rectangle, so neighbouring tiles in the tileset never bleed in and shared edges are exact (section 3). Rotated or fractionally scaled maps, and `Filter.Linear`, can sample up to half a texel outside a tile, which a tileset without spacing shows as seams: unlike atlases, tileset images get no padding or extrusion from the packer ([2D renderer section 5](rendering2d.md#5-atlases-and-sprite-regions)), so such a game gives its tilesets one or two texels of spacing with extruded edges (Tiled reads them through `margin` and `spacing`). Tilemaps never insets UVs, as the renderer never does. The golden tests of section 13 show both cases.
- **Animated tiles: decision, instances rewritten, not chunks rebuilt and not a shader.** When a rebuild writes an animated cell it records the instance's index and tile in the chunk's animation list (unmanaged). Each `Draw` computes every animated tile's current frame once; for each visible resident chunk whose list has a tile that changed frame since the chunk last drew, it rewrites just those instances' `Uv` with `SetInstance` (counted in `AnimatedWritten`), and the renderer uploads the dirty range. Against the budget: a frame change rewrites 48 bytes per visible animated cell, so a 1080p view entirely of water (8,160 cells at 16 texels) uploads 392 KB on the frames where the animation advances, well inside the 8 MiB ring ([2D renderer section 4](rendering2d.md#4-batching-and-the-instanced-path)); rebuilding whole chunks instead would rewrite every cell, and a frame-picking shader needs a material, which Tilemaps doesn't create (#293's materials could replace this later without an API change, through `MaterialData`). Invisible chunks aren't touched; one that becomes visible again rewrites its animated instances on that draw.
- **The animation clock** is the renderer's `AnimationTime`, which only `AdvanceAnimation` and its setter move: the host advances it by the frame's `Delta` (section 11), a paused game simply stops advancing it, and a replay or golden test sets it. A tile's frame is a pure function of the time: `t = (AnimationTime.Ticks / TimeSpan.TicksPerMillisecond) % total` with `total` the sum of the tile's frame durations, then the first frame whose running sum of durations exceeds `t`, all in 64-bit integers. Every cell with the same animated tile shows the same frame, as in Tiled, and the same sequence of times gives the same frames on every machine (determinism; section 13's property test). Animation is visual only: game logic that needs a tile's state reads the map, not the animation.
- **Y-sorted layers.** A layer whose style has `YSort` is not retained: each `Draw` adds its visible cells as sprites with `FramePacket2D.Append`, built exactly as the instances above with `Transform` multiplied by the layer's draw transform, so each sprite's pivot is its tile's bottom centre (its feet) and a `YSort` render layer sorts it against characters by that y ([2D renderer section 3](rendering2d.md#3-sprites-and-sort-keys); the game sets the render layer's sort mode with `SetLayerSort`). This answers the renderer note's open point ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps): tiles that y-sort one by one "are emitted as sprites, not retained (#291 decides which)"): only layers that ask for it, because each of their visible cells costs a packet entry every frame. Animation frames are picked as above.
- **Picking.** `PickId` is copied to every retained draw and y-sorted sprite, so the renderer's `Pick` reports which map is under a pixel ([2D renderer, Editor needs](rendering2d.md#editor-needs)); the cell is Tilemaps' own lookup: `GetLayerTransform(layer)`, inverted, maps a world point into layer space, and `Tilemap.LayerToCell` gives the cell. The editor's pixel to world step is the camera's `PixelsToWorld` (Editor needs).

## 6. Auto-tiling

```csharp
namespace BrutalEngine.Tilemaps;

public readonly record struct AutoTileRule(int Tile, byte Mask);    // mask bits: N, NE, E, SE, S, SW, W, NW (bit 0 is N)

public sealed record AutoTileRuleSetOptions
{
    public required string Name { get; init; }
    public required AutoTileModel Model { get; init; }
    public required int Tileset { get; init; }                // the map's tileset index the rules' tiles belong to
    public required IReadOnlyList<AutoTileRule> Rules { get; init; }   // 1..256; masks valid for the model
}

public sealed class AutoTileRuleSet                           // immutable; any thread
{
    public static AutoTileRuleSet Create(AutoTileRuleSetOptions options);           // ArgumentException naming the field
    public static Result<AutoTileRuleSet> FromWangSet(Tileset tileset, int tilesetIndex, int wangSet);
    public string Name { get; }
    public AutoTileModel Model { get; }
    public int Tileset { get; }
    public bool IsMember(TileCell cell);                      // the cell shows one of the set's tiles
    public TileCell Resolve(byte mask, TileCoord cell);       // the tile for a neighbour mask; no allocation
    public int Unmatched { get; }                             // never changes: canonical masks with no rule of their own
}

public sealed class AutoTiler : IDisposable                   // the creating thread; scratch grows by doubling
{
    public AutoTiler(AutoTileRuleSet rules, INativeAllocator? allocator = null);
    public AutoTileRuleSet Rules { get; }
    public void Paint(TileLayer layer, ReadOnlySpan<TileCoord> cells, TileChangeList changes);
    public void Erase(TileLayer layer, ReadOnlySpan<TileCoord> cells, TileChangeList changes);
    public void Retile(TileLayer layer, in TileRect area, TileChangeList changes);
    public void Dispose();
}
```

- **The M2 rule model** (decision): one neighbour-mask model in two sizes, covering the 4-neighbour and 8-neighbour (47-tile blob) sets. A cell is in the terrain when its tile is one of the set's tiles (`IsMember`); its mask has a bit for each neighbour in the terrain, in the order N, NE, E, SE, S, SW, W, NW. `Edge4` uses only the four edge bits (16 tiles); `Blob47` uses all eight with corner cleaning, so a corner bit counts only when both edges beside it are set, which leaves the 47 distinct masks of the blob set. Cells outside a bounded layer count as not in the terrain.
- **Tiled Wang sets** are the rule-set asset: they are cooked with the map's tilesets (section 7), so a designer authors them once in Tiled and the runtime re-tiles edits with the same data. `FromWangSet` turns one into a rule set: an `edge` set with one colour becomes `Edge4` and a `mixed` set with one colour `Blob47`, each Wang tile's mask being the positions whose colour is 1 (Tiled's order, top, top-right, right, bottom-right, bottom, bottom-left, left, top-left, "TMX Map Format", wangtile, which is the bit order above). `corner` sets and sets with two or more colours (transitions between terrains) are cooked unchanged but return `Unsupported` in M2: their data needs no format change for a later version to use it. Code-built sets (`Create`) serve LDtk maps, whose auto-layer rules aren't reproduced at runtime, and code-first games.
- **Deterministic results.** `Resolve` looks the mask up in a 256-entry table built at creation. Several rules with one mask are variants, chosen by the cell: FNV-1a (32-bit, the renderer's region-key hash) over the 8 bytes of the cell's `X` and `Y` as little-endian `int`s, modulo the variant count, in rule order, so a re-tiled cell always gets the same variant on every machine. A mask with no rule falls back to its edge bits alone (`mask & 0x55`), then to the model's full mask (255 for `Blob47`, `0x55` for `Edge4`), then to the first rule; `Unmatched` counts, once at creation, the model's canonical masks that have no rule of their own: the 16 edge masks for `Edge4` and the 47 cleaned masks for `Blob47`, so it is 0..16 or 0..47 and 0 for a complete set. The other table entries, which `AutoTiler` never computes because it cleans every mask first, aren't counted, so a designer sees exactly the tiles a complete set still needs.
- **Where rules run.** Never in the importers: Tiled stores the tiles its terrain brush painted and LDtk exports its auto-layer tiles already generated ([pipeline section 3](asset-pipeline.md#3-importers): "Auto-tiling rules are the Tilemaps module's runtime feature, not the importer's"), so loaded maps draw what the designer saw. Rules run at runtime for edits: `Paint` makes each given cell a member, `Erase` empties it, and both then re-resolve every member cell among the given cells and their eight neighbours, computing masks as if the given cells already held their new values; `Retile` re-resolves every member cell in an area (after a bulk edit or a procedural fill). Each appends its changes, in row-major order of the affected cells, to `changes` and writes nothing; the caller applies them with `Apply` (and its `inverse` for undo, section 4). A cell whose tile is already right produces no change.
- **How a runtime edit re-tiles its neighbours:** painting one cell changes at most that cell and its 8 neighbours, so a brush stroke of `n` cells costs at most `9n` mask computations, and the result doesn't depend on the order of `cells`: masks are computed against the final membership. The scratch (the affected cells' set and their pending values) is unmanaged and reused, so painting allocates nothing once it has grown.

## 7. The cooked format

The importers' output ([pipeline section 3](asset-pipeline.md#3-importers), "Output (both)": the map size, tile size, layers in order, cells as tileset-and-tile ids with flip bits, chunked as this note specifies, tilesets with their texture ids, properties and objects) is the `TMAP` payload below, the kind the asset database reserves for Tilemaps ([asset note, section 1](assets.md#1-identity)). Tiled tilesets and LDtk level files aren't assets of their own (the pipeline reads them as dependencies of the map, [pipeline section 1](asset-pipeline.md#creating-missing-meta-files)), so a map's tilesets travel inside its payload. The asset pipeline leaves the layout to this note and prefers a writer type the owning module exposes ([pipeline section 3](asset-pipeline.md#3-importers)). **Decision: no public writer in M2.** The importer library writes the payload from the tables below, as it writes the renderer's atlases ([2D renderer section 5](rendering2d.md#5-atlases-and-sprite-regions)): a public writer would be semver-stable API for one internal consumer, and a writer can't be shared any other way, because another assembly can only use public types. One layout still has one definition: the tables here, a reference writer in Tilemaps' tests, and the importers' golden outputs, which Tilemaps' loader reads in section 13's fixture tests.

- **Outputs and dependencies.** A Tiled map is one `TMAP` (its tilesets, layers and objects). An LDtk project is a world `TMAP` (output `""`: its tilesets, its levels' list and positions, and its layer definitions as layers without chunks) plus one level `TMAP` per level (output `level-<iid>`: that level's layers, objects and properties) ([pipeline section 3](asset-pipeline.md#3-importers)). Every `TMAP` lists the textures of its tilesets as dependencies; a level lists its world in `TilesetSource` and as a dependency, and uses the world's tilesets; the world doesn't list its levels, so there is no cycle. So loading a level loads world, textures and level in that order, through the database's dependency walk ([asset note, section 3](assets.md#3-the-database)).

**The payload** (kind `TMAP`, version 1), little-endian; sections follow the header in the order of the table, each an array of fixed-size records, so every offset is a sum of counts and sizes:

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 2 | Flags | bit 0: an LDtk world; other bits 0 |
| 4 | 1 | Orientation | `u8`: 0 orthogonal; 1 isometric, 2 staggered, 3 hexagonal are reserved for M5 (`Unsupported`); above 3 `InvalidData` |
| 5 | 2 | StaggerAxis, StaggerIndex | `u8` each, 0 (reserved for M5) |
| 7 | 1 | ChunkShift | `u8`, 5: chunks of 32 x 32 cells |
| 8 | 4 | TileWidth, TileHeight | `u16` each, 1..4,096 texels: the grid |
| 12 | 2 | HexSideLength | `u16`, 0 (reserved for M5) |
| 14 | 2 | Reserved | 0 |
| 16 | 4 | BackgroundColor | `u32` `0xRRGGBBAA`; 0: none |
| 20 | 8 | ParallaxOriginX, ParallaxOriginY | `f32` each, finite, texels |
| 28 | 4 | Reserved | 0 |
| 32 | 16 | TilesetSource | an LDtk level: its world's `AssetId` (canonical bytes), and then `TilesetCount` is 0; otherwise all zero |
| 48 | 48 | Counts | `u32` each, in this order: Tilesets 0..256, TileInfos 0..1,048,576, WangSets 0..4,096, WangTiles 0..1,048,576, Frames 0..1,048,576, Layers 0..4,096, Chunks 0..262,144, Levels 0..4,096, Objects 0..2,097,152, Points 0..16,777,216, Properties 0..4,194,304, StringBytes 0..67,108,864 |
| 96 | 8 | MapPropertyFirst, MapPropertyCount | `u32` each: the map's properties |
| 104 | 8 | Reserved | 0 |
| 112 | 80 x Tilesets | Tilesets | table below |
| then | 40 x TileInfos | TileInfos | per tile with metadata: Tile `u32`; Class (string ref); PropertyFirst, PropertyCount; FrameFirst, FrameCount (0, or 1..1,024); ObjectFirst, ObjectCount (collision shapes, 0..256); reserved `u32` 0 |
| then | 32 x WangSets | WangSets | Name (string ref); Type `u8` (0 corner, 1 edge, 2 mixed); ColorCount `u8` 1..254; reserved `u16` 0; WangTileFirst, WangTileCount; PropertyFirst, PropertyCount; reserved `u32` 0 |
| then | 12 x WangTiles | WangTiles | Tile `u32`; 8 colours `u8` (0..ColorCount, Tiled's order: top, top-right, right, bottom-right, bottom, bottom-left, left, top-left) |
| then | 8 x Frames | Frames | Tile `u32`; DurationMs `u32`, 1..86,400,000 |
| then | 80 x Layers | Layers | table below |
| then | 4,112 x Chunks | Chunks | ChunkX `i32`, ChunkY `i32` (-32,768..32,767); 8 reserved bytes 0; 1,024 cells `u32`, row-major |
| then | 64 x Levels | Levels | the level's `AssetId` (its `level-<iid>` output id); Name, Iid (string refs); WorldX, WorldY `i32` texels; Width, Height `u32` texels, 1..; Depth `i32`; BackgroundColor `u32`; PropertyFirst, PropertyCount |
| then | 64 x Objects | Objects | section 8's table |
| then | 8 x Points | Points | X, Y `f32`, finite, texels relative to their object |
| then | 32 x Properties | Properties | section 8's table |
| then | StringBytes | Strings | UTF-8; the payload ends exactly here |

A **string ref** is an offset `u32` into the strings and a length `u32` (0..65,536 bytes; names 1 or more), inside the table and valid UTF-8. The lengths of all different refs of a payload (another offset or another length is another ref) add up to at most StringBytes, so that refs which overlap can't unfold a small file into gigabytes of text. A ref that many records have counts once, and an empty one, whose offset may be up to StringBytes, counts nothing.

Every *First*/*Count* pair is a `u32` pair naming a **range** of the table it refers to, inside that table. An empty range has First 0. All others share no record and leave none out, so that no small file can have its records read again and again: in the order of their owners each begins where the one before ended, the first at 0, and the last one ends with the table. **The order of the owners** is the map first, then the tables in the order of the payload, each by index. So Properties holds those of the map, the tilesets, the tile infos, the Wang sets, the layers, the levels and the objects, and Objects holds the tile infos' collision shapes, then the layers' objects. A reader goes through each table once.

| Tileset offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 16 | Texture | `AssetId`, non-zero, listed in the dependencies |
| 16 | 8 | Name | string ref, 1.. bytes |
| 24 | 4 | TileCount | `u32`, 1..65,536 |
| 28 | 4 | Columns | `u32`, 1..TileCount |
| 32 | 4 | TileWidth, TileHeight | `u16` each, 1..4,096 texels |
| 36 | 4 | Margin, Spacing | `u16` each, 0..4,096 texels |
| 40 | 8 | OffsetX, OffsetY | `i32` each, -65,536..65,536 texels |
| 48 | 8 | TileInfoFirst, TileInfoCount | the tileset's TileInfos, tiles ascending and unique |
| 56 | 8 | WangSetFirst, WangSetCount | |
| 64 | 8 | PropertyFirst, PropertyCount | |
| 72 | 8 | Reserved | 0 |

| Layer offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 16 | Name, Class | string refs; the name 1.. bytes |
| 16 | 1 | Kind | `u8`: 0 tiles, 1 IntGrid, 2 objects |
| 17 | 1 | Flags | bit 0 visible, bit 1 bounded, bit 2 y-sort, bit 3 has a render layer, bit 4 has an order; bits 5-7 0 |
| 18 | 2 | RenderLayer, Reserved | `u8` 0..63 (0 without bit 3); `u8` 0 |
| 20 | 4 | Order, Reserved | `i16` (0 without bit 4); `u16` 0 |
| 24 | 8 | OffsetX, OffsetY | `f32` each, finite, texels |
| 32 | 8 | ParallaxX, ParallaxY | `f32` each, finite |
| 40 | 4 | Opacity | `f32`, 0..1 |
| 44 | 4 | Tint | `u32` `0xRRGGBBAA`; `0xFFFFFFFF`: none |
| 48 | 16 | BoundsX, BoundsY, BoundsWidth, BoundsHeight | `i32`, `i32`, `u32`, `u32` cells: bounded, sides 1..16,384 and at most 16,777,216 cells; unbounded, all 0 |
| 64 | 8 | First, Count | tiles and IntGrid: the layer's chunks, sorted by (ChunkY, ChunkX), unique; objects: its objects |
| 72 | 8 | PropertyFirst, PropertyCount | |

**Cells** are `u32`. In a tiles layer, 0 is empty; otherwise bits 0-15 are the local tile id, bits 16-24 the tileset index plus 1 (1..256), bit 25 `FlipX` (Tiled's horizontal), bit 26 `FlipY`, bit 27 `Diagonal`, and bits 28-31 are 0 (bit 28 is reserved for Tiled's hexagonal 120° rotation, section 10). That is `TileCell.RawValue`. In an IntGrid layer a cell is its value, 0..65,535 (LDtk's IntGrid values; 0 empty). Chunks hold only cells inside the layer's bounds when it is bounded, and the importer writes no chunk whose cells are all 0.

**Limits: decision, the ranges stay and the importer checks them before writing** (a layout rule this note sets for the writer, reported in the `26` range like the other rules the pipeline leaves to this note). The pipeline limits each source file (cells per layer, layers, tilesets, objects, points per polygon, properties per object, string length, 64 MiB per file: `docs/design/asset-pipeline.md:567`) but sets no total, so a map inside every pipeline limit can pass a count range above: seventeen 4,096 x 4,096 layers painted everywhere are 17 x 16,384 = 278,528 chunks of 32 x 32 cells, over Chunks' 262,144, and the map and its 256 tileset files, each up to 64 MiB, add up past the other totals: in Tiled JSON a polygon point takes at least 14 bytes (`{"x":0,"y":0},`), so four full files hold at most 19,173,960 points (an upper bound: each polygon also has at most 4,096 points), over Points' 16,777,216; a property takes at least 36 (`{"name":"a","type":"int","value":0},`), so three hold up to 5,592,405, over Properties' 4,194,304; Tiled XML is denser (4 bytes a point, `0,0 `, and 29 a property, `<property name="a" value=""/>`), so fewer files pass them; and two files of long names pass StringBytes' 67,108,864. So before writing a byte, the `TMAP` writer checks every count of the header against its range, then the payload's exact total (the formula below) against the asset database's default `MaxAssetBytes`, 1,610,612,736 bytes (1.5 GiB, `docs/design/assets.md:137`), and fails the import with `BEC2601`, the tilemap importers' code ("unsupported orientation or flag", [pipeline section 4](asset-pipeline.md#4-the-assets-command)), with a message naming the count or the total, its value and its limit; no new code, no change to the pipeline note. A map that cooks therefore always loads with the default options, and the loader's `InvalidData` for a count stays a check against corrupt payloads. The size check is needed even with every count in range: the largest map, which has every count but its levels at the maximum (only a world lists levels, and it has no chunks), is 1,611,092,080 bytes, 479,344 over the limit. **Widening a range** was considered for each count and rejected for all twelve: the largest map is already over `MaxAssetBytes`, so a wider range only moves a big map's failure from the count check to the size check, and Chunks alone at 262,144 is 1,077,936,128 bytes of the total.

**The loader checks**, in order, and fails with `InvalidData` naming the field and, for a record, its index: the length at least 112; version, flags and orientation; the stagger bytes, `ChunkShift`, the tile sizes, `HexSideLength` and the reserved field at 14; the parallax origin, which is finite, and the reserved fields at 28 and 104; each count against its range; a world's chunks, a world's `TilesetSource`, a level's tilesets, and the levels of a map that isn't a world, each of which has to be none; the exact total `112 + 80 Ts + 40 Ti + 32 Ws + 12 Wt + 8 F + 80 L + 4,112 C + 64 Lv + 64 O + 8 P + 32 Pr + S`; the map's property range; then every table in order: every string ref and range valid by the rules above, every reserved field 0, every float finite; each tileset's texture listed in `context.Dependencies`, `Rgba8UnormSrgb`, and big enough for its grid; tile infos ascending, unique and below `TileCount`; frames and Wang tiles naming tiles below their tileset's `TileCount`; Wang colours at most `ColorCount`; each layer's kind, flags and bounds, and its chunks or objects range matching its kind; chunks sorted, unique, in the coordinate range and, when bounded, overlapping the bounds with every cell outside them 0; every cell valid for its layer's kind (a tileset index at most `TilesetCount`, or the world's for a level; a tile below that tileset's `TileCount`; bits 28-31 0; `Diagonal` only on square tiles); then section 8's object, point and property rules; each owner's properties sorted by name (ordinal, as `string.CompareOrdinal`, equal names in source order); a level's `TilesetSource` listed and loaded as a world `TMAP`. A world payload with chunks or a `TilesetSource`, a level payload with tilesets, and a payload with levels that isn't a world are `InvalidData`: only a world lists levels. A valid payload this version can't use (an orientation above 0) is `Unsupported`, as the loader contract asks ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)).

```csharp
namespace BrutalEngine.Tilemaps;

public sealed class TilemapAsset                               // immutable; any thread
{
    public TileOrientation Orientation { get; }
    public int TileWidth { get; }                              // texels
    public int TileHeight { get; }
    public uint BackgroundColor { get; }                       // 0xRRGGBBAA; 0: none
    public Vector2 ParallaxOrigin { get; }                     // texels
    public bool IsWorld { get; }                               // an LDtk world: levels, no cells
    public int TilesetCount { get; }                           // a level: its world's
    public Tileset GetTileset(int index);
    public int LayerCount { get; }
    public TileLayerDefinition GetLayer(int index);
    public bool TryFindLayer(ReadOnlySpan<char> name, TileLayerKind kind, out int index);
    public ReadOnlySpan<TileObject> Objects { get; }           // every object, layers' and collision shapes, in payload order
    public ReadOnlySpan<TileObject> GetObjects(int layer);     // a slice of Objects; empty unless the layer's kind is Objects
    public int LevelCount { get; }
    public ref readonly TilemapLevel GetLevel(int index);
    public TileProperties Properties { get; }
    public ReadOnlySpan<byte> ContentHash { get; }             // SHA-256 of the payload, 32 bytes
}

public sealed class TileLayerDefinition                        // immutable; any thread
{
    public string Name { get; }
    public string Class { get; }
    public TileLayerKind Kind { get; }
    public bool IsBounded { get; }
    public TileRect Bounds { get; }
    public TileLayerStyle Style { get; }
    public TileProperties Properties { get; }
    public int StoredChunks { get; }
}

public sealed class TilemapLoader : IAssetLoader<TilemapAsset> // stateless; thread-safe
{
    public TilemapLoader();
    public AssetKind Kind { get; }                             // TMAP
    public AssetLoaderTraits Traits { get; }                   // Worker, Bytes
    public Result<TilemapAsset> Load(in AssetLoadContext context);
    public void Release(TilemapAsset asset, AssetReleaseReason reason);   // no-op: it owns no native object
}
```

- **The loader** runs on a database worker ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)): it makes no device call and keeps no shared state, so several workers may run it at once. It copies the chunk cells into one managed `uint[]` per layer (load-time work), decodes names once, hashes the payload, and builds each tileset with `TextureHandle` from `context.GetDependencyHandle<TextureAsset>` and `Texture` from `context.GetDependency<TextureAsset>`, which `Create` reads for the grid and format checks only (section 2: the tileset keeps the handle, never the object); a level takes the world's `Tileset` objects from `GetDependency<TilemapAsset>`, which hold handles too. The game registers it (`assets.RegisterLoader(new TilemapLoader())`) before it loads a map, as the loader contract says ([asset note, section 4](assets.md#4-the-loader-contract-and-the-import-seam)) and as the runtime note settles for modules that aren't M2 defaults ([runtime note, Who registers `InputMapLoader`](runtime.md#who-registers-inputmaploader)). `Tilemap.FromAsset` then copies an asset's cells into the map's chunks at the map's `ChunkSize` (load-time work, unmanaged); objects, levels and properties stay in the asset, which is immutable and shared by every map built from it.
- **Hot reload with handles kept valid.** The database swaps a re-imported map behind the same handle, and reloads a map when one of its textures (or a level's world) is swapped or recreated after a device loss, because a dependant is loaded again whenever a dependency changes ([asset note, section 7](assets.md#7-development-mode)). A runtime `Tilemap` is the game's mutable copy, so it follows by one of two rules, which the extractor applies itself (section 9) and a code-first game applies after `Reloaded`: when the new version's `ContentHash` equals the one the map was built from and every tileset keeps its `TileCount` and tile size, `Rebind(asset)` swaps in the new version's tileset objects (same handles, the textures' new sizes) through `ReplaceTileset` and makes the new version its `Source`, keeping every cell and edit; otherwise the map is rebuilt from the new version and edits made at runtime are discarded, logged at `Information`. So a device loss or an edited tileset image never loses edits, and an edited map file shows its new content. Between a texture's swap and the map's reload, the renderer already draws the new texture through the handle (section 5).
- **A version mismatch** is `Unsupported` for a version above 1 and `InvalidData` for 0, as every engine payload ([2D renderer section 5](rendering2d.md#5-atlases-and-sprite-regions)); the asset becomes `Failed`, and a hot reload that fails keeps the old version ([asset note, section 7](assets.md#7-development-mode)). Payload version 2 is reserved for a layout change; M5's orientations need none (section 10). Raising it is the importer's `Version` change in the same commit, as the pipeline's golden-output tests force ([pipeline section 2](asset-pipeline.md#2-the-importer-library)).

### A worked example

A 2 x 2 Tiled map of 16 x 16 tiles, one tileset `ground` (2 tiles in one row of a 32 x 16 texture whose id is `0f8fad5b-d9cb-469f-a165-70867728950e`) and one visible tile layer `floor` with tile 1 of that tileset, flipped horizontally, at cell (1, 0); no properties, objects or levels. 4,395 bytes: the header, one tileset, one layer, one chunk and 11 string bytes. The chunk's 4,096 cell bytes are all zero except cell 1 at `0x124`, so the dump elides them:

```text
0000  01 00 00 00 00 00 00 05 10 00 10 00 00 00 00 00
0010  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0020  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0030  01 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0040  00 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00
0050  00 00 00 00 00 00 00 00 00 00 00 00 0b 00 00 00
0060  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0070  0f 8f ad 5b d9 cb 46 9f a1 65 70 86 77 28 95 0e
0080  00 00 00 00 06 00 00 00 02 00 00 00 02 00 00 00
0090  10 00 10 00 00 00 00 00 00 00 00 00 00 00 00 00
00a0  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
00b0  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
00c0  06 00 00 00 05 00 00 00 00 00 00 00 00 00 00 00
00d0  00 03 00 00 00 00 00 00 00 00 00 00 00 00 00 00
00e0  00 00 80 3f 00 00 80 3f 00 00 80 3f ff ff ff ff
00f0  00 00 00 00 00 00 00 00 02 00 00 00 02 00 00 00
0100  00 00 00 00 01 00 00 00 00 00 00 00 00 00 00 00
0110  00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
0120  00 00 00 00 01 00 01 02 00 00 00 00 00 00 00 00
0130  (zero up to 111f)
1120  67 72 6f 75 6e 64 66 6c 6f 6f 72
```

The cell is `0x02010001`: tile 1, tileset index 0 (stored as 1), `FlipX`. At `PixelsPerUnit` 1 it covers `(16, 0, 16, 16)` in layer space; its pivot is `(24, 16)`, so its instance (section 5) is `Transform = Translate(24, 16)`, `Quad = (-8, -16, 16, 16)` (mirroring about the centred pivot leaves it in place), `Flags = FlipX` and `Uv = (0.5, 0, 0.5, 1)`.

## 8. Object layers and per-map data

```csharp
namespace BrutalEngine.Tilemaps;

public readonly struct TileObject                              // immutable; any thread; valid while its asset is
{
    public int Id { get; }                                     // Tiled's object id; LDtk: 1-based in its layer
    public int Layer { get; }                                  // its layer's index; -1: a tile's collision shape
    public string Name { get; }
    public string Class { get; }                               // Tiled's class; LDtk's entity identifier
    public TileObjectShape Shape { get; }
    public Vector2 Position { get; }                           // texels in layer space (below)
    public Vector2 Size { get; }                               // texels; 0 for points, polygons and polylines
    public float Rotation { get; }                             // radians, clockwise on screen, about Position
    public bool Visible { get; }
    public TileCell Tile { get; }                              // Tile shapes; else Empty
    public ReadOnlySpan<Vector2> Points { get; }               // polygons 3..4,096, polylines 2..4,096; texels from Position
    public TileProperties Properties { get; }
}

public readonly struct TileProperty                            // immutable; any thread
{
    public string Name { get; }
    public TilePropertyType Type { get; }
    public bool GetBool();                                     // each getter: InvalidOperationException for another type
    public int GetInt();
    public double GetFloat();
    public string GetString();                                 // decoded at load: no allocation
    public uint GetColor();                                    // 0xRRGGBBAA
    public AssetId GetFile();                                  // none: a file that isn't an asset
    public int GetObject();                                    // an index into the asset's Objects; -1: none
    public TileCoord GetPoint();                               // LDtk points, in cells
    public TileCell GetTile();                                 // LDtk tile fields
}

public readonly struct TileProperties                          // a view of one owner's properties
{
    public int Count { get; }
    public TileProperty this[int index] { get; }
    public bool TryFind(ReadOnlySpan<char> name, out TileProperty property);    // the first of that name
    public int FindAll(ReadOnlySpan<char> name, out int first);                 // array fields: their count
}

public readonly struct TilemapLevel                            // immutable; any thread
{
    public AssetRef<TilemapAsset> Map { get; }                 // the level's own TMAP
    public string Name { get; }
    public string Iid { get; }
    public Vector2 WorldPosition { get; }                      // texels
    public Vector2 Size { get; }                               // texels
    public int Depth { get; }
    public uint BackgroundColor { get; }
    public TileProperties Properties { get; }
}
```

| Object offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 4 | Id | `u32` |
| 4 | 16 | Name, Class | string refs |
| 20 | 1 | Shape | `u8`: 0 rectangle, 1 point, 2 ellipse, 3 polygon, 4 polyline, 5 tile |
| 21 | 1 | Flags | bit 0 visible; others 0 |
| 22 | 2 | Reserved | 0 |
| 24 | 20 | X, Y, Width, Height, Rotation | `f32` each, finite; sizes >= 0; rotation in radians |
| 44 | 4 | Cell | shape 5: a non-empty tile cell; else 0 |
| 48 | 8 | PointFirst, PointCount | polygons 3..4,096, polylines 2..4,096, others 0 |
| 56 | 8 | PropertyFirst, PropertyCount | 0..256 properties |

| Property offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 8 | Name | string ref, 1.. bytes |
| 8 | 1 | Type | `u8`, a `TilePropertyType` (0..8) |
| 9 | 7 | Reserved | 0 |
| 16 | 16 | Value | bool: `u8` 0 or 1; int: `i32`; float: `f64`, finite; string: a string ref; colour: `u32`; file: an `AssetId` (zero: none); object: `u32` index or `0xFFFFFFFF`; point: two `i32`; tile: a cell; the rest 0 |

- **What M2 gives the game** is typed records: the game reads a map's objects and spawns its own entities from them, by `Class` and properties (a spawn point, a door with a `target` object reference, an enemy with a `speed`). Prefab instancing from objects waits for the M3 scene serialisers ([ADR-0022](../adr/0022-text-scenes.md)): a later "object to prefab" rule is additive, because a `TileObject` already carries everything a prefab instance would be made from.
- **Positions** are the source's, in texels of layer space: Tiled's `x`, `y` (the top-left of rectangles and ellipses, the point itself, the first vertex's origin for polygons and polylines, and the bottom-left of tile objects, Tiled's default alignment for orthogonal maps), with `rotation` turned from degrees into radians by the importer (`degrees * (π / 180)` in `f32`, an exact-arithmetic operation the pipeline allows, [pipeline section 2](asset-pipeline.md#2-the-importer-library)); LDtk entities have their pivot applied so `Position` is the top-left, like a Tiled rectangle. `Tilemap.GetCellBounds` and the layer transform convert them to world space like cells.
- **Properties** are the seven types the pipeline imports from Tiled (bool, int, float, string, colour, file as an asset id, object reference, [pipeline section 3](asset-pipeline.md#3-importers)) plus LDtk's point and tile fields; LDtk's multi-line and enum fields are strings, and an array field is consecutive properties with one name, in order (`FindAll`). An object reference is an index into the same payload's objects; LDtk references to an entity in another level are stored as the target's iid in a string property. Maps, tilesets, tiles, Wang sets, layers, objects and levels all carry properties, so `TileProperties` is the one reader. `TryFind` and `FindAll` are binary searches over names sorted at cook time, comparing with `ReadOnlySpan<char>`; no allocation.
- **Per-map data**: the map's properties, background colour and parallax origin; an LDtk world's levels with their positions, sizes, depths and their own `TMAP` ids, which a game loads as it moves (`AssetRef<TilemapAsset>`), and whose layers and objects the level payload holds.

## 9. World integration

```csharp
namespace BrutalEngine.Tilemaps.Extract;

[Component]
public partial struct Tilemap2D                                // 48 bytes; serialised in scenes (ADR-0022)
{
    public AssetRef<TilemapAsset> Map;
    public RenderLayer Layer;                                  // for layers whose style sets none
    public short Order;                                        // base order: layer i draws at Order + i (section 3)
    public uint Color;                                         // 0xRRGGBBAA, multiplies every layer; 0 is read as white
    public AssetRef<Material> Material;                        // none: the built-in sprite material (#293)
}

public sealed record TilemapExtractorOptions
{
    public required EcsWorld World { get; init; }
    public required AssetDatabase Assets { get; init; }
    public required Renderer2D Renderer { get; init; }
    public TilemapStorage Storage { get; init; } = new();     // every map this extractor builds
    public int MaxResidentChunks { get; init; } = 512;       // per map
    public int MaxRebuildsPerFrame { get; init; }            // per map; 0: no limit
}

public sealed class TilemapExtractor : IDisposable            // one per world; the world's owner thread
{
    public TilemapExtractor(TilemapExtractorOptions options);
    public EcsWorld World { get; }
    public int Unresolved { get; }                            // maps the last Sync couldn't resolve
    public int UnresolvedMaterials { get; }                   // maps the last Extract drew with the built-in material
    public int SaturatedLayerOrders { get; }                  // maps the last Extract drew with saturated layer orders
    public bool LoadTimeWork { get; }                         // the last Sync or Extract built, rebuilt or logged
    public TimeSpan AnimationTime { get; set; }
    public Vector2 ParallaxReference { get; set; }           // world units; usually the main camera's position
    public void AdvanceAnimation(TimeSpan delta);
    public void Sync();                                       // builds, rebinds and disposes runtime maps
    public bool TryGetMap(Entity entity, [NotNullWhen(true)] out Tilemap? map);
    public bool TryGetLayerTransform(Entity entity, int layer, out Matrix3x2 transform);   // as last drawn
    public int Extract(FramePacket2D packet, ReadOnlySpan<Rect2D> visibleBounds, float alpha);   // appends
    public void Dispose();
}
```

- **The components.** A map entity has `LocalTransform2D`, `WorldTransform2D` ([world note, section 8](world.md#8-hierarchy-and-transforms)) and `Tilemap2D`, an unmanaged component with an asset reference ([world note, section 3](world.md#3-components-and-the-registry); [asset note, section 1](assets.md#references-from-scenes-and-code)). It may also have the renderer's `InterpolatedTransform2D`, and then gets `TransformHistory2D` from the renderer's attach system like any sprite ([2D renderer section 7](rendering2d.md#7-world-extract-culling-and-interpolation)). Tilemaps adds no component of its own beyond `Tilemap2D` and no system, so it needs no World change.
- **Runtime maps.** `Sync` runs one query (`Read<Tilemap2D>`, [world note, section 5](world.md#5-queries)) and keeps one `Tilemap` and one `TilemapRenderer` per entity: a new entity, or one whose `Map` changed, gets them built from the asset (`Tilemap.FromAsset`, load-time work: `LoadTimeWork` is set); an entity no longer matched (destroyed, or the component removed) has them disposed; a map whose asset object changed (`TryGet` returns another object than the one it was built from) is rebound or rebuilt by section 7's rule. It resolves through `AssetDatabase.TryGet(reference, out asset)` and holds no reference: the scene's load group keeps the map loaded, as the sprite extractor does ([2D renderer section 7](rendering2d.md#7-world-extract-culling-and-interpolation)). An unresolved map (missing, failed or still loading) has no runtime map (one built earlier is disposed at that `Sync`, so no draw uses texture handles of an unloaded map), is counted in `Unresolved`, and in development builds is warned about once per reference from a set sized at construction, as the sprite extractor warns. `Extract` calls `Sync` first, so a game only calls it itself to edit a map before the first `Extract` of a frame (`TryGetMap` in `Update` of the first frame after a spawn).
- **How a map's origin follows `WorldTransform2D`.** `Extract` runs a second query (`Read<WorldTransform2D>`, `Read<Tilemap2D>`, `OptionalRead<TransformHistory2D>`) and draws each runtime map with `TilemapDraw2D.Transform` set to the entity's world matrix, interpolated by `alpha` exactly as sprites are when the history is `Written` ([2D renderer section 7](rendering2d.md#7-world-extract-culling-and-interpolation)), and `Layer`, `Order`, `Color` from the component, `PickId = entity.RawValue` and `ParallaxReference` from the extractor. **The material**, as the sprite extractor resolves `SpriteRenderer2D.Material` (the 2D renderer note's section 7, as [the materials note, section 4](rendering2d-materials.md#4-material-assets) changes it): none is the built-in sprite material (`default`); otherwise `AssetDatabase.TryGet(Material, out material)` (one hash lookup per map, no reference taken, no allocation), writing `material.Handle` to the draw. A material that doesn't resolve (missing, failed or still loading) draws the map with the built-in sprite material, not the placeholder, and is counted in `UnresolvedMaterials`; code-created materials reach maps through `TilemapDraw2D.Material`, which stays a `MaterialHandle` because packets carry handles. The runtime maps' renderers get the extractor's `Assets`, so tileset textures resolve at each draw (section 5). `TransformSystem` runs last in `PostUpdate` ([world note, section 8](world.md#8-hierarchy-and-transforms)), before `Extract` in the frame ([runtime note, section 4](runtime.md#4-the-frame-loop)), so a moved map draws at its new place in the same frame. A map scaled or rotated by its transform draws scaled or rotated, with section 5's seam caveat.
- **The extract into the renderer** is section 5's `Draw` per map: retained draws and, for y-sorted layers, sprites, appended to the frame's packet after the sprite extractor has filled it. Several worlds (the editor's edit and play worlds) each have their own extractor, runtime maps and packet ([2D renderer, Several worlds](rendering2d.md#several-worlds)): nothing is shared but the immutable assets.
- **Queries a game runs** are its own: `TryGetMap(entity, ...)` then `GetTile`, `GetValue` and the edit calls; `TryGetLayerTransform` and `LayerToCell` for "which cell is under this point". The extractor makes no structural change, so it needs no command buffer.
- **What a text scene saves** ([ADR-0022](../adr/0022-text-scenes.md)): the map entity's components, `Tilemap2D` among them, through the M3 generator's serialisers like any unmanaged component with `AssetRef<T>` fields: `Map` and `Material` are each saved as the referenced asset's GUID text ([asset note, section 1](assets.md#references-from-scenes-and-code)), as `SpriteRenderer2D.Material` is ([the materials note, section 4](rendering2d-materials.md#4-material-assets)), and resolved again at load by the scene's load group. So an `AssetRef<T>` field needs the serialisers' support for asset references, which every scene component with a reference shares, and nothing Tilemaps-specific; a runtime `MaterialHandle` is never saved. **Tile data is always an asset, never scene data:** a map cooked from Tiled or LDtk, and later a map painted in the editor, which the editor saves as its own map file (Editor needs). The runtime `Tilemap` is play state: edits made while a game runs aren't saved by a scene, and a game that wants them in a save file records them with `TileChangeList` (section 4).

## 10. Later orientations and collision

- **Orientations (M5).** The format reserves `Orientation` (1-3), `StaggerAxis`, `StaggerIndex` and `HexSideLength` in the header, and bit 28 of a cell for Tiled's hexagonal 120° rotation (section 7); an M2 loader returns `Unsupported` for a non-zero orientation instead of misreading it, and the importers reject such maps with `BEC2601` until then ([pipeline section 3](asset-pipeline.md#3-importers)). The API names its grid only through `TileOrientation` (new members are additive), `LayerToCell` and `GetCellBounds` (whose results become orientation-aware), and the renderer's instance building (internal), so isometric, staggered and hexagonal maps add behaviour and enum members without changing a signature or the payload's version. Chunks stay square in cell coordinates in every orientation, so storage, editing and dirty tracking don't change.
- **Collision (M5).** Generation into Physics2D goes through the listed `Tilemaps -> Physics2D` edge and reads only public data: each tile's collision shapes (`TileDefinition.Collision`, tile texels), each cell's tile and `TileTransform` (to flip and transpose the shapes as section 5 does the image), the tile and grid sizes and `PixelsPerUnit`, the layer's draw transform (offset; parallax layers don't collide), LDtk IntGrid values for layers used as collision masks, and `GetChunkVersion` to regenerate only changed chunks. Shapes are stored in format version 1 now (section 2), so M5 needs no format change; merging them into optimal polygons is that milestone's note.

## 11. Host integration, threading, ownership and allocation

The calls per frame, on the world's owner thread (the main thread, which is also the device's in a host), and the Runtime phases they belong to (`IFrameModule`, `docs/design/runtime.md:246-253`):

| Phase | Calls | Notes |
|-------|-------|-------|
| `FixedUpdate`, `Update` (game systems) | `TryGetMap`, then `Apply`, `SetTile`, `AutoTiler` and the reads | edits; nothing to call from Tilemaps |
| `Extract` | after the 2D module's `packet.Clear()` and sprite extract: `tilemaps.AdvanceAnimation(frame.Timing.Delta)`, then `tilemaps.Extract(packet, visibleBounds, frame.Timing.Alpha)` | "the only phase that reads the world" (`docs/design/runtime.md:249`); rebuilds and animation run here |
| `Prepare`, `Record` | the 2D renderer's own calls | retained batches upload their dirty ranges in `Record` |
| `EndFrame` | `MarkFrameNonSteady()` when `tilemaps.LoadTimeWork` | |

- **The game-side module.** The Runtime's M2 defaults are the debug overlay, Assets, Audio and Input ([runtime note, section 13](runtime.md#13-default-modules)), so Tilemaps, like Rendering2D, is driven by the game, and asks nothing of the Runtime: the game creates the extractor in its 2D module's `Start`, after the renderer (it needs `Renderer2D`), and adds the two `Extract` calls after its sprite extract. `visibleBounds` are the views' `Camera2D.ComputeView(width, height, viewport).VisibleBounds`, with the swapchain's size from `GetSwapchainInfo` ([graphics note section 3](graphics.md#3-swapchains)), the same numbers `Prepare` will use. `FrameTiming.Delta` is the frame's measured time (`docs/design/runtime.md:311`), so tile animation follows wall time and pauses with the game only if the game stops advancing it; a replay advances it by the fixed steps instead.
- **Minimised and paused frames.** Minimised iterations run no `Extract` ([runtime note, section 4](runtime.md#4-the-frame-loop)), so nothing is rebuilt or animated and the clock doesn't move; the next rendered frame catches up on every dirty visible chunk at once. Edits made meanwhile are kept in chunk versions, so no path loses one.
- **Threads.** `Tilemap`, `TileLayer`, `TileChangeList` and `AutoTiler` belong to the thread that created them and check it with Core's `ThreadAffinity` in every member, throwing `WrongThreadException` naming the API; `TilemapRenderer` and `TilemapExtractor` check the renderer's and the world's owner thread the same way. Immutable data (`TilemapAsset`, `Tileset`, `TileLayerDefinition`, `AutoTileRuleSet`, the values and views of section 8) may be read from any thread. No Tilemaps type starts a thread.

| Type | Threads | Ownership | Allocation |
|------|---------|-----------|------------|
| `TileCoord`, `TileRect`, `TileCell`, `TileChange`, `TileFrame`, `TileLayerStyle`, `TilemapDraw2D`, `TilemapRendererStatistics`, `AutoTileRule`, the enums | any (values) | values | none |
| `TileObject`, `TileProperty`, `TileProperties`, `TilemapLevel` | any | views of their asset's arrays | none |
| Options records, `TileDefinition` | any (immutable) | the caller's | at creation |
| `TilemapAsset`, `TileLayerDefinition`, `Tileset` (cooked) | any (immutable) | the asset database's; a tileset holds its texture's handle, not the texture | at load, on a worker |
| `Tileset` (code-built), `AutoTileRuleSet` | any (immutable) | the caller's | `Create`, `FromWangSet` |
| `TilemapLoader` | any (stateless) | the caller registers it | `Load` (load time) |
| `Tilemap`, `TileLayer` | the creating thread | the creator; a map owns its layers and chunks | construction, `FromAsset`, `AddLayer`; edits unmanaged only |
| `TileChangeList`, `AutoTiler` | the creating thread | the creator | construction; growth unmanaged only |
| `TilemapRenderer` | the renderer's owner thread | the creator; it owns its retained batches and scratch | construction; the first use of each pool batch |
| `TilemapExtractor`, `Tilemap2D` | the world's owner thread | the caller; the extractor owns its runtime maps and renderers | construction; a map built or rebuilt; a first warning per reference |

**Zero managed bytes per steady frame.** These allocate nothing (a test measures each across 1,000 frames, section 13): `GetTile`, `GetValue`, `Contains`, `ReplaceTileset`, `Rebind`, `Apply`, `ApplyReverse`, `SetTile`, `SetValue`, `Fill`, the chunk API, `LayerToCell`, `GetCellBounds`, `TileChangeList.Add` and `Clear`, `AutoTiler.Paint`, `Erase` and `Retile` once their scratch has grown, `AutoTileRuleSet.Resolve` and `IsMember`, every `Tileset` lookup, `TileProperties.TryFind` and `FindAll`, property getters (strings are decoded at load), `TilemapRenderer.Draw` with every visible chunk resident (its texture lookups included), `AdvanceAnimation`, `GetLayerTransform`, `Statistics`, and `TilemapExtractor.Sync`, `Extract`, `TryGetMap` and `TryGetLayerTransform` when no map is built or rebuilt. **These allocate** and are load-time work: loads, `Tileset.Create`, `Tilemap` construction, `FromAsset`, `AddLayer`, the first use of each pooled retained batch, `AutoTileRuleSet.Create` and `FromWangSet`, the extractor's construction, building and rebuilding runtime maps, and its first warning for each unresolved reference; the extractor reports those in `LoadTimeWork`. Chunk storage, change lists and scratch grow unmanaged only, from the given `INativeAllocator`; tests pass a `TrackingAllocator` and call `ThrowIfLeaks()` after disposing.

## 12. Failure modes

| Failure | Result |
|---------|--------|
| A `TMAP` payload breaks a rule of section 7 or 8; a texture or world dependency of the wrong kind or format | The loader's `InvalidData` naming the field and record; the asset is `Failed`; a failed hot reload keeps the old version |
| A newer payload version; a reserved orientation | `Unsupported` |
| A missing dependency (a tileset texture or a level's world not loaded or failed) | The database fails the map before its loader runs ([asset note, section 3](assets.md#3-the-database)); the cook reports it first as `BEC3001`, naming the atlas when the texture is an atlas member ([pipeline section 1](asset-pipeline.md#creating-missing-meta-files)) |
| A `Tilemap2D` whose map is missing, failed or still loading | No runtime map; counted in `Unresolved`; a development build warns once per reference; nothing throws |
| A `Tilemap2D` whose material is missing, failed or still loading | Drawn with the built-in sprite material; counted in `UnresolvedMaterials`; nothing throws |
| A tileset texture that doesn't resolve at a draw; a tileset with a handle drawn without `Assets`; a handle of an unloaded map | Its chunks aren't drawn and `UnresolvedTextures` counts them; `InvalidOperationException` naming the tileset; the database's `StaleHandleException` |
| A map or tileset count over its payload range, or a payload over the default `MaxAssetBytes`, at import | `BEC2601` naming the count or the total and its limit; nothing written (section 7) |
| An out-of-range cell on a bounded layer, or outside the cell range; a chunk coordinate never stored for `GetChunkVersion` | `ArgumentOutOfRangeException` naming the layer and cell; `GetChunkVersion` returns 0 |
| An invalid change: an unknown tileset or tile, `Diagonal` on non-square tiles, a tile cell on an `IntGrid` layer or a value on a tiles layer | `ArgumentException` naming the layer, the change's index and the field; nothing written |
| Invalid options: a chunk size other than 8, 16, 32 or 64, a non-positive `PixelsPerUnit`, a tileset grid that doesn't fit its texture, a rule set with invalid masks | `ArgumentException` or `ArgumentOutOfRangeException` naming the option |
| A Wang set the M2 model can't use (`corner`, or several colours) | `FromWangSet` returns `Unsupported` |
| More visible chunk and tileset pairs than `MaxResidentChunks` | Those past it aren't drawn; `Skipped` counts them; one `Warning` |
| `Order + LayerCount - 1` above 32,767 | The top layers draw at 32,767 in the renderer's third-key order, not index order; `SaturatedLayers` counts them; the extractor warns once per map and counts it in `SaturatedLayerOrders`; nothing throws |
| A property read as another type | `InvalidOperationException` naming the property and both types |
| Wrong thread; use after `Dispose`; an index out of range | `WrongThreadException`; `ObjectDisposedException`; `ArgumentOutOfRangeException` |

## 13. Testing

In `tests/BrutalEngine.Tilemaps.Tests` and `tests/BrutalEngine.Tilemaps.Golden`, on Windows and Linux CI.

- **Pure unit and property tests** (no GPU): `TileCell`'s encoding for every field, flag and reserved bit; `TileRect.Contains` at each edge; tileset grids against hand-computed texel rectangles with margins and spacing; coordinate round trips (CsCheck: `LayerToCell` of every point inside `GetCellBounds(c)` is `c`, at both edges and for negative cells, with tile sizes that are and aren't exact); chunk addressing for negative and positive cells; the instance geometry of all eight flip and transpose combinations on an asymmetric 2 x 2-texel tile against hand-computed corners, and of a tile larger than the grid; layer order and render layers from styles and draws; parallax against Tiled's formula; the animation frame for times on and around every frame boundary, the wrap, and one long run, with the same frames for the same time sequence (property); auto-tiling against hand-computed fixtures for every `Edge4` mask and the 47 `Blob47` masks, corner cleaning, variants by cell hash, the fallbacks, and determinism (CsCheck: random paints in random orders give the same layer); `FromWangSet` for each Wang set type and colour count; the payload: every check of sections 7 and 8 with one row per field and each side of every limit, the worked example's 4,395 bytes as a fixture, written by a reference writer in the test project from the tables, not from the loader; hot reload: `Rebind` keeps edits on an equal hash and a rebuild discards them otherwise, and **the frame between a tileset texture's swap and the map's reload** (the map's reload held on a gated worker in the test): `Draw` uses the new texture's view, the released one appears in no retained draw or sprite (the test's texture loader records every view it releases), the same holds for a y-sorted layer, and after the reload an equal-size texture keeps every edit; tileset textures resolved once per draw, `UnresolvedTextures` for one that doesn't resolve, the throw without `Assets`; the material: none, a loaded material's handle, and missing, failed and loading ones drawn with the built-in material and counted; `Order + i` with `Order + LayerCount - 1` at exactly 32,767 (every layer in index order, `SaturatedLayers` 0) and one above it (the top layer at 32,767, `SaturatedLayers` 1), the value capped at 32,767 with 4,096 layers and a base order of 32,767, the extractor's one `Warning` per map across many frames, and `SaturatedLayerOrders`; `Unmatched` for a complete and an incomplete set of each model, counting canonical masks only; the importer-side limits land with the pipeline's row P35 ("the tilemap output", `docs/design/asset-pipeline.md:684`), whose issue carries the `TMAP` writer's count and total checks of section 7 with a test on each side of every count and of the total.
- **The reference model** (the issue's dirty-tracking check): random sequences of `Apply`, `ApplyReverse`, `Fill` and `SetValue` against a dictionary model; after each step every cell, each chunk's version (moved exactly when one of its values changed), the layer's `Version`, and an inverse that restores the model. Growth rows grow the chunk table, a change list and the auto-tiler's scratch well past their initial capacity in one go and check every entry.
- **Renderer tests** over the 2D renderer's conformance device: retained draws per chunk and tileset with their transform, colour, order and pick id; visible-chunk selection for one and two views, overlapping views, the one-cell margin and the stored-chunk walk; residency reuse order and `Skipped`; the rebuild budget and `Deferred`; only changed animated instances rewritten (`AnimatedWritten`); y-sorted layers as sprites with pivots at the feet; `LoadTimeWork` exactly on the frames section 11 names.
- **Allocation tests** (`GC.GetAllocatedBytesForCurrentThread`, background GC off in the project): 1,000 frames of edits, rebuilds, animation and extraction of a 256 x 256 four-layer map allocate 0 bytes.
- **Loader tests over fixtures:** small Tiled (`.tmj` and `.tmx`, finite and infinite, flips, oversized tiles, animations, Wang sets, objects of every shape, every property type) and LDtk (a world with two levels, IntGrid, auto-layer and stacked tiles, entities with fields) sources committed under `tests/fixtures/assets/` with a `LICENSES.md` ([pipeline section 8](asset-pipeline.md#8-testing)), cooked by the pipeline's importers, then loaded and checked here.
- **GPU and golden tests** (`[Trait("Category", "Gpu")]`, lavapipe in CI, the RTX 2070 SUPER locally, recorded in each PR), compared with TestUtilities' `ImageDiff` as the renderer's golden tests are ([2D renderer section 13](rendering2d.md#13-testing)): a map at pixel-perfect scales 1 to 3 with no seams between tiles or chunks, the same map at a fractional zoom with a spaced tileset, all flips, layer order and parallax, an animated tile at two times, a y-sorted layer against sprites. Each test project keeps at least one test without the trait, because the build-test job runs none of them and a project with nothing to run fails there (`.github/scripts/gpu-tests.sh:16-17`).
- **The large-map benchmark** on the reference machine: a 4,096 x 4,096 map of four layers panned at 1080p and zoom 1, with water animation and one edit per frame; it records `Extract`'s CPU time per frame (visible-chunk selection, rebuilds, animation and draws) and the retained uploads, beside the renderer's 100,000-sprite benchmark, and checks the frame stays inside the maintainer's 8.3 ms CPU budget ([2D renderer, Purpose](rendering2d.md#purpose)) with 0 managed bytes over 1,000 frames.

Mutation self-checks, for example: forget to bump a chunk's version, bump it on an unchanged value, record the inverse after writing, apply an inverse forwards, swap Tiled's flip bits without `Diagonal`, skip corner cleaning, give each chunk its own transform.

### Issue split

Counted as in the 2D renderer note's split ([2D renderer section 14](rendering2d.md#14-issue-split)): source with every XML doc section in units measured on `main`; one `PublicAPI.Unshipped.txt` line per public type and member, compiler-generated record members included; tests at the measured ratio of the row's closest analogue on `main`, plus any fixed part the row names. Project scaffolding has no tests of its own.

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

| Tests | Ratio or lines | Measured on `main` |
|-------|---------------:|--------------------|
| Values and parsing | 1.6 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs` 597 and `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` 204, for the 495 of `src/BrutalEngine.Platform/Vfs/VfsPath.cs` and `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` |
| Checks | 1.6 × src | `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs` 390, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs` 273 and `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs` 258, for `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`'s 565 |
| Stateful services | 1.5 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs` 438, for `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`'s 291 |
| Renderers | 2.0 × src | `tests/SpriteStress.Tests/Rendering/SpriteRendererTests.cs` 465, `tests/SpriteStress.Tests/Rendering/SpriteRendererGpuTests.cs` 145, `tests/SpriteStress.Tests/Rendering/SpriteRig.cs` 280 and `tests/SpriteStress.Tests/Rendering/LossProbe.cs` 59, for the 481 of `samples/SpriteStress/Rendering/SpriteRenderer.cs`, `samples/SpriteStress/Rendering/SpriteInstance.cs` and `samples/SpriteStress/Rendering/SpriteShaders.cs` |
| `P`: a property test class | 204 | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` |
| `M`: a reference-model property test | 358 | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemModelTests.cs` |
| `F`: a fixture-driven decoder test class | 326 | `tests/BrutalEngine.Runtime.Tests/Imaging/PngDecoderTests.cs` |
| `G`: a golden-image test class | 80 | `tests/BrutalEngine.Graphics.Conformance/Passes/GoldenTests.cs` |
| `B`: a benchmark class | 119 | `tests/BrutalEngine.Benchmarks/TransformBenchmarks.cs` |

In the Scope column each term is its lines, then its unit in parentheses; Src is their sum; "Tests from" is the row's ratio times its source without scaffolding, plus any fixed part; Counted is Src + API + Tests. The rows share one project and one `PublicAPI.Unshipped.txt`, so they run one at a time in this order unless their blockers allow otherwise. Every row's blockers reach the sibling rows that add the types its API uses, checked over the three notes' split tables: asset ids (A1) for T3, rectangles (R1) for T6, render layers (R2) for T7, asset references (A35) for T15, the material reference (M15) for T29, and textures, handles and the database through T5's A31; later rows reach them through their own blockers. A member whose type a later row adds is listed in that row: `Tilemap.GetLayer` in T9, `Tilemap.Source` in T14, `TilemapAsset.GetLayer` and `GetLevel` in T15, `TileLayer.Properties` in T21, the renderer's texture handles in T27. Rows from T25 on need the 2D renderer's retained batches and extract on `main`; T31 needs the importers.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests from | Tests | Counted |
|-------|------------|---------------------|----:|----:|------------|------:|--------:|
| T1 feat(tilemaps): add the Tilemaps project with tile coordinates | this note | project scaffolding 35 (S); `TileCoord` 35 (V); `TileRect` 35 (V); `IsEmpty`, `Contains` 26 (2 D); `TileTransform` 27 (E4) | 158 | 31 | 1.6 × 123 | 197 | 386 |
| T2 feat(tilemaps): add tile cells and frames | T1 | `TileCell` 105 (ID); `Tileset`, `Tile`, `Transform`, `IsEmpty`, `RawValue`, `FromRawValue`, `Empty` 91 (7 D); rules: the bit layout, reserved bits 48 (2 R); `TileFrame` 35 (V) | 279 | 25 | 1.6 × 279 | 446 | 750 |
| T3 feat(tilemaps): add tile properties | T2; the asset note's A1 | `TilePropertyType` 47 (E9); `TileProperty`'s `Name`, `Type` and nine getters 143 (11 D); `TileProperties`' `Count` and indexer 26 (2 D); `TryFind`, `FindAll` 48 (2 L) | 264 | 27 | 1.6 × 264 | 422 | 713 |
| T4 feat(tilemaps): add tile objects and definitions | T3 | `TileObjectShape` 35 (E6); `TileObject`'s members 156 (12 D); `TileDefinition` 65 (5 D) | 256 | 38 | 1.6 × 256 | 410 | 704 |
| T5 feat(tilemaps): add tileset options | T4; the asset note's A31 | `TilesetOptions` 156 (12 D); rules: the grid fits the texture, the texture's format, unique definitions with frames in range 72 (3 R) | 228 | 31 | 1.6 × 228 | 365 | 624 |
| T6 feat(tilemaps): create tilesets and look up tiles | T5; the 2D renderer note's R1 | `Create` 24 (L); `Name`, `TextureHandle`, `Texture`, `TextureWidth`, `TextureHeight`, `TileWidth`, `TileHeight`, `Columns`, `TileCount`, `Margin`, `Spacing`, `OffsetX`, `OffsetY`, `WangSetCount` 182 (14 D); `GetTexels`, `GetUv` 48 (2 L); `GetDefinition`, `IsAnimated` and the dense index 24 (L) | 278 | 19 | 1.6 × 278 | 445 | 742 |
| T7 feat(tilemaps): add layer options and styles | T6; the 2D renderer note's R2 | `TileLayerKind` 23 (E3); `TileLayerStyle` 117 (9 D); `TileLayerOptions` 52 (4 D) | 192 | 43 | 1.6 × 192 | 307 | 542 |
| T8 feat(tilemaps): add maps | T7 | `TilemapStorage` 52 (4 D); `TilemapOptions` 52 (4 D); their validation 24 (R); `Tilemap`'s constructor, `Name`, `TileWidth`, `TileHeight`, `ChunkSize`, `PixelsPerUnit`, `TilesetCount`, `GetTileset`, `ReplaceTileset`, `LayerCount`, `Dispose` 143 (11 D) | 271 | 43 | 1.5 × 271 | 406 | 720 |
| T9 feat(tilemaps): store layer cells in sparse chunks | T8 | `TileLayer`'s `Map`, `Index`, `Name`, `Kind`, `IsBounded`, `Bounds`, `Style`, `Contains`, `GetTile`, `GetValue` 130 (10 D); `Tilemap`'s `GetLayer`, `TryFindLayer`, `AddLayer` 39 (3 D); the chunk table 24 (L); rules: growth by doubling, the cell range, bounded layers, unstored chunks read empty 96 (4 R) | 289 | 13 | 1.5 × 289 | 434 | 736 |
| T10 feat(tilemaps): add change lists | T9 | `TileChange` 35 (V); `TileChangeList`'s constructor, `Count`, `Changes`, `Add`, `Clear`, `Dispose` 78 (6 D); growth 24 (R) | 137 | 18 | 1.5 × 137 | 206 | 361 |
| T11 feat(tilemaps): apply edits and version chunks | T10 | `Apply`, `ApplyReverse` 48 (2 L); `SetTile`, `SetValue`, `Fill` 39 (3 D); `Version`, `ChunkCount`, `GetChunkCoord`, `TryGetChunk`, `GetChunkVersion` 65 (5 D); rules: validation before any write, versions only on a changed value, the inverse 72 (3 R) | 224 | 10 | 1.5 × 224 | 336 | 570 |
| T12 feat(tilemaps): convert between layer space and cells | T11 | `LayerToCell`, `GetCellBounds` 48 (2 L); rules: floor for negative cells, exact edges 48 (2 R) | 96 | 2 | 1.6 × 96 + P 204 | 358 | 456 |
| T13 test(tilemaps): model-test edits and chunk versions | T11 | the reference model of the testing section, no source | 0 | 0 | 1.5 × 0 + M 358 | 358 | 358 |
| T14 feat(tilemaps): add map assets | T12 | `TileOrientation` 15 (E1); `TilemapAsset`'s members but `GetLayer` and `GetLevel` 195 (15 D); `Tilemap`'s `Source` 13 (D) | 223 | 18 | 1.6 × 223 | 357 | 598 |
| T15 feat(tilemaps): add layer definitions and levels | T14; the asset note's A35 | `TileLayerDefinition` 104 (8 D); `TilemapLevel` 104 (8 D); `TilemapAsset`'s `GetLayer`, `GetLevel` 26 (2 D) | 234 | 20 | 1.6 × 234 | 374 | 628 |
| T16 feat(tilemaps): read the map header | T15 | the reader 24 (L); checks: the length, version, flags, orientation, reserved fields, chunk shift, tile size, tileset source, the map's property range 180 (9 C) | 204 | 0 | 1.6 × 204 | 326 | 530 |
| T17 feat(tilemaps): check counts, the total and strings | T16 | checks: the twelve counts, the exact total, string refs and UTF-8 280 (14 C) | 280 | 0 | 1.6 × 280 | 448 | 728 |
| T18 feat(tilemaps): check tilesets, frames and Wang sets | T17 | checks: the texture listed, its format, the grid fits, name, tile count, columns, tile size, margin and spacing, offsets, tile infos ascending and in range, frames' tiles and durations, collision ranges, Wang set type and colours, Wang tiles 280 (14 C) | 280 | 0 | 1.6 × 280 | 448 | 728 |
| T19 feat(tilemaps): check layers, chunks and cells | T18 | checks: kind, flags, render layer, order, offsets and parallax, opacity, bounds, ranges by kind, chunks sorted and unique, the chunk range, cells outside bounds, the cell encoding by kind, `Diagonal` on square tiles, world and level payloads 280 (14 C) | 280 | 0 | 1.6 × 280 | 448 | 728 |
| T20 feat(tilemaps): check objects, points, properties and levels | T19 | checks: shape, flags, sizes, points by shape, tile cells, point values, property type, value by type, names sorted, object references, level ids, level sizes, the world source 260 (13 C) | 260 | 0 | 1.6 × 260 | 416 | 676 |
| T21 feat(tilemaps): load maps and build runtime maps | T20; the asset note's A14 and A31 | `TilemapLoader`'s constructor, `Kind`, `Traits`, `Release` 52 (4 D); `Load` 24 (L); `FromAsset` 24 (L); `Rebind` 24 (L); `TileLayer`'s `Properties`, filled from the asset 13 (D); rules: dependencies resolved, a level's tilesets from its world, the content hash, re-chunking to the map's size, rebind or rebuild 120 (5 R) | 257 | 8 | 1.5 × 257 | 386 | 651 |
| T22 feat(tilemaps): add auto-tile rule sets | T6 | `AutoTileModel` 19 (E2); `AutoTileRule` 35 (V); `AutoTileRuleSetOptions` 52 (4 D); `Create` 24 (L); `Name`, `Model`, `Tileset`, `IsMember`, `Unmatched` 65 (5 D) | 195 | 36 | 1.6 × 195 | 312 | 543 |
| T23 feat(tilemaps): resolve masks and read Wang sets | T22, T21 | `Resolve` 24 (L); `FromWangSet` 24 (L); rules: corner cleaning, variants by the cell's hash, the fallback order, unsupported Wang sets 96 (4 R) | 144 | 2 | 1.6 × 144 + P 204 | 434 | 580 |
| T24 feat(tilemaps): paint, erase and re-tile with rules | T23, T11 | `AutoTiler`'s constructor, `Rules`, `Dispose` 39 (3 D); `Paint`, `Erase`, `Retile` 72 (3 L); rules: masks against the final membership, row-major changes, no change for a right tile, scratch growth 96 (4 R) | 207 | 6 | 1.5 × 207 | 310 | 523 |
| T25 feat(tilemaps): add renderer options, draws and statistics | T12; the 2D renderer note's R23 | `TilemapRendererOptions` 65 (5 D); `TilemapDraw2D` 91 (7 D); `TilemapRendererStatistics` 104 (8 D) | 260 | 64 | 1.6 × 260 | 416 | 740 |
| T26 feat(tilemaps): draw chunks as retained batches | T25 | the constructor, `Map`, `Statistics`, `Dispose` 52 (4 D); `Draw` 24 (L); chunk building 24 (L); the options' validation 24 (R); rules: the instance geometry with flips and transpose, oversized tiles, one batch per tileset, one transform per layer 96 (4 R) | 220 | 5 | 2.0 × 220 | 440 | 665 |
| T27 feat(tilemaps): select visible chunks and keep them resident | T26 | `GetLayerTransform`, `InvalidateAll` 26 (2 D); the options' `Assets` and the statistics' `UnresolvedTextures` and `SaturatedLayers` 39 (3 D); rules: visible-chunk selection with the margin and the stored-chunk walk, the residency pool and its reuse order, the rebuild budget, parallax, layer order and colour, order saturation, tileset textures resolved through their handles at each draw 168 (7 R) | 233 | 5 | 2.0 × 233 | 466 | 704 |
| T28 feat(tilemaps): animate tiles and draw y-sorted layers | T27 | `AnimationTime`, `AdvanceAnimation` 26 (2 D); rules: the frame from the time, instances rewritten only on a change in visible chunks, re-entry, y-sorted layers as sprites 96 (4 R) | 122 | 3 | 2.0 × 122 + P 204 | 448 | 573 |
| T29 feat(tilemaps): add the map component and extractor | T28, T21; the 2D renderer note's R28; the materials note's material-reference row (M15) | `Tilemap2D` 65 (5 D); `TilemapExtractorOptions` 78 (6 D); the constructor, `World`, `Unresolved`, `UnresolvedMaterials`, `LoadTimeWork`, `Dispose` 78 (6 D) | 221 | 31 | 1.5 × 221 | 332 | 584 |
| T30 feat(tilemaps): sync runtime maps and extract them | T29 | `Sync`, `Extract` 48 (2 L); `TryGetMap`, `TryGetLayerTransform`, `AnimationTime`, `ParallaxReference`, `AdvanceAnimation`, `SaturatedLayerOrders` 78 (6 D); rules: maps built and disposed with their entities, rebind or rebuild on a new asset object, interpolation, one warning per unresolved reference, the material with its built-in fallback, one warning per map with saturated layer orders 144 (6 R) | 270 | 9 | 1.5 × 270 | 405 | 684 |
| T31 test(tilemaps): add fixtures, golden images and the large-map benchmark | T30; the pipeline note's P40 and P45 | the `BrutalEngine.Tilemaps.Golden` project 35 (S) | 35 | 0 | 2.0 × 0 + F 326 + G 80 + G 80 + G 80 + B 119 | 685 | 720 |

Rows below 400 are kept where merging would pass 800: T1 (with T2, 1,136), T10 (with T11, 931) and T13 (with T11, 928; with T12, 814). The rows come to about 19,250 counted lines. Every row is inside the size gate of 300 logic lines and 1,200 lines in total per PR: Src, which includes the XML docs, is at most 289 lines, so the logic lines stay under 300, and Counted, the row's total, is at most 750. The issue asked for parts of about 400-600 counted lines; the 18 rows above 600 are kept whole because each is one type's members or one group of checks, and none passes 800. T1 adds `src/BrutalEngine.Tilemaps` to the solution and the Architecture.Tests project's references; Tilemaps' references to Core, Assets, Rendering2D and World are downward and need no edge. Tilemaps is one of the M2 libraries the `BrutalEngine` meta-package references, added by the issue that creates the project or by the meta-package issue if that lands later ([publishing note, section 8](publishing.md#8-the-brutalengine-meta-package)): if the meta-package is on `main` when T1 starts, T1 also adds the `ProjectReference` to `src/BrutalEngine/BrutalEngine.csproj` and Tilemaps to the meta-package test's expected dependency list. The sample game's tile level is the sample's own issue, after T30. Each issue's CHANGELOG entry goes under `## [Unreleased]`.

## Levels of control

What each level offers ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`):

- **Use.** A Tiled or LDtk map in the project's assets, an entity with `Tilemap2D` and transforms, and the extractor's two calls in the game's 2D module (section 11).
- **Configure.** `TilemapStorage` (chunk size 8 to 64, pixels per unit), `MaxResidentChunks` and `MaxRebuildsPerFrame` (the rebuild budget), each layer's `TileLayerStyle` (render layer, order, y-sort, offset, parallax, opacity, tint, visibility, also from Tiled layer properties), the animation clock, and the component's layer, order, colour and material.
- **Extend.** Level-3 extension points, public API under semver, documented and tested (section 13): **custom auto-tile rules** (`AutoTileRuleSet.Create` with a game's own masks and variants, or a Tiled Wang set); **custom per-tile data**: classes and typed properties per tile, tileset, layer, object and map, authored in Tiled or LDtk and read with `TileProperties`, or a game's own table keyed by tileset name and tile id (`Tileset.Name`, `TileCell.Tile`); **objects** as typed records a game spawns from; **edits as commands** (`TileChangeList`), which a game can record, replay or save; **picking data** through `PickId`.
- **Replace.** A game's own tile renderer on top of the data API: the chunk API (`ChunkCount`, `GetChunkCoord`, `TryGetChunk`, `GetChunkVersion`) and `Tileset.GetUv` give everything a renderer needs, with the texture from `Tileset.TextureHandle` resolved through the game's database (`Texture` is null for a cooked tileset, section 2), drawn with sprites, its own retained batches or the render interface; or skip `TilemapExtractor` and drive `TilemapRenderer` with any `Tilemap`, built from an asset or in code, without a world. Every renderer test drives it without `GameHost`, so this level is tested by construction.

## Editor needs

What the M4 editor needs from Tilemaps ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2). Its painting needs no private access:

- **Paint, erase, flood fill and undo** are `Apply` with an inverse list per stroke, `ApplyReverse` to undo and `Apply` to redo (section 4); a flood fill and a stamp are change lists built from `GetTile`; terrain brushes are `AutoTiler.Paint` and `Erase` feeding the same lists, so one undo reverts the neighbours they re-tiled.
- **A rebuild is visible the next frame**: an edit bumps its chunk's version and the next `Extract` rebuilds it (section 4); with the default budget nothing is deferred.
- **Picking a cell** from a Scene-view pixel: the camera's `PixelsToWorld` ([2D renderer section 2](rendering2d.md#2-cameras)), then `TryGetLayerTransform` inverted and `LayerToCell`; the renderer's `Pick` says which map is under the pixel (section 5).
- **Several worlds**: the edit world's extractor holds the maps being painted; Play builds the play world's maps from the asset, so play-time edits never touch the edited map.
- **Saving a painted map**: tile data is an asset (section 9), so the editor saves a painted map to a map file of its own rather than into the scene; the scene keeps only the `Tilemap2D` reference. Requirements for that file, not designed here: JSON under ADR-0022's rules for editor-authored assets ([ADR-0022](../adr/0022-text-scenes.md), decision 7), one chunk per block with stable ordering so a painted cell changes one line, tilesets referenced by texture id, and an importer that cooks it to the same `TMAP` payload; it reads a map through the chunk API and the asset's tilesets.
- **Not built in M2, as requirements:** brushes (stamps, random and terrain brushes with previews), a tile palette showing a tileset's grid with selection, layer add, remove, reorder and rename (M2 has `AddLayer` only), tileset editing (tile classes, properties, animations, collision shapes, Wang sets), object placement and editing, and the map file above. Each builds on this note's data API; none needs a change to it.

## Consistency with docs/03 and the merged notes

| They say | This note | Why |
|----------|-----------|-----|
| "Isometric and hexagonal orientations are on the M2 list, but can slip to M5" (3.14) | Orthogonal only in M2; M5 for the rest, with the format reserving them | The maintainer's orientation decision (Purpose); section 10 |
| "collision shape generation into Physics2D (merged into optimal polygons)" (3.14) | Shapes stored now; generation in M5 | Physics2D is an M5 module ([roadmap M5](../09-roadmap.md#m5-gameplay-systems-06)); section 10 says what it reads |
| "renders only visible chunks, rebuilds only dirty chunks" (3.14) | Visible chunks only; dirty chunks rebuilt when visible, invisible ones when they next become visible | Section 5; the same rule, with invisible work deferred |
| "What Tilemaps consumes: one retained batch per chunk, created at load ... texture from the tileset's atlas page (`SpriteAtlas.GetPage`)" ([2D renderer section 8](rendering2d.md#8-retained-batches-for-tilemaps)) | One retained batch per visible chunk and tileset, from a pool filled on first visibility; texture from the tileset's own `TXTR` texture | The pipeline resolves tileset images to their own textures and an atlas member there is `BEC3001` (section 2); a batch per chunk at load doesn't bound memory on large maps (section 5). Every Rendering2D type and member is used as that note defines it: nothing in Rendering2D changes |
| The issue's dependency chain "tilemap to tile sets to atlases to textures" | Tilemap to its textures (and a level to its world) | Tilesets aren't assets of their own in the pipeline (section 7) |

**Contracts used unchanged**, each at its section: the asset database's ids, references, handles (tilesets keep texture handles and resolve them at each draw, never a kept object), loader contract (a `Worker` loader), dependency loading and hot reload; the pipeline's importers, limits, outputs (`""` and `level-<iid>`) and diagnostics, with this note adding layout rules the pipeline leaves to it (`Diagonal` on non-square tiles reported as `BEC2601`, LDtk tiles stacked in one cell cooked as extra layers directly above, named with `#2`, `#3`, in LDtk's display order, LDtk's per-tile alpha cooked as opaque with a warning in the `26` range, tilesets of at most 65,536 tiles, Wang sets, tile classes and the `point` and `tile` property types written, and every `TMAP` count within its range and the payload within the database's default `MaxAssetBytes`, checked before writing, section 7); the renderer's y-down world, `Rect2D`, `RenderLayer`, `MaterialHandle`, `Sprite2D` with its quad, flip and pivot rules, packets, retained batches and draws, layer sort modes, cameras' visible bounds and `PixelsToWorld`, `Pick`, `TransformHistory2D` interpolation and several worlds; the world's components, queries and `TransformSystem` order; the materials note's `AssetRef<Material>` component field with its built-in fallback, as `SpriteRenderer2D` has it ([the materials note, section 4](rendering2d-materials.md#4-material-assets)); the Runtime's frame phases and M2 default modules; the publishing note's meta-package, which references Tilemaps (section 13, T1). Nothing here deviates from an ADR.

## Not verified

- The note is design only; nothing in it has run. The worked `TMAP` example was produced and checked by a scratch writer and reader written from section 7, outside the repository; the instance geometry of section 5 was checked by hand for the example's tile only.
- Tiled's rules (global ids and flip order, oversized-tile anchoring, Wang id order, parallax) and LDtk's (display order, flip bits, stacked auto-layer tiles) are taken from their documentation, not observed in either tool; section 13's fixtures, made in the tools, observe them.
- The chunk-size, residency and animation costs are estimates from the instance size; the large-map benchmark (T31) measures them on the reference machine. No min-spec figure is claimed.
