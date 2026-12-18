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
- No binding type appears anywhere: the public surface uses `System.Numerics`, Core, Assets (`AssetId`, `AssetRef<T>`, `TextureAsset`, the loader contract), Rendering2D's values and services, and, in `Extract` only, World.

## 2. Tilesets and tile ids

```csharp
namespace BrutalEngine.Tilemaps;

public sealed record TilesetOptions
{
    public required string Name { get; init; }                // 1..256 characters, for messages and lookups
    public required TextureAsset Texture { get; init; }       // Rgba8UnormSrgb, premultiplied; not owned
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
    public TextureAsset Texture { get; }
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
    public Rect2D GetUv(int tile);                            // GetTexels divided by the texture's size
    public TileDefinition? GetDefinition(int tile);           // null: a plain tile; no allocation
    public bool IsAnimated(int tile);
}
```

- **A tileset is a texture cut by a grid,** as Tiled defines one: tile `t` is the `TileWidth` x `TileHeight` texel rectangle at `x = Margin + (t % Columns) * (TileWidth + Spacing)`, `y = Margin + (t / Columns) * (TileHeight + Spacing)`, in a texture whose texels are `Rgba8UnormSrgb` and premultiplied, as every pipeline image is ([pipeline section 3](asset-pipeline.md#3-importers), images). `Create` throws `ArgumentException` naming the field when the grid of `TileCount` tiles doesn't fit the texture, a size is out of range, the texture's format is another, or two definitions share a tile id or a frame names a tile out of range. A tileset with a diagonal-flipped cell on it must have square tiles (section 3).
- **Not a sprite atlas.** A Tiled or LDtk tileset image is a standalone image source: the pipeline resolves it to its own texture's id with `ResolveAsset` ([pipeline section 3](asset-pipeline.md#3-importers), Tilemaps), so it needs its own sidecar, and a tileset image that a sprite atlas definition also packs is an atlas member whose id the database never catalogues, which fails the cook with `BEC3001` naming the atlas ([pipeline section 1](asset-pipeline.md#creating-missing-meta-files)). So tiles are grid cells of a `TXTR` texture, not regions of an `ATLS` atlas, and Tilemaps uses none of the atlas types ([2D renderer section 5](rendering2d.md#5-atlases-and-sprite-regions)). Seams are therefore section 5's question, not the packer's padding.
- **Tile ids.** A tile is named by the map's tileset index (0..255, the order of the map's tilesets) and its local id (0..65,535, Tiled's and LDtk's own tile id within the tileset), packed in `TileCell` with its transform. **Tiled's global ids** (`gid`) are resolved by the importer: the flip bits are read and cleared, the tileset is the one with the largest `firstgid` not above the id, and the local id is `gid - firstgid` (Tiled, "Global Tile IDs", https://doc.mapeditor.org/en/stable/reference/global-tile-ids/). Its horizontal, vertical and anti-diagonal bits become `FlipX`, `FlipY` and `Diagonal`; the 120° bit is `BEC2601` in M2 ([pipeline section 3](asset-pipeline.md#3-importers)) and has a reserved place in the cell (section 10). LDtk's two flip bits become `FlipX` and `FlipY`. Global ids never reach the runtime, so reordering a map's tilesets in Tiled changes only the cooked indices.
- **Per-tile metadata** is a `TileDefinition`, present only for tiles that have any: the class, typed custom properties (section 8), animation frames and collision shapes. Lookups go through a dense index the tileset builds once at creation (one `ushort` per tile), so `GetDefinition` and `IsAnimated` cost one array read and allocate nothing.
- **Animation frames** name local tiles of the same tileset with a duration in milliseconds (1..86,400,000), as Tiled stores them; section 5 plays them.
- **Collision shapes are stored now** (decision: in format version 1, not a later version). Tiled's per-tile object groups and LDtk's IntGrid values are cooked today, because the importers already read them ([pipeline section 3](asset-pipeline.md#3-importers): "per-tile properties, animations and collision objects"), and M5's generator then needs no format change (section 10). M2 code only reads them back.
- **Code-built tilesets** (a code-first game, a test, the editor before it has a tileset asset) use `Create` with a loaded `TextureAsset`; cooked ones come from the map's payload (section 7). A tileset holds its texture object, so a game that builds one keeps it current across hot reload and device recovery the way the asset note says for any loaded object: after `Reloaded` it reads the texture through its handle again ([asset note, section 2](assets.md#2-handles)), creates a tileset with the same grid and puts it in place with `Tilemap.ReplaceTileset` (section 3). Cooked tilesets are replaced with their map (section 7).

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
- **How layers order among render layers.** A tile layer is drawn in its style's render layer, or the draw's, at its style's order, or the draw's order plus the layer's index, so a map's layers keep their back-to-front order inside one render layer and a sprite at a higher order draws above all of them. A layer meant to cover the player (roofs, treetops) sets `renderLayer` to a layer above the characters'. Layer ids are the renderer's 0..63; their names are project data ([2D renderer section 1](rendering2d.md#1-public-types)).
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
