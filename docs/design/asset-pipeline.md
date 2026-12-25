# Design: asset pipeline (`BrutalEngine.Importers`, `brutal-cook assets`)

## Purpose

The asset pipeline turns a game's source assets (images, Aseprite files, audio, fonts, shaders, tilemaps, input maps, mixer setups) into the cooked payloads the runtime loads: offline into versioned packs with the `brutal-cook assets` command, and in-process in development builds and in the editor through the same importer code ([ADR-0005](../adr/0005-offline-asset-cooking.md); [Architecture 3.13](../03-architecture.md#313-assets-brutalengineassets-tool-brutalenginecook), `docs/03-architecture.md:189-191`; [roadmap M2](../09-roadmap.md#m2-2d-essentials-03), `docs/09-roadmap.md:91`). It defines the `.meta` sidecar files, the importer library `BrutalEngine.Importers` with its extension points, every M2 importer's input and output, and the cooker's `assets` command, so the importer and cooker issues (section 9) can be drafted from it.

The runtime side is the [asset database note](assets.md) (#282). This note uses its `AssetId` and `AssetKind` ([section 1](assets.md#1-identity)), writes packs in its format ([section 6](assets.md#6-the-pack-format)), writes its texture payload ([section 9](assets.md#9-gpu-resources-and-audio)) and implements its import seam, `ReadMeta`, `CreateMeta` and `Import` ([section 4](assets.md#the-import-seam-development-builds)), unchanged; it redefines none of them. What that note hands to this one is answered here: the `.meta` schema its generated constants read (section 1), how missing sidecars are created and where they are written ([its section 7](assets.md#7-development-mode); section 1 and section 2 here), how a game hands its Debug-only importer to the host and which packs the publish step writes ([its Default wiring](assets.md#default-wiring); section 7 here), and which importers exist and how user importers are found ([its Levels of control](assets.md#levels-of-control); section 2 here).

- Decision (maintainer, 2026-11-27): **layering.** The import seam lives in Assets and `BrutalEngine.Importers` implements it. A game references Importers in its Debug configuration only, so Release output contains no importer code (section 7).
- Decision (maintainer, 2026-11-27): **parsers.** Aseprite, Tiled and LDtk are read by in-house parsers, with input-size limits and fuzz targets (section 6). No new package.
- Decision (maintainer, 2026-11-27): **textures** are uncompressed in M2: `Rgba8UnormSrgb`, and `R8Unorm` for glyph atlases (the asset database note's texture payload). Compressed formats are a later, optional addition.
- Decision (maintainer, 2026-11-27): **tilemaps** are orthogonal only in M2; isometric and hexagonal maps come in M3 (M5 since [ADR-0020](../adr/0020-editor-before-1-0.md) renumbered the milestones), as `docs/03-architecture.md:198` allows.
- **Audio decoding** follows [ADR-0017](../adr/0017-audio-decoding.md): `Ahwoo.Brutal.Sdl.Mixer` is used as a decoder only, in the Audio backend and in the cook-time audio importer; WAV, Ogg Vorbis, FLAC and MP3; no Opus in 0.3; short sounds are cooked to PCM, and music ships as Ogg Vorbis and streams. The ADR leaves the sample format, the short/long threshold and what happens to a long sound whose source isn't Ogg Vorbis to the audio note (#281; `docs/design/audio.md`, in review as #686), which decides them and defines both audio payloads; section 3 follows it. If its merged text differs, the audio importer issues follow it and this note is corrected in the same PR.
- **Payload ownership.** The module that owns a runtime type owns its cooked payload. Textures (`TXTR`) are the asset database note's; this note's image importers write them. Sprite atlases (`ATLS`) and materials are the 2D renderer note's; fonts (`FONT`: pre-baked glyph atlases and metrics) the text note's; tile data (`TMAP`) the tilemap note's; audio clips and streams (`ACLP`, `ASTM`) the audio note's; input maps (`INPM`) the input note's. None of those is merged yet; the input note (#286) and the audio note (#686) are in review. For them this note says what each importer produces and names the owner, but fixes no byte layout. This note owns the importers (their settings and algorithms, such as the atlas packer), `.meta` files, the shader payload `SHDR` (section 3) and the `assets` command with its pack writing.

**Projects.** All three are L6 tools, which may use any layer and which runtime modules never reference (`tests/BrutalEngine.Architecture.Tests/LayeringRule.cs:62`):

| Project | Role | Layer map |
|---------|------|-----------|
| `tools/BrutalEngine.Importers` | `.meta` files, the importer contract and registry, every importer except shaders, the import seam's implementation. Packed as a library in 0.3.0 (section 7). In `BrutalEngine.slnx`, because it needs no Slang and a game's Debug build references it; also listed in `BrutalEngine.Tools.slnx`, because the cook tool references it | listed (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:48`) |
| `tools/BrutalEngine.Importers.Shaders` | The Slang shader importer, separate so that only shader work restores the 99 MB Slang native package (`docs/02-tech-stack.md:33`). ADR-0012 keeps that package out of the engine's build and test jobs, so this project and its tests live in `BrutalEngine.Tools.slnx` beside the cook tool and build in the CI `cook` job ([the cook tool note](cook.md#purpose)) | new: L6 `Tool`, with the edges `Importers.Shaders -> Importers` and `Cook -> Importers.Shaders` |
| `tools/BrutalEngine.Cook` | The `brutal-cook` tool, on `main` since M1 with one verb, `shader` ([the cook tool note](cook.md)); this note adds the `assets` and `meta` verbs. No public API: every type is internal, tested through `BrutalEngine.Cook.Tests` | listed (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:47`), with the edge `Cook -> Importers` (`:72`) |

Same-layer edges between tools must be listed (`tests/BrutalEngine.Architecture.Tests/LayeringRule.cs:72`), so the shader project's issue adds its two edges to `EngineLayers` and to the [layer map table](architecture-tests.md#the-layer-map). `BrutalEngine.Importers.Shaders` doesn't end in a BRUTAL type name: a `BrutalEngine.Importers.Slang` namespace would hide BRUTAL's static `Slang` class from the project's own files.

**Dependencies.** `Ahwoo.Brutal.Stb` decodes images (`docs/02-tech-stack.md:35`); its nuspec depends on `Ahwoo.Brutal.Strings`, so Importers takes `Microsoft.Extensions.ObjectPool`, which [ADR-0011](../adr/0011-brutal-objectpool-dependency.md) accepts for L6 tools. `Ahwoo.Brutal.Sdl.Mixer` decodes audio (`docs/02-tech-stack.md:30`, ADR-0017). Fonts are rasterised by the Text module, which uses `Ahwoo.Brutal.FreeType` (`docs/02-tech-stack.md:34`), so baked and runtime glyphs come from one rasteriser. `Ahwoo.Brutal.Slang` compiles shaders (`docs/02-tech-stack.md:33`). JSON is `System.Text.Json` with source-generated contexts (`docs/02-tech-stack.md:65`), compression the BCL's (`docs/02-tech-stack.md:71`). No other package. Stb, Sdl.Mixer and FreeType aren't in `Directory.Packages.props` yet: the first issue that uses each adds it at the BRUTAL group's pinned version.

**Where main is.** 0.2.0 is released, and `BrutalEngineReleaseMilestone` is 2 (`src/Directory.Build.props:30`), so milestone 2 code ships in the next release. The pipeline needs nothing new from Core, Platform, Graphics, World or Runtime's code: it uses Platform's VFS, its writable `DirectoryFileSystem` (`docs/design/platform.md:441`) and Graphics' enum values as published. Two pieces need other notes first: running the cooker from `dotnet publish` (`docs/06-ci-cd-and-release.md:150`, `:164`), which is Runtime's MSBuild targets (section 7), and packing the tools, whose ship-gate wiring the publishing note settles (section 7). This note's code issues are milestone 2 work, so their CHANGELOG entries go under `## [Unreleased]` ([ADR-0016](../adr/0016-trunk-based-milestones.md)); this docs PR adds none.

## 1. Meta files

Every source asset has a sidecar next to it named `<file>.meta` (`hero.png` and `hero.png.meta`). It holds the ids of the assets cooked from the source, the importer that cooks it and that importer's settings. Sidecars are source files: they are committed, and only the importer library writes them (the editor and the development runtime through `SourceAssetImporter`, the cooker through `SourceImport.Run`; section 2), so nobody writes one by hand. One edited by hand is read like any other.

```json
{
  "version": 1,
  "importer": "aseprite",
  "settingsVersion": 1,
  "settings": {
    "ignoreLayers": [
      "guides"
    ]
  },
  "assets": [
    {
      "name": "",
      "id": "0f8fad5b-d9cb-469f-a165-70867728950e",
      "kind": "ATLS"
    },
    {
      "name": "page-0",
      "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
      "kind": "TXTR"
    }
  ]
}
```

| Property | Rule |
|----------|------|
| `version` | The sidecar format, 1. Missing or 0: `InvalidData`; above 1: `Unsupported` |
| `importer` | An importer id in the registry (section 2): `^[a-z][a-z0-9-]{0,31}$`. An unknown id: `Unsupported` |
| `settingsVersion` | 1 to the importer's `SettingsVersion`. Higher: `Unsupported` (the sidecar is newer than the cooker); lower: the importer migrates it (`NormalizeSettings`) |
| `settings` | A JSON object, checked against the importer's settings schema (section 2), then normalised by the importer. Unknown properties are `InvalidData` (`BEC1008`), so a typo never silently does nothing. Properties at their default value are omitted in the canonical form |
| `compression` | Optional: `auto` (the default, omitted), `none`, `deflate` or `brotli`; overrides the command's `--compression` for every asset of this source (section 4) |
| `assets` | 1 to 1,024 entries. The first has `name` `""` (the main asset); the others follow in ordinal order of `name`, which matches `^[a-z0-9][a-z0-9._-]{0,63}$` and is unique. `id` is an `AssetId` text form, accepted and rejected exactly as `AssetId.Parse` does ([section 1](assets.md#1-identity)), unique in the sidecar. `kind` is a four-character `AssetKind` code and must equal the kind the importer produces for that output |

- **Reading.** At most 1 MiB, nesting depth at most 32, UTF-8 without a byte-order mark. Deserialised through a source-generated `JsonSerializerContext` into internal records, then checked against the table; every failure is `InvalidData` with a diagnostic naming the property, line and column (section 4). `settings` is kept as a `JsonElement` for the importer.
- **Canonical form.** Every writer of sidecars (`AssetMeta.ToJson`, section 2) uses `Utf8JsonWriter` (`Indented = true`, `IndentSize = 2`, `NewLine = "\n"`, and `JavaScriptEncoder.UnsafeRelaxedJsonEscaping`, so that names in any language stay readable in a diff), the properties in the order of the table, `compression` only when it isn't `auto`, `settings` as the importer's `NormalizeSettings` returns it, ids in lower case, and one final `\n`. A rewrite of an unchanged sidecar gives the same bytes. What `ToJson` returns can always be read back: it throws for a sidecar that `Read` would refuse, as one that fitted the limits before it was indented and escaped can be.
- **Missing sidecar.** Created with default settings and reported, by whichever of the editor, the development runtime or the cooker sees the source first (below); with `--locked` the cooker reports `BEC1001` and fails instead.
- **Corrupt sidecar.** `BEC1002` naming the property; the source's assets fail, and so does the cook (exit 7, section 4). In development mode `ReadMeta` returns `InvalidData`, which fails the database's start-up scan with the file named ([section 3](assets.md#3-the-database)), the same answer as the cook.
- **Duplicate id** in two sidecars: `BEC1003` naming both files, and the cook fails. In development mode the database logs both and fails that id ([section 7](assets.md#7-development-mode)).
- **Renames and moves.** The sidecar moves with its source (the editor moves both), so the ids don't change and every reference survives (references are ids, never paths). A sidecar with no source beside it is an orphan, `BEC1005`. A source moved without its sidecar is matched back to it by content hash where that is possible, and otherwise reported, never silently given a new id (below). Nothing deletes a sidecar except that match, which moves it.

### Creating missing `.meta` files

The editor creates a `.meta` when it imports a file (a file dropped into the Assets panel or copied into `Assets/` while it runs). A code-only project has no editor, so the development-mode runtime and `brutal-cook` create any missing `.meta` too, with default settings, and report it: nobody writes one by hand. All three run the same code, so a sidecar is the same whoever made it, except for its random ids.

- **Which files.** A source whose extension an importer claims (section 2) and that has no sidecar. Files no importer claims are never assets (Tiled tilesets, LDtk level files, Slang modules that are only imported, the VFS's `.betmp` temporary files, and so on): they are read as dependencies of the sources that use them. An importer whose `CreatesMetaAutomatically` is false (shaders, whose entry points no default can guess) is skipped and its source reported (`BEC1014`, info): its sidecar comes from `brutal-cook meta <file> --settings <json>`, or from the editor's inspector.
- **Atlas members get sidecars too.** Every creator creates a sidecar for every source an importer claims, atlas members included, so a sidecar is the same whoever made it. An atlas member is an image that a sprite atlas definition's patterns match (section 3). Membership is a function of the files alone (the definitions and the directories their patterns list), computed by one internal function, `AtlasMembership.Compute`, which the cooker and `SourceAssetImporter` both call, so the two never disagree. A member is never imported or cooked on its own, so a pack holds its texels once, in the atlas's pages. **A member's own id** names its sprite, not a texture: the atlas output records, per region, the member's id (read from the member's sidecar with `ResolveAsset`), so the 2D renderer resolves a sprite reference by that id through the atlas (with that note's sprite type), and the reference survives moves like any other. The asset database never catalogues a member's id, in either mode: `Load` by it is `NotFound` in development and release alike, and a cooked output that lists it as a dependency fails the cook with `BEC3001`, whose message then names the cause: "... is a member of atlas res://ui/ui.atlas.json; reference its sprite through the atlas" (a Tiled tileset image inside an atlas glob is the likely case). The sprite reference needs two things from the 2D renderer note, which it takes as a follow-up: a member-id field in the `ATLS` regions, and a lookup from a member's id to its atlas, which the asset database doesn't offer because it never catalogues the id (for example a table the atlas loader fills as atlases load). A member that a definition stops matching becomes a standalone texture with the same id. An image matched by two definitions is `BEC2102`, an error naming both, because its id can't name two sprites.
- **What is written.** `AssetMeta.CreateNew`: the importer's id, its `SettingsVersion`, an empty `settings` object (every setting at its schema default, which the canonical form omits), and the main asset with a new id (`AssetId.NewId`, random, as the asset database note decides). The first import adds ids for the further outputs it asks for (section 2, output ids).
- **The editor and the development runtime** reach it through the seam's `CreateMeta` ([the asset database note, section 7](assets.md#7-development-mode) says when it is called: the start-up scan and new files the watcher reports). `SourceAssetImporter.CreateMeta` checks the sidecar is still missing, re-checks for a moved source (below), writes the sidecar through its writable `MetaFiles` file system (section 2, the development runtime's importer, because `res://` is a read-only mount), logs it at `Information` naming the path and the id, and returns what the new sidecar declares. The database then raises `MetaCreated` ([Editor events](assets.md#editor-events)).
- **The cooker** computes atlas membership before step 2 of section 4 and creates sidecars in step 2, members' included, and prints `BEC1012` (info) per sidecar; `--locked` turns that into `BEC1001` errors and writes nothing, so CI never mints ids.
- **Two creators at once** (the editor and a cook run, say) can both write a sidecar for one new file. Each write is atomic (a temporary file renamed over the target), so the file ends as one or the other; the loser's database sees the sidecar change and re-catalogues (`Removed` for its id, `Added` for the winner's). Nothing can have saved a reference to the losing id unless it was used in that window.

### Sources moved without their `.meta`

Moving a file outside the editor (a file manager, `git mv` of the file alone) leaves its sidecar behind: an orphan at the old path and a source with no sidecar at the new one. Creating a new sidecar there would give the asset a new id and break every reference to it, so the creators first try to match it back by content hash:

1. **Candidates** are the orphan sidecars whose source's SHA-256 is known: in the cooker, from the cache entry of the orphan's old path (section 4: entries record every read with its hash); in the editor and the development runtime, from the hash map `SourceAssetImporter` keeps of every source it imported or created in this process, separate from the multi-output memo (section 2), so evicting a memo entry never drops a candidate. Only an orphan whose importer claims the new file's extension is a candidate.
2. **A match** is exactly one candidate with the same length and SHA-256 as the new file. The creator moves the sidecar: it writes the orphan's bytes unchanged as the new file's sidecar, then deletes the orphan, so the ids, settings and every reference survive. It is reported as `BEC1013` (warning, naming both paths), and the database sees the id turn up at the new path: a `CreateMeta` result whose id is catalogued at a path whose sidecar is now gone is a move, `Moved` rather than `MetaCreated` (a follow-up on the asset database note, whose section 7 doesn't say so yet).
3. **No match** (the file was also edited, no hash is known in a fresh process with no cache, or two candidates share the hash): the cooker reports the orphan (`BEC1005`) and the new file (`BEC1001`), creates nothing while any orphan is unmatched, and fails, so the user moves the sidecar or deletes the orphan; the editor and the development runtime create a new sidecar so the game keeps running, and log a `Warning` naming every unmatched orphan whose importer claims the file ("if one of these is this file, move its .meta back").
4. **With `--locked`** a match is reported as an error (`BEC1013`, "would move") and nothing is written.

Matching is a convenience, so it is bounded: hashes are held only for sources the process has seen (a length and a SHA-256 each, in a map separate from the memo, never evicted), and the cooker hashes a new file only when an orphan exists.

### What the generated constants read

The `GameAssets` constants of the [asset database note](assets.md#references-from-scenes-and-code) come from a generator in `BrutalEngine.Generators`, which ships in the World package, over the `.meta` files the Assets package's `buildTransitive` props add as `AdditionalFiles`; a project needs World (Runtime brings it in) to get them. That generator reads `version`, and of each entry of `assets` its `name`, `id` and `kind`, and nothing else. Those four properties, their meaning and their text forms are kept stable: sidecar version 1 never changes them, and any change is a sidecar version 2 whose PR updates the generator in the same change. Everything else in a sidecar (`importer`, `settings`, `compression`, properties a later version adds) may change without touching the generator, which ignores what it doesn't read. The main asset's `name` is `""`, so a multi-asset sidecar's main asset needs a member name the generator chooses (a follow-up on that note).

## 2. The importer library

```csharp
namespace BrutalEngine.Importers;

public interface IImporter                        // implementations are thread-safe: called concurrently for different sources
{
    ImporterInfo Info { get; }                    // read once, at registration
    Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion);  // canonical JSON at the current version; allocates
    Result Import(ImportContext context);         // the context's thread only; allocates per import
}

public sealed record ImporterInfo                 // immutable; any thread
{
    public required string Id { get; init; }                         // ^[a-z][a-z0-9-]{0,31}$, e.g. "image"
    public required int Version { get; init; }                       // >= 1; raised whenever the output bytes can change
    public required int SettingsVersion { get; init; }               // >= 1; the "settings" schema in .meta files
    public required IReadOnlyList<string> Extensions { get; init; }  // lower case with the dot: ".png", ".atlas.json"
    public required AssetKind MainKind { get; init; }                // the kind of the output named ""
    public bool CreatesMetaAutomatically { get; init; } = true;
    public string Fingerprint { get; init; } = "";                   // native versions the output depends on, e.g. the Slang build tag
    public IReadOnlyList<ImporterSetting> Settings { get; init; } = [];   // the settings schema (below); ordinal by Name
}

public sealed class ImporterRegistry              // Add and Freeze on one thread; frozen, it is immutable and thread-safe
{
    public ImporterRegistry();
    public static ImporterRegistry CreateDefault();                  // every built-in importer except shaders; not frozen
    public void Add(IImporter importer);                             // InvalidOperationException: duplicate id or extension, or frozen
    public void Freeze();                                            // idempotent; lookups before it throw InvalidOperationException
    public bool IsFrozen { get; }
    public IReadOnlyList<IImporter> Importers { get; }               // ordinal by Info.Id
    public bool TryGetById(string id, [NotNullWhen(true)] out IImporter? importer);
    public bool TryGetForPath(VfsPath source, [NotNullWhen(true)] out IImporter? importer);  // longest matching extension; ASCII letters in either case
}
```

- **Declaring an importer.** `Info` declares the id, the code version, the settings version and schema, the claimed extensions, the main kind and the fingerprint. `ImporterRegistry.CreateDefault` returns a new registry each call (no static state) holding the built-in importers of section 3, which are internal types; the shader importer is public in its own project and added with `Add`. The longest suffix wins, so `.inputmap.json` and `.atlas.json` are claimed while plain `.json` isn't. Lookups match ASCII letters in either case and fold no other character.
- **Versions.** `Version` is part of every cache key (section 4): raising it re-imports every source of that importer. An importer raises it in the same commit as any change to its output bytes, and a golden-output test (section 8) fails until it does, so stale cache entries can't survive a code change. `SettingsVersion` versions the settings schema only. A changed importer is re-imported everywhere: by the cooker through its cache key (section 4), and in the editor through user importers' reload (below).
- **Dependencies** are declared at import time, through the context: the files read (`ReadFile`, `ResolveAsset`), the directories listed (`ListDirectory`), the paths looked up and found absent, and each output's asset dependencies (`ImportOutput.Dependencies`).

```csharp
public sealed class ImportContext                 // one per import; the importer's call only; not thread-safe
{
    public VfsPath SourcePath { get; }                               // res://...
    public AssetId Id { get; }                                       // the main asset's id
    public JsonElement Settings { get; }                             // canonical, current SettingsVersion
    public ImportLimits Limits { get; }
    public CancellationToken CancellationToken { get; }
    public Result<ReadOnlyMemory<byte>> ReadSource();                // the source's bytes; at most Limits.MaxSourceBytes
    public Result<ReadOnlyMemory<byte>> ReadFile(VfsPath path);      // res:// only; recorded with its hash, or as absent; counted by Limits
    public Result<AssetId> ResolveAsset(VfsPath source, string name = "");   // reads <source>.meta (recorded); NotFound if absent (recorded)
    public Result<IReadOnlyList<VfsEntry>> ListDirectory(VfsPath directory);   // res:// only; ordinal by name; recorded; counted by Limits
    public Result<AssetId> GetOutputId(string name);                 // the id this source's .meta gives the output (see below)
    public void AddOutput(ImportOutput output);                      // ArgumentException: unknown or repeated name, wrong kind
    public void Report(ImportDiagnostic diagnostic);                 // warnings and infos; and the error a failed Result explains
}

public readonly record struct ImportOutput(string Name, AssetKind Kind, ReadOnlyMemory<byte> Data, IReadOnlyList<AssetId> Dependencies);   // immutable; any thread

public sealed record ImportLimits                 // immutable; any thread
{
    public long MaxSourceBytes { get; init; } = 256L << 20;
    public int MaxReadFiles { get; init; } = 16_384;                 // ReadFile, ResolveAsset and ListDirectory calls together (section 6)
    public long MaxReadBytes { get; init; } = 1L << 30;              // every ReadFile and ReadSource of one import together
    public int MaxOutputs { get; init; } = 1024;
    public long MaxOutputBytes { get; init; } = 1L << 30;           // per output; below the database's 1.5 GiB MaxAssetBytes default
}

public readonly record struct ImportDiagnostic    // immutable; any thread
{
    public required DiagnosticSeverity Severity { get; init; }
    public required string Code { get; init; }                       // "BEC2201"; section 4
    public required string Message { get; init; }
    public VfsPath? File { get; init; }                              // null: the source
    public int Line { get; init; }                                   // 1-based; 0: not applicable
    public int Column { get; init; }                                 // 1-based; 0: not applicable
    public long Offset { get; init; }                                // byte offset in binary files; -1: not applicable (the default)
}

public enum DiagnosticSeverity { Error = 0, Warning, Info }
```

- **Output ids.** An importer asks `GetOutputId` for every output it writes and every id it embeds (an atlas lists its page textures' ids). The id comes from the sidecar. A name the sidecar doesn't have yet gets a new id only when the run allows it (`AllowNewOutputs`: the cooker without `--locked`, and `SourceAssetImporter` with a writable `MetaFiles`), and the caller then writes it into the sidecar; otherwise `InvalidData` with `BEC1011` ("output 'page-1' has no id: run brutal-cook assets"). Every new name counts towards `MaxOutputs` from when it is first asked for, also one that gets no id or no output, so that a source can't have any number of names remembered. A sidecar output the import no longer produces is removed by the cooker, or reported (`BEC1010`) with `--locked`.
- **Reads go through the context only**, so every input of an import is recorded for the cache (section 4) and for hot reload (the `readPaths` of `IAssetImporter.Import`, [section 4](assets.md#the-import-seam-development-builds)). An importer never opens files, lists directories itself, reads the environment or asks the clock. Three kinds of read are recorded (`ImportRead`), because an import's output also depends on what it didn't find:
  - **a file** (`ReadSource`, `ReadFile`, the sidecar `ResolveAsset` reads): its path, length and SHA-256. A file that is too long to read is recorded without a hash, with the length its stream claims or, when it claims none, with one byte more than the import may read. `ImportReads.Matches` then takes a stream that claims exactly that length, or one that claims none and has at least as many bytes: every file that long is refused in the same way, and compared for equality an unchanged longer one would be imported again at every check;
  - **an absent path**: a `ReadFile` without a file, a `ResolveAsset` without a sidecar (its path) or a `ListDirectory` without a directory records the path as absent, so creating it later re-imports the source (a tileset image whose sidecar didn't exist yet, an atlas member whose sidecar the creators haven't written yet). The record matches only while nothing at all is at the path, so an import that found a directory instead of a file runs again;
  - **a listing**: `ListDirectory` wraps `VirtualFileSystem.List` (`src/BrutalEngine.Platform/PublicAPI.Unshipped.txt:639`), sorts the entries ordinally by name and records the directory with the entry count and a SHA-256 over each entry's UTF-8 name, a zero byte and its `VfsEntryKind` byte, in that order. A surrogate without its pair, which NTFS allows in a name, is hashed as the three bytes its code point would have (`ED A0 80` to `ED BF BF`), so no two names give the same bytes. Lengths aren't hashed: a listed file the import uses is read, and so recorded, on its own. So adding, removing or renaming a file a glob would match changes the listing, which is how atlas globs (section 3) stay current.

**Determinism rules** for every importer, checked in review and by the determinism tests of section 5:

1. **No wall clock, randomness or environment** in output: no time, no random numbers (ids come from the sidecar), no machine name, user name, current directory or absolute path. Paths in outputs and diagnostics are relative to `res://`.
2. **No unordered iteration** reaches output: `Dictionary` and `HashSet` order never decides an order in bytes. Sort by ordinal string comparison or by `AssetId` first.
3. **Invariant culture everywhere:** parsing and formatting with `CultureInfo.InvariantCulture` or `Utf8Parser`/`Utf8Formatter`, `StringComparison.Ordinal`, lower-casing with `ToLowerInvariant`.
4. **Exact arithmetic.** Outputs are computed with integers, or with IEEE `+ - * /` and `Math.Sqrt` (correctly rounded on every OS) in a fixed order. No `Math.Sin`, `Exp`, `Pow` or other functions the C runtime computes, whose last bits differ between Windows and Linux, and no parallel reductions.
5. **Fixed native versions.** Native decoders are the pinned packages; anything else their output depends on (the Slang build tag) is in `Fingerprint`, and therefore in the cache key.
6. **Pure function.** An import's output depends only on the source, the sidecar, the files it read and the importer's version. Internal parallelism, if any, partitions work deterministically and merges in order.

**One import, shared by both paths.** The cooker and `SourceAssetImporter` both call:

```csharp
public static class SourceImport                  // stateless; thread-safe
{
    public static SourceImportResult Run(SourceImportRequest request);   // expected failures in Error; allocates per import
}

public sealed record SourceImportRequest          // immutable; any thread
{
    public required VirtualFileSystem Files { get; init; }
    public required VfsPath MetaPath { get; init; }
    public required ImporterRegistry Registry { get; init; }        // frozen
    public ImportLimits Limits { get; init; } = new();
    public bool AllowNewOutputs { get; init; }                       // the cooker without --locked; SourceAssetImporter with MetaFiles
    public CancellationToken CancellationToken { get; init; }
}

public sealed record SourceImportResult           // immutable; any thread
{
    public EngineError? Error { get; init; }                         // null: success; otherwise Outputs is empty
    public Exception? Exception { get; init; }                       // what the importer threw, for a BEC0002; null otherwise
    public AssetMeta? Meta { get; init; }                            // the sidecar as it should be (new outputs, migrated settings); null if unreadable
    public bool MetaChanged { get; init; }                           // its canonical bytes differ from the file
    public required IReadOnlyList<ImportOutput> Outputs { get; init; }   // ordinal by Name
    public required IReadOnlyList<ImportRead> Reads { get; init; }   // ordinal by path; the source and its sidecar included
    public required IReadOnlyList<ImportDiagnostic> Diagnostics { get; init; }   // in report order
}

public readonly record struct ImportRead(VfsPath Path, ImportReadKind Kind, long Length, ReadOnlyMemory<byte> Sha256);   // immutable; any thread

public enum ImportReadKind { File = 0, Absent, Listing }   // Absent: Length 0 and no hash; Listing: Length is the entry count
```

`Run` reads and checks the sidecar, finds its importer, normalises the settings, runs the import with a fresh context, then checks the outputs (their rules are below). Expected failures (a bad sidecar, an unknown importer, the importer's own failed `Result`, a broken output rule) set `Error` with its `ErrorKind` and keep every diagnostic reported so far, so the cooker can print them all; when the importer reported no error diagnostic, `Run` adds one from the error's message. `Reads` is kept on failure too, so a failed source is re-imported only when one of its inputs changes; after `Io` or `Unavailable`, the file that couldn't be read may not be in `Reads`, so the callers try again without waiting for a change. An importer that throws fails the import with `ErrorKind.Unspecified` and `BEC0002` carrying the exception's message. `SourceAssetImporter.Import` turns `Error` into its failed `Result`.

- **A failed run asks for no change.** `Meta` is then the sidecar as it was read, or null, and `MetaChanged` is false. `Run` never writes a file: its callers do.
- **What an importer throws** from `NormalizeSettings` or `Import` is the failure of its source alone: `Unspecified`, or `OutOfMemory` for an `OutOfMemoryException`, with a `BEC0002` that has the exception's type and the first 1,024 characters of its message, control characters escaped. A message that is empty, or that throws itself, is left out. The result has the exception itself too (`Exception`), whose stack the cooker prints with `--verbose`; it can keep the importer's assembly in memory, so a program that unloads importers lets go of the result first. An `OperationCanceledException` is `Cancelled` while the request's token is cancelled, and so is an `AggregateException` that has nothing else in it. An exception of the file system while `Run` itself reads reaches the caller. A stack overflow ends the process, and so does an exception on a thread that the importer started, because nobody can catch it there: an importer waits for its threads and catches what they throw.
- **The context is closed once `Import` has returned or thrown.** Every method then throws `InvalidOperationException`, so an importer that kept its context, or a thread that it left behind, can't change a result. `Run` waits for a call that such a thread is making at that moment, and what it does counts.
- **The output rules,** in this order: the main output was added (`BEC0004`); each output has the kind that the sidecar lists it with (`BEC1007`); no output depends on the default id or on itself, or lists a dependency twice (`BEC0004`). Every broken one is reported, and the first is the error (`InvalidData`). An output may depend on another one of the same source, as an atlas and its pages do; cycles across sources are the cooker's check. A sidecar entry that wasn't produced is no error. The sizes are held to `Limits` as the outputs are added.
- **Which failure counts** when there are several, the first of these: the importer's own, or what it threw; the first error it reported, which fails the run even if it returned success (`InvalidData` with that message); an output that was refused for a limit; the source's bytes that it never got; anything else that it asked for and never got; the output rules; a new sidecar that can't be written. A warning fails nothing.
- **The new sidecar** lists the outputs that were produced, and always the main asset with its id and kind, because a sidecar can't be without it. The id of an asset that is dropped is gone once the sidecar is written: an output of that name that comes back later gets another one. Settings that `WithSettings` refuses are the importer's mistake (`Unspecified`, naming the importer). A sidecar that `ToJson` can't write, because its settings are close to the limits, is `InvalidData` with `BEC1002`.
- **The source is read whole for every success,** and so is always in `Reads` with its hash: otherwise a change to it wouldn't import it again. When the importer didn't read it, `Run` does, held to `MaxSourceBytes` and at no cost to `MaxReadBytes`, which is the importer's. When the importer asked for the source's bytes (`ReadSource`, or `ReadFile` with its path) and never got them, the run fails with the first failure it was told, even if it returned success: missing, too long, an I/O error, a cancelled token, a limit of the reads. Its outputs were made without the source then, and a cache would keep them. An importer that tries again and reads the source whole succeeds.
- **An importer can't do without what it asked for.** When a `ReadFile`, `ResolveAsset` or `ListDirectory` failed and no call of the same kind got the same path, before or after it, the run fails with the first such failure, even if the importer returned success: an I/O error, a file in use, a cancelled token, no reads left. An exception of the file system that the importer catches is a failure of that path too, also for the source. A cache checks only what is recorded, and the limits aren't part of its key, so it would keep the outputs that were made without the file. A record that the run itself or another kind of call made of the path isn't enough: the importer didn't have the file, whoever else read it. A missing file and one that is too long, also for what is left of `MaxReadBytes`, are recorded as that, so an importer may do without them. A path that no import can read doesn't count: another scheme than `res://`, a source that can't have a sidecar.
- **Diagnostics.** The first 1,000 that an import reports are kept, and the rest are counted, because a crafted source could cause one for every byte. The first warning and the first error are kept behind them, in their order, when they come later: the error fails the run, and so does the warning with `--warnings-as-errors`. A last `BEC0004` (info) says how many more there were. `Run`'s own don't count towards them and are never dropped. They come after the importer's, unless they are from a step before `Import`. Every failed run has an error among them. It can be another one than `Error`, when an importer reports one problem and returns another, so whoever shows a failure shows both. When nobody reported one, `Run` makes it from the error: `BEC1001` when there is no sidecar, otherwise `BEC0004`; its file is the sidecar when that couldn't be read or has settings that no sidecar can have, otherwise the source.
- **Cancellation.** The token is checked before each of the two calls into the importer, when the sidecar is in `Reads` already. An import that has finished isn't thrown away because the token was cancelled in the meantime, unless a read of its source was refused because of that.
- **The settings that `Import` gets** are parsed from the normalised bytes, and valid only during the call.

```csharp
namespace BrutalEngine.Importers.Meta;

public sealed record AssetMeta                     // immutable; any thread
{
    public required string Importer { get; init; }
    public required int SettingsVersion { get; init; }
    public required ReadOnlyMemory<byte> Settings { get; init; }     // canonical JSON object
    public AssetCompression Compression { get; init; }               // Auto when absent
    public required IReadOnlyList<AssetMetaEntry> Assets { get; init; }   // main first, then ordinal by Name
    public static Result<AssetMeta> Read(ReadOnlySpan<byte> utf8Json, VfsPath path);   // InvalidData, Unsupported; path for messages
    public static AssetMeta CreateNew(ImporterInfo importer);        // the defaults and a new main id
    public AssetMeta WithAssets(IReadOnlyList<AssetMetaEntry> assets);   // ArgumentException unless main first, ordinal, unique
    public AssetMeta WithSettings(int settingsVersion, ReadOnlyMemory<byte> settings);   // the inspector's edit; the caller normalises first
    public byte[] ToJson();                                          // the canonical form of section 1
}

public readonly record struct AssetMetaEntry(string Name, AssetId Id, AssetKind Kind);   // immutable; any thread

public enum AssetCompression { Auto = 0, None, Deflate, Brotli }
```

Section 1's rules are `Read`'s; the version and importer checks against the registry are `SourceImport.Run`'s. Nothing in these types is BRUTAL's.

### Settings metadata for the inspector

Per-importer settings live in the `.meta` (its `settings` object, at the importer's `SettingsVersion`), and the importer declares what the inspector needs to show and edit them: each setting's name, type, default and range. The declaration is data the importer builds in code, `ImporterInfo.Settings`, so the editor reads it with no runtime reflection and NativeAOT needs nothing; the sidecar names its importer and settings version, which select the schema, so the metadata isn't copied into every sidecar.

```csharp
public sealed record ImporterSetting               // immutable; any thread
{
    public required string Name { get; init; }                      // the JSON property: ^[a-z][A-Za-z0-9]{0,31}$
    public required string DisplayName { get; init; }               // "Max page size"
    public string Description { get; init; } = "";                  // the inspector's tooltip
    public required ImporterSettingType Type { get; init; }
    public ReadOnlyMemory<byte> Default { get; init; }              // canonical JSON value of Type; empty exactly when Required
    public double Minimum { get; init; } = double.NegativeInfinity; // Integer and Number; for lists, the item count
    public double Maximum { get; init; } = double.PositiveInfinity;
    public bool PowerOfTwo { get; init; }                           // Integer only
    public IReadOnlyList<string> Choices { get; init; } = [];       // Choice and ChoiceList: the allowed strings
    public bool Required { get; init; }                             // no usable default: entry points
}

public enum ImporterSettingType { Boolean = 0, Integer, Number, String, Choice, StringList, ChoiceList, Object }
```

- **Validation.** `ImporterRegistry.Add` checks the schema (names unique and ordinal, defaults of their type and inside their range, a default exactly when the setting isn't `Required`, `Choices` only for choice types, and `CreatesMetaAutomatically` false when any setting is `Required`). **Defaults have one source**, the schema: `ImporterInfo` has no default-settings object that could disagree with it. A new sidecar's `settings` is `{}`, which means every setting at its `Default`. `NormalizeSettings` returns the canonical object with every setting at its default omitted, as section 1's canonical form requires, so `{}` round-trips byte for byte and a cook never rewrites a freshly created sidecar (which `--locked` would report as `BEC1010`); importers read a missing setting as its `Default`. `SourceImport.Run` checks a sidecar's `settings` against it before `NormalizeSettings` runs: unknown properties, wrong types, values out of range and missing required ones are `BEC1008` naming the setting, so each importer's `NormalizeSettings` only checks rules that relate settings to each other (an atlas's padding against its page size). `Object` is for nested settings the importer checks itself (the font importer's code point ranges); the inspector shows those as JSON text.
- **Editing.** The inspector builds a field per setting from the schema, checks the edited object with `ImporterSettings.Validate` and the importer's `NormalizeSettings`, then writes the sidecar with `AssetMeta.WithSettings` and `ToJson` through the same atomic write as creation. The watcher sees the sidecar change and the asset database reimports it ([section 7](assets.md#7-development-mode)), so an applied setting shows in the scene and in a running play session without anything else.
- **Every built-in importer** declares its schema with the settings section 3 lists; the defaults there are the schema's defaults.

```csharp
public static class ImporterSettings              // stateless; thread-safe
{
    public static Result Validate(IReadOnlyList<ImporterSetting> schema, JsonElement settings);   // InvalidData naming the setting; allocates on failure only
}
```

### User importers

A game or a tool adds importers for its own formats. The per-format contract is `IImporter` (above), and a user importer implements it exactly as the built-in ones do: the same `ImporterInfo`, the same `ImportContext`, the same determinism rules, the same cache. `IAssetImporter`, the asset database's seam (`ReadMeta`, `CreateMeta`, `Import`; [its section 4](assets.md#the-import-seam-development-builds)), is a level-3 extension point too, one level up: it replaces the whole source import, which is how the editor swaps registries (below) and how a game with its own pipeline skips this library. Both are public API under semver ([ADR-0019](../adr/0019-levels-of-control.md)).

```csharp
public interface IImporterProvider                // a public parameterless constructor; created and called on the registry's thread
{
    void AddImporters(ImporterRegistry registry);                    // once per registry, before Freeze; allocates (the importers)
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ImporterProviderAttribute : Attribute           // immutable; any thread
{
    public ImporterProviderAttribute(Type providerType);             // a type implementing IImporterProvider
    public Type ProviderType { get; }
}

public sealed class HexMapImporter : IImporter     // a user importer for a game's own .hexmap files
{
    public ImporterInfo Info { get; } = new()
    {
        Id = "hexmap", Version = 1, SettingsVersion = 1, Extensions = [".hexmap"],
        MainKind = AssetKind.FromCode("hexm"),                      // no settings: the schema is empty
    };
    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) => (ReadOnlyMemory<byte>)"{}"u8.ToArray();
    public Result Import(ImportContext context) { /* parse ReadSource(), AddOutput("", ...) */ return Result.Success; }
}
```

- **Where they are found.** Importers are code, and only three places run imports, each of which finds them its own way:
  - **The project's `Editor/` assembly**, the assembly of editor extensions (`docs/03-architecture.md:274`). The editor loads it (in a collectible context, [ADR-0021](../adr/0021-reload-game-code.md)) and `brutal-cook` loads it with `--importers <assembly>`; both read its `ImporterProviderAttribute`s and call each provider's `AddImporters` on a new registry after `ImporterRegistry.CreateDefault`. Reading assembly attributes and creating the provider by its type is reflection, which both may use: the editor and the cook tool run on the JIT and never ship in a game.
  - **A tool assembly** (an importer package a team shares, a NuGet tool package): `brutal-cook --importers` takes any assembly path, repeatable, and the editor takes the ones the project file lists. A package's importers reach a project's `Editor/` assembly by reference too, and its provider adds them.
  - **The game's own Debug build** (the development runtime of a code-only project): no assembly loading and no reflection; the game's `#if DEBUG` code adds its importers to the registry it hands the host (section 7, Handing the importer to the host), from the same `Editor/` project referenced in Debug only.
  - Until the project file (`brutal.project.json`, an M2 roadmap item) lists importer assemblies, the publish targets pass the project's `Editor/` output to `--importers`.
- **Clashes.** A user importer that claims a built-in's id or extension fails `ImporterRegistry.Add` (`InvalidOperationException`), which the cooker reports as `BEC0003` naming both assemblies and exits 5; replacing a built-in importer means the game builds its own registry without `CreateDefault`. Game-defined output kinds have a lower-case letter in their code, as the asset database note requires of game kinds.
- **Versions and reimport.** A user importer raises `Version` whenever its output bytes can change, as a built-in does. Because a forgotten bump would serve stale output, the cooker's cache key for an importer that isn't built in also holds its assembly's `ModuleVersionId`, which a deterministic build changes exactly when the code changes (section 4): a rebuilt importer re-imports its sources, a rebuild that changed nothing doesn't. In the editor, after the `Editor/` assembly reloads, the editor compares each importer id's `Version`, `Fingerprint` and module version with the previous registry's, and reimports the assets of every importer that changed (Editor needs).
- **Code reload** ([ADR-0021](../adr/0021-reload-game-code.md)). A registry holds instances of game types, so the editor never keeps one across a reload: it builds a new registry and a new `SourceAssetImporter` from the reloaded assembly, switches the importer it gave the database to the new one (its own `IAssetImporter` forwarding to the current `SourceAssetImporter`), waits for imports running on the old one, then drops it, so the old context can unload. The asset database itself holds no importer type.

### The development runtime's importer

The asset database reaches importers through its seam ([section 4](assets.md#the-import-seam-development-builds)):

```csharp
public sealed class SourceAssetImporter : IAssetImporter, IDisposable    // thread-safe
{
    public SourceAssetImporter(SourceAssetImporterOptions options);  // ArgumentException: registry not frozen; nothing else can fail
    public Result<IReadOnlyList<AssetSource>> ReadMeta(VirtualFileSystem files, VfsPath metaPath);
    public Result<IReadOnlyList<AssetSource>> CreateMeta(VirtualFileSystem files, VfsPath sourcePath);
    public Result<ImportedAsset> Import(AssetImportRequest request, out IReadOnlyList<VfsPath> readPaths);
    public bool TryGetDiagnostics(VfsPath metaPath, List<ImportDiagnostic> destination);   // appends the last import's; false if none; any thread
    public void Dispose();                                           // idempotent; disposes the importers only with OwnsImporters
}

public sealed record SourceAssetImporterOptions
{
    public required ImporterRegistry Registry { get; init; }        // frozen
    public required Logger Logger { get; init; }                     // category "Importers"
    public IFileSystem? MetaFiles { get; init; }                     // writable; the folder res:// is mounted from; null: CreateMeta fails
    public ImportLimits Limits { get; init; } = new();
    public long MaxRetainedBytes { get; init; } = 64L << 20;          // the multi-output memo below
    public bool OwnsImporters { get; init; }                         // Dispose disposes every IDisposable importer of the registry
}

public static class DevelopmentImporter            // stateless; thread-safe; Create allocates the registry and the importer
{
    public static SourceAssetImporter Create(Logger logger, string assetsDirectory, Action<ImporterRegistry>? addImporters = null);
}

public static class ImportReads                    // stateless; thread-safe
{
    public static Result<bool> Matches(VirtualFileSystem files, ImportRead read);   // re-reads, re-lists or re-checks absence; the VFS's errors; allocates per call
}
```

- **`ReadMeta`** parses the sidecar (section 1) and returns one `AssetSource` per entry of `assets`: its id, its kind and the source path (the sidecar's path without `.meta`). It never reads the source, so the database's start-up scan stays fast.
- **Atlas members** follow section 1's rule here too: `ReadMeta` of an atlas member's sidecar returns an empty list, and `CreateMeta` writes a member's sidecar and returns an empty list, so the database catalogues nothing for a member, as a pack holds nothing for it. The importer computes membership with `AtlasMembership.Compute` on its first `ReadMeta` or `CreateMeta` (listing `res://` for atlas definitions and their patterns' directories) and again after every atlas import, which records those same definitions and listings, so any membership change re-imports an atlas first. When the set changes in a running session, the database must read the affected members' sidecars again; the seam has no way to say so, so this is a follow-up on the asset database note (for example a list of sidecars to re-read on `ImportedAsset`), and until it lands a membership change made while the game runs applies at the next start.
- **`CreateMeta`** creates a missing sidecar as section 1 describes and returns what it declares, as `ReadMeta` would. **Where it writes:** `res://` is a read-only mount (`docs/design/platform.md:425`), so the sidecar goes through `MetaFiles`, a writable `IFileSystem` over the same folder (a `DirectoryFileSystem` over the game's `assets/` folder; in tests, the same `InMemoryFileSystem` that is mounted at `res://`), at the sidecar's path relative to `res://`. `DirectoryFileSystem.WriteAllBytes` replaces the file atomically (`src/BrutalEngine.Platform/Vfs/DirectoryFileSystem.cs:56`), and the moved-source match deletes the orphan with its `Delete`. A source no importer claims is `Unsupported`; a shader source (no automatic sidecar) is `Unsupported` with `BEC1014`'s message; an existing sidecar is read, not replaced; with `MetaFiles` null, or read-only, it is `Unsupported` ("this importer can't write .meta files"). A failed write is the file system's `Result`.
- **`Import`** runs `SourceImport.Run` (above) for the request's source with `AllowNewOutputs` true when `MetaFiles` is set (the new output ids are written into the sidecar, as the cooker does; the asset database sees the sidecar change, catalogues the new outputs and imports once more, which finds every id and writes nothing) and false otherwise, and returns the requested id's output: `Data` and its `Dependencies`; and as `readPaths`, after a failed run too, the path of every recorded read except the source and its sidecar (other sidecars read by `ResolveAsset` included, so moving a referenced image's sidecar reloads its users): files, absent paths and listed directories alike. **Watching listings and absent paths.** The asset database watches these as it watches files, and directory events re-trigger the import: a watcher event for a path directly inside a listed directory (a file created, deleted or renamed there) counts as a change to that directory, and an event for an absent path (the file appearing) counts as a change to it; its hash check compares a listed directory's sorted listing, hashed as above, and an absent path's continued absence, where it compares a file's bytes. The asset database note's section 7 speaks of files only, so it takes this rule in a follow-up; The library exposes the comparison as `ImportReads.Matches` (below), so the database doesn't re-implement the listing hash. Diagnostics are logged (warnings at `Warning`, the error in the failed `Result`) and kept per sidecar for `TryGetDiagnostics`, the last import's only, so the editor shows each asset's warnings and the error with its file, line and column. An id the sidecar lists but the import didn't produce fails with `InvalidData` ("run brutal-cook assets"), and so does an id that the sidecar doesn't list any more, or lists with another kind than the request's.
- **The multi-output memo.** Importing an Aseprite file produces its atlas and its pages together, and the database asks for each id separately. The importer keeps the last result of each source, keyed by the sidecar path and the hashes of every input it read, bounded by `MaxRetainedBytes` (least recently used first). A request re-hashes the recorded inputs and reuses the result only if all match, so hot reload never sees a stale memo. A per-source lock makes concurrent requests for two outputs of one source run the import once. The moved-source candidates of section 1 are separate from the memo: a map from each source path this importer imported or created to its length and SHA-256, never evicted (about 100 bytes per source with its path), so evicting a memo entry drops no candidate.
- **`DevelopmentImporter.Create`** is what a game's Debug code calls: `ImporterRegistry.CreateDefault`, then `addImporters` (the shader importer, user importers), `Freeze`, and a `SourceAssetImporter` with `MetaFiles` a writable `DirectoryFileSystem` over `assetsDirectory` and `OwnsImporters` true. `ArgumentException` for a relative directory and `DirectoryNotFoundException` for a missing one, as `DirectoryFileSystem` throws (`docs/design/platform.md:441`); whatever `addImporters` throws propagates.
- Thread-safe, as the seam requires; the database holds it and never disposes it, so its creator does (section 7).

## 3. Importers
| Importer id | Extensions | Outputs (name: kind) | Payload owner |
|-------------|-----------|----------------------|---------------|
| `image` | `.png`, `.tga` | `""`: `TXTR` | the asset database note, section 9 |
| `sprite-atlas` | `.atlas.json` | `""`: `ATLS`; `page-<n>`: `TXTR` | the 2D renderer note; textures as above |
| `aseprite` | `.ase`, `.aseprite` | `""`: `ATLS`; `page-<n>`: `TXTR` | the 2D renderer note; textures as above |
| `audio` | `.wav`, `.ogg`, `.flac`, `.mp3` | `""`: `ACLP` or `ASTM` | the audio note (`ACLP` and `ASTM`) |
| `font` | `.ttf`, `.otf` | `""`: `FONT` (glyph pages inside it) | the text note |
| `shader` | `.slang` (no automatic sidecar) | `""`: `SHDR` | this note |
| `tiled` | `.tmj`, `.tmx` | `""`: `TMAP` | the tilemap note |
| `ldtk` | `.ldtk` | `""`: `TMAP` (the world), `level-<iid>`: `TMAP` | the tilemap note |
| `input-map` | `.inputmap.json` | `""`: `INPM` | the input note |
| `audio-mixer` | `.audiomixer.json` | `""`: `BLOB` (the source bytes) | the audio note (the JSON form); the asset database note (`BLOB`) |
| `material` | `.material.json` | `""`: `MATL` | the 2D materials note ([rendering2d-materials.md](rendering2d-materials.md#4-material-assets)) |

Kind codes are the asset database note's ([section 1](assets.md#1-identity)): it declares `TXTR`, `ACLP` and `ASTM` and reserves `INPM`, `FONT`, `ATLS` and `TMAP` for their modules. This note declares `SHDR`, because it defines that payload; the shader loader belongs to the 2D renderer note, whose material system creates pipelines from it. For the payloads other notes own, the importer serialises what this section lists in the owner's layout, preferably through a writer type the owning module exposes, so the layout lives in one assembly; the owner's note decides. Each such importer issue is blocked by its owner's note (section 9).

**Images (`image`).** PNG and TGA only. Before decoding, a managed header check reads PNG's signature and `IHDR` (width and height) or TGA's 18-byte header (colour-map type 0 or 1, image type 1, 2, 3, 9, 10 or 11, width, height, pixel depth 8, 15, 16, 24 or 32) and enforces section 6's limits, because `Stb.LoadFromMemory(ReadOnlySpan<byte>, int)` (`Brutal.Stb/Stb.cs:42`) detects the format itself and has no size query in BRUTAL's binding. The colour-map byte rules out every other format stb knows, whose signatures put other values there, and the decoded width and height must equal the header's (else `InvalidData`), so stb can only have decoded the checked format. It is called with `desiredChannels = 4`; a null result (`StbImage8.IsNull`, `Brutal.Stb/StbImage8.cs:35`) is `InvalidData` with a fixed message, because `Stb.TryGetFailureReason` (`Brutal.Stb/Stb.cs:316`) reads stb's process-wide failure string, which a concurrent import can overwrite; the image is freed with `Dispose` (`Brutal.Stb/StbImage8.cs:30`). Grey, RGB, palette and 16-bit sources come out as 8-bit RGBA. **Colour space:** every M2 image is sRGB colour (`Rgba8UnormSrgb`); colour profiles and `gAMA` chunks are ignored, and linear data such as normal maps waits for a format addition to the texture payload. **Alpha: decision (this note): premultiplied.** Every colour texture the pipeline writes is premultiplied, so linear filtering and atlas padding never bleed colour from transparent texels: `c' = (c * a + 127) / 255` in integers per channel, with `a` unchanged; renderers blend with `BlendState.PremultipliedAlpha` (`docs/design/graphics.md:549`). Glyph atlases are coverage (`R8Unorm`) and aren't premultiplied. The output is the asset database note's texture payload, version 1, written as its table says; settings: none in M2.

**Sprite atlases (`sprite-atlas`).** A definition file names the images to pack:
```json
{ "version": 1, "sprites": [ "hero/*.png", "ui/button.png" ] }
```

Entries are paths relative to the definition's folder; `*` matches within one path segment. A pattern is expanded by listing its directory with `ListDirectory` (recorded, so a file added to or removed from `hero/` re-imports the atlas), matches are sorted ordinally, each image is read with `ReadFile`, and its id with `ResolveAsset`. The matched images are the atlas's members, and section 1's membership rule applies: each has its own sidecar like any other source, is never cooked on its own, and its id names its region in this atlas; a member whose sidecar doesn't exist yet fails the import (`BEC2103`) with the absent sidecar recorded, so the import runs again once a creator writes it. Settings: `padding` (0-16 px, default 2), `extrude` (0-8 px of repeated edge texels, default 1), `trim` (crop fully transparent borders, default true), `maxPageSize` (64-8,192, a power of two, default 4,096), `powerOfTwo` (default true). **The packer** is MaxRects with best-short-side fit (Jylänki, "A Thousand Ways to Pack the Bin", 2010): rectangles are padded and extruded first, sorted by longer side descending, then area descending, then name ordinally; each goes to the free rectangle with the smallest leftover short side, ties broken by smaller y, then smaller x, then the earlier free rectangle in a list that keeps insertion order. A sprite that doesn't fit starts a new page; one larger than `maxPageSize` is `BEC2101`. A finished page shrinks to the smallest power of two (or multiple of 4) that holds it. Everything is integer arithmetic in a fixed order, so the layout depends only on the images and settings. The atlas output holds, per region: the member's id, its name (the member path without extension), page, rectangle, trim offset and original size; and the page textures' ids. The pages are premultiplied `TXTR` outputs.

**Aseprite (`aseprite`).** An in-house parser of the `.ase`/`.aseprite` format as Aseprite documents it (`docs/ase-file-specs.md` in the Aseprite repository): the header (the file size must equal the file's length), frames and their durations, layer chunks (`0x2004`) with visibility, opacity and grouping, cels (`0x2005`: raw, linked, and zlib-compressed images decompressed to exactly width x height x bytes per pixel), the palette (`0x2019`), tags (`0x2018`: name, frame range, direction, repeat count) and slices (`0x2022`: bounds, nine-slice centre, pivot, per frame). Colour depths 32 (RGBA), 16 (grey and alpha) and 8 (indexed, with the transparent index). Ignored: user data, colour profiles (sRGB assumed) and old palette chunks. `Unsupported`: tilemap layers and tileset chunks (`0x2023`), and layer blend modes other than normal, so a file never cooks to something that looks different from the editor. **Composition** flattens the visible layers bottom to top for each frame with straight-alpha source-over in 8-bit integers (layer and cel opacity multiplied in with `(x * y + 127) / 255`), then premultiplies. Settings: `ignoreLayers` (names), `padding`, `extrude`, `trim`, `maxPageSize`, `powerOfTwo` as for atlases. The frames are packed by the same packer; the atlas output holds a region per frame (index order, with its duration in milliseconds), the tags, and a region per slice key with its nine-slice centre and pivot. Animation clips built from tags are M5's Animation work, reading the same parse.

**Audio (`audio`).** Decoding uses SDL_mixer through BRUTAL's binding, as ADR-0017's one-shot decode describes: `MIX_Init` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:21`) once per process, under a process-wide lock, before the first decoder, because a decoder created before it fails (measured by the ADR's prototype), and no SDL audio subsystem, which decoding doesn't need (measured), so the cooker runs on hosts with no audio device; then per import the source bytes wrapped with `SDL_IOFromConstMem` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2916`), a decoder created with `MIX_CreateAudioDecoder_IO` (`Brutal.Sdl.Mixer/Generated/SdlMixer.PInvoke.gen.cs:1018`) with `closeio` true, its format read with `MIX_GetAudioDecoderFormat` (`:1048`), the PCM pulled with `MIX_DecodeAudio` (`:1058`) as 32-bit float at the source's rate and channel count until it returns 0 (a negative return is `InvalidData`), and the decoder destroyed with `MIX_DestroyAudioDecoder` (`:1028`). Every status is checked; a decoder that can't open is `InvalidData` naming the format, with `SDL_GetError`'s text. Each decoder is used by one import's thread only, which the prototype measured off the main thread; concurrent imports use separate decoders. The audio note reads two more facts from SDL_mixer's source, and the importer follows them: `MIX_Init` and `MIX_Quit` calls are counted, so the importer and `Audio.Sdl3` can share a development process; and a failed `MIX_CreateAudioDecoder_IO` with `closeio` true has already closed the stream, so the importer never closes it. The importer never calls BRUTAL's `SdlMixer.Quit` (`Brutal.Sdl.Mixer/Manual/Libraries/SdlMixer.Init.cs:5`), which also frees BRUTAL's callback handles that a running `Audio.Sdl3` still uses; its one counted `MIX_Init` ends with the process. Sources: 1 or 2 channels, 8,000-192,000 Hz (others `Unsupported`).

**What it writes is the audio note's.** ADR-0017 gives the audio note the sample format, the short/long threshold and the rule for long sources that aren't Ogg Vorbis, and that note defines both payloads: `ACLP`, the cooked clip (a header and interleaved PCM), and `ASTM`, the cooked stream (a header followed by the Ogg Vorbis file's bytes). The importer writes them as that note's tables say and redefines neither. Its policy, which the importer applies: a source of at most 10 seconds cooks to `ACLP`; a longer Ogg Vorbis source cooks to `ASTM` and streams; a longer source that isn't Ogg Vorbis cooks to `ACLP` with the warning `BEC2302` ("streams ship as Ogg Vorbis (ADR-0017): cooked to PCM in memory; convert the file to stream it"), because nothing in the stack encodes Vorbis. Settings:

- `mode`: `auto` (the default: the policy above), `clip` (always `ACLP`) or `stream` (always `ASTM`). `stream` on a source that can't stream (not Ogg Vorbis, or more encoded bytes than the stream payload's 128 MiB) is `BEC2301`, an error naming the file.
- `sampleFormat`: `int16` (the default) or `float32`: the clip payload's sample format. Streams ignore it.
- `loopStart`: the loop start in frames, 0 (the default) up to the frame count minus 1, written into either payload's loop start; beyond it, `BEC2303`.

**Loops in a source are never baked in.** Loop points come from the `.meta` only (`loopStart`). SDL_mixer's decoders also apply loops they find in a file, and the one-shot decode follows them: a finite loop would be baked into the clip's samples and frame count, where nothing at run time can see it, and an infinite one would decode until a limit fails. Two rules prevent it:

1. **Every decoder is created with loops ignored.** The importer builds a properties set (`SDL_CreateProperties`, `SDL_SetBooleanProperty`, `SDL_DestroyProperties`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2167`, `:2296`, `:2447`) holding `MIX_PROP_AUDIO_LOAD_IGNORE_LOOPS_BOOLEAN` true (BRUTAL's `PropAudioLoadIgnoreLoopsBoolean`, `Brutal.Sdl.Mixer/Generated/SdlMixer.Constants.gen.cs:15`). It passes the set as `MIX_CreateAudioDecoder_IO`'s `props`, which SDL_mixer copies into the decoder's load properties (`SDL_mixer/src/SDL_mixer.c:3082`, `:3094`), and destroys it after the call, checking every status. The WAV decoder then skips `smpl` chunks (`SDL_mixer/src/decoder_wav.c:1245`, `:1303`), whose forward loops it would otherwise add (`:1035`), a play count of 0 being infinite (`:1190`). The FLAC decoders drop the loops their Vorbis comments declare (`SDL_mixer/src/decoder_drflac.c:179`, `SDL_mixer/src/decoder_flac.c:379`), and so does the libvorbis decoder (`SDL_mixer/src/decoder_vorbis.c:220`). dr_mp3 reads no loop metadata.
2. **Ogg Vorbis loop tags are refused.** The stb_vorbis decoder, the one ADR-0017 lists for Ogg Vorbis, parses the comments and loops whatever the property says (`SDL_mixer/src/decoder_stb_vorbis.c:170-180`). So the importer reads the Vorbis comment header with its in-house Ogg reader before any decoder opens, and finds loop tags exactly as SDL_mixer does. A comment name that starts with `LOOP` (ASCII case-insensitive) has a `_` or `-` at position 4 removed (`SDL_mixer/src/SDL_mixer_metadata_tags.c:1280-1283`). The result is then compared case-insensitively with `LOOPSTART`, `LOOPLENGTH`, `LOOPEND` and `LOOPCOUNT` (`SDL_mixer/src/SDL_mixer_metadata_tags.c:1295-1303`), so `LOOP_START`, `loop-end` and `Loop_Count` are loop tags too. A source with any of them fails with `BEC2304` ("loop tags in an Ogg Vorbis source: remove them and set loopStart in the .meta"), naming each tag as written. This applies to every Ogg Vorbis source, cooked as a clip or a stream. It is the audio note's rule ([#686](https://github.com/harry-stanley/brutal-engine/pull/686), *Streaming*: the importer refuses a source that carries them, and a tagged file that reaches the runtime anyway fails its pass check); that note lists the four names without the separator rule, which it takes in a follow-up.

**Float to `Int16`, decision (this note): one fixed order.** The decoder gives 32-bit floats; for `int16` each sample `x` is converted as follows. A non-finite `x` (NaN or an infinity) fails the import with `InvalidData` naming the frame. Then `x` is clamped to [-1, 1]; `y = x * 32767f` is computed in single precision (one IEEE multiplication, correctly rounded on every OS, rule 4); `y` is rounded to the nearest integer with ties to even (`MathF.Round(y, MidpointRounding.ToEven)`); and the result, in [-32767, 32767], is stored. No dither, because dither needs random numbers (rule 1). `float32` clips store the decoded samples unchanged after the same finiteness check, which the clip payload also requires.

**Streams.** Only Ogg Vorbis sources stream. They are checked by an in-house reader of Ogg pages and the Vorbis identification header (channels and rate come from it), then by a full decode, which measures the frame count the stream header carries and makes a corrupt file fail at cook time. The output is the audio note's stream header followed by the source file's bytes, stored uncompressed as the asset database note requires. Loop playback and the rest of the streaming state are Audio's.

**Fonts (`font`).** TrueType and OpenType files (collections are `Unsupported`). The import is one call to the Text module's `FontBaker.Bake`, which rasterises every requested glyph with the same FreeType code the runtime uses, packs them with Text's skyline packer and writes the whole `FONT` payload: the face, the per-size metrics, the glyphs and the `R8Unorm` pages, which live inside that payload and are no sub-assets of their own. That payload, the baker and its determinism are the text note's ([#687](https://github.com/harry-stanley/brutal-engine/pull/687), section 9, *The font asset*); the importer maps its settings onto `FontBakeOptions` and checks them first. Settings: `sizes` (1-16 pixel sizes, 4-512), `mode` (`bitmap` or `sdf`), `characters` (`ascii`, `latin1`, or a list of code point ranges), `sdfSpread` (2-32 px, SDF mode only, default 8), `hinting` (`normal`, `light`, `none` or `mono`, bitmap mode only; `mono` is the pixel-font mode, exact 1-bit output with no anti-aliasing), `pageSize` (256-4,096, a power of two, default 1,024). Characters missing from the font (`FontBakeOutput.MissingCodePoints`) are listed in a `BEC2401` warning; glyphs that don't fit 16 pages fail the bake, reported as `BEC2402`.

**Shaders (`shader`, in `BrutalEngine.Importers.Shaders`).** Settings: `entryPoints`, 1-16 objects with a `name` (an ASCII identifier) and a `stage` (`vertex`, `fragment` or `compute`), required; `matrixLayout`, `column-major` (the default) or `row-major`. They are the shader verb's `--entry <name>:<stage>` and `--matrix-layout`, with the same rules ([the cook tool note](cook.md#command-line)), because a Slang source doesn't say which of its functions are entry points of which stage. **Decision (this note): the importer compiles exactly as M1's shader verb does,** so the same source gives the same SPIR-V either way: the verb's `SlangShaderCompiler` (`tools/BrutalEngine.Cook/Shaders/SlangShaderCompiler.cs:14`) is internal to the cook tool and stays there, unchanged (ADR-0012's subject), and the importer repeats its configuration: a compile request per import (`TryCreateCompileRequest`, `Brutal.Slang/Generated/InterfacesExt.gen.cs:103`; `ICompileRequest`, a disposable struct, `Brutal.Slang/Generated/Structs.gen.cs:23`), target SPIR-V (`SetCodeGenTarget`, `:80`, with `CompileTarget.Spirv`, `Brutal.Slang/Generated/Enumerations.gen.cs:261`), the `spirv_1_6` profile (`FindProfile`, `Brutal.Slang/Generated/Interfaces.gen.cs:191`; `SetTargetProfile`, `Brutal.Slang/Generated/Structs.gen.cs:90`), the matrix layout (`SetMatrixLayoutMode`, `:115`), one translation unit (`AddTranslationUnit`, `:175`) and one `AddEntryPoint` per entry in settings order (`:226`), `Compile` (`:273`), and each entry's code copied out of `GetEntryPointCode` (`:308`) before the request is disposed (`:25`). The importer adds three things the verb doesn't need: the source comes from `ReadSource` as a string (`AddTranslationUnitSourceString`, `:195`) under its `res://`-relative path, so no absolute path reaches Slang; debug information is off (`SetDebugInfoLevel`, `:120`, with `DebugInfoLevel.None`, `Brutal.Slang/Generated/Enumerations.gen.cs:434`); and the assets folder is the only search path (`AddSearchPath`, `Brutal.Slang/Generated/Structs.gen.cs:160`), because Slang reads imported modules from disk itself: BRUTAL's `SetFileSystem`, which would route them through the VFS, is internal (`:30`). A test cooks the engine's committed built-in shader sources through the importer and compares each entry's code with the committed `.spv` the CI `cook` job checks, so the two paths can't drift apart unnoticed. The files the module imported, from `GetDependencyFileCount` and `GetDependencyFilePath` (`:288`, `:293`), are read again through `ReadFile` so they are hashed; one outside the assets folder is `BEC2502`. Slang's diagnostics (`GetDiagnosticOutput`, `:278`: `error[E…] --> path:line:col`, `docs/spikes/README.md:150`) become `BEC2501` diagnostics at that position.

```csharp
namespace BrutalEngine.Importers.Shaders;

public sealed class SlangShaderImporter : IImporter, IDisposable   // thread-safe; one lock serialises its Slang calls (below)
{
    public static Result<SlangShaderImporter> Create(SlangShaderImporterOptions options);   // Native: no global session; allocates
    public ImporterInfo Info { get; }                                // "shader", ".slang", SHDR, CreatesMetaAutomatically false, Fingerprint the build tag
    public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion);   // allocates
    public Result Import(ImportContext context);                     // ObjectDisposedException after Dispose; allocates per import
    public void Dispose();                                           // idempotent; waits for a running import, then releases the global session
}

public sealed record SlangShaderImporterOptions    // immutable; any thread
{
    public string? SearchDirectory { get; init; }                    // absolute: the folder res:// is mounted from; null: imports fail (BEC2502)
}
```

`Create` calls `Slang.TryCreateGlobalSession` (`Brutal.Slang/Slang.cs:68`) and returns a failed status as `ErrorKind.Native` with its code, and a native library that doesn't load (`DllNotFoundException`, or a `TypeInitializationException` around it, which M1's compiler catches the same way, `tools/BrutalEngine.Cook/Shaders/SlangShaderCompiler.cs:44`) as `ErrorKind.Native` too: a missing or broken native package is an expected failure on a machine without it, so it isn't an exception. It also checks that the `spirv_1_6` profile exists. **Threading.** Neither BRUTAL's binding nor Slang's header says which calls may run concurrently on one global session, so the importer holds one lock around every Slang call, from creating an import's compile request to disposing it: shader imports of one importer run one at a time, and other importers' imports run beside them. The global session is a COM proxy released with `Slang.Release` (`Brutal.Slang/Slang.cs:204`) on the thread that uses it, children before parents, as the binding requires (`Brutal.Slang/Slang.cs:9-11`); `Dispose` takes the same lock, so it waits for a running import, then releases the global session. The importer issue may drop the lock only with a stress test that shows concurrent compile requests are safe. A game, the editor or the cooker adds the importer with `registry.Add(created.Value)` before `Freeze` and disposes it after the last import (`SourceAssetImporterOptions.OwnsImporters` does that for a game's Debug build).

**Reflection** comes from the compiled request: `GetReflection` (`Brutal.Slang/Generated/Structs.gen.cs:378`) returns the `Reflection` the raw entry points take (`Brutal.Slang/Generated/GlobalUsings.gen.cs:59`); the binding's layout types are empty structs, so the importer calls those entry points directly, as spike S4 found it must (`docs/spikes/README.md:153`): parameters with `spReflection_GetParameterCount`, `spReflection_GetParameterByIndex`, `spReflectionParameter_GetBindingIndex` and `spReflectionParameter_GetBindingSpace` (`Brutal.Slang/Generated/Slang.gen.cs:1175`, `:1178`, `:1070`, `:1073`), their categories and binding-range types with `spReflectionTypeLayout_GetParameterCategory` and `spReflectionTypeLayout_getBindingRangeType` (`:621`, `:665`), push-constant sizes with `spReflectionTypeLayout_GetSize` (`:561`), entry points with `spReflection_getEntryPointCount`, `spReflection_getEntryPointByIndex`, `spReflectionEntryPoint_getName` and `spReflectionEntryPoint_getStage` (`:1236`, `:1239`, `:1091`, `:1115`), vertex inputs through the entry point's parameters (`spReflectionEntryPoint_getParameterCount`, `:1106`; `spReflectionVariableLayout_GetTypeLayout`, `:849`), and compute group sizes with `GetComputeThreadGroupSize` (`Brutal.Slang/EntryPointLayoutExtensions.cs:14`). Each binding maps to the render interface's `BindingType` (`docs/design/graphics.md:586`): constant buffers to `UniformBuffer`, read-write structured buffers to `StorageBuffer`, structured buffers to `ReadOnlyStorageBuffer`, textures to `SampledTexture`, read-write textures to `StorageTexture`, sampler states to `Sampler`. Anything else (combined texture-samplers, unbounded arrays, acceleration structures) is `BEC2503`, `Unsupported`. Vertex inputs map to the shader-side `VertexFormat` (`docs/design/graphics.md:563`): `float` to `Float32` through `float4` to `Float32x4`, `uint` to `Uint32`, `uint2` to `Uint32x2`, `int` to `Sint32`; a buffer-side format such as `Unorm8x4` is the material's choice, not the shader's.

**The shader payload (`SHDR`, payload version 1).** Little-endian. The tables follow the 48-byte header in this order; then each entry point's SPIR-V, in entry-point order, the first at the end of the vertex-input table rounded up to a multiple of 4 and each next one directly after the previous (SPIR-V lengths are multiples of 4); then the string table (UTF-8, no terminators), which ends the payload:

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 2 | Flags | `u16`, 0 |
| 4 | 2 | EntryPointCount | `u16`, 1-16 |
| 6 | 2 | BindingCount | `u16`, 0-256 |
| 8 | 2 | VertexInputCount | `u16`, 0-32 |
| 10 | 2 | PushConstantSize | `u16`, a multiple of 4, 0-256 (0: none) |
| 12 | 2 | PushConstantStages | `u16`, `ShaderStages` bits; 0 exactly when the size is 0 |
| 14 | 2 | MatrixLayout | `u16`: 0 column-major, 1 row-major, the setting the code was compiled with |
| 16 | 4 | StringTableOffset | `u32`: the end of the last entry point's code |
| 20 | 4 | StringTableLength | `u32`; the payload ends at `StringTableOffset + StringTableLength` |
| 24 | 16 | SourceHash | the first 16 bytes of a SHA-256 over the compiler tag, then the source's and each imported file's `res://` path and bytes, in ordinal path order |
| 40 | 4 | CompilerTagOffset | `u32`, into the string table: Slang's build tag (`GetBuildTag`, `Brutal.Slang/IGlobalSessionExtensions.cs:17`) |
| 44 | 2 | CompilerTagLength | `u16` |
| 46 | 2 | Reserved | 0 |

- **Entry point** (24 bytes each, in settings order): `Stage` `u16` (one `ShaderStages` bit, `docs/design/graphics.md:519`), `ThreadGroupX`, `Y`, `Z` `u16` each (1 or more for compute; 0 otherwise), `NameOffset` `u32`, `NameLength` `u16`, reserved `u16`, `CodeOffset` `u32` (from the payload's start), `CodeLength` `u32` (a multiple of 4, at least 20, starting with `0x07230203`). No two have the same name, because a material finds its entry point by name alone. The header's `PushConstantStages` are only stages that an entry point has. A reader doesn't check the SPIR-V behind the magic number: a driver may refuse it, or do worse with a hostile one, so a game loads shaders from its own packs only.
- **Binding** (16 bytes each, ascending by set, then binding, without a repeat): `Set` `u16`, `Binding` `u16`, `Type` `u8` (a `BindingType` value), reserved `u8`, `Count` `u16` (1 for non-arrays, never 0), `Visibility` `u16` (`ShaderStages` bits of the entry points that use it: at least one, and only stages that an entry point has), `NameLength` `u16`, `NameOffset` `u32`.
- **Vertex input** (12 bytes each, ascending by location without a repeat; the vertex entry point's, so there are none without one): `Location` `u16`, `Format` `u8` (a `VertexFormat` value), reserved `u8`, `NameOffset` `u32`, `NameLength` `u16`, reserved `u16`.
- **Strings** are stored in the order their fields appear: the compiler tag, then names in table order. A reader doesn't check that order, because it has no effect. A name is 1 to 256 bytes long, lies inside the string table, and is valid UTF-8 without U+0000. Reserved bytes and padding are zero.
- The loader passes each entry point's code to `CreateShaderModule` (`docs/design/graphics.md:489`) as one `ShaderCode` with `ShaderCodeFormat.SpirV` (`docs/design/graphics.md:502-503`): one module per entry point, as M1's built-in shaders are. It builds bind group layouts and the push-constant range (`docs/design/graphics.md:518`) from the tables: the reflection blobs the render interface note expects from M2's cooker (`docs/design/graphics.md:508`). A later code format (for another backend) is a payload version 2.
- **Staleness.** `SourceHash` and the compiler tag identify what a blob was cooked from. The cooker's cache and the development database re-import a shader whose inputs change, which is where docs/02's "stale shaders are detected" (`docs/02-tech-stack.md:56`) holds; a release runtime has no source to compare and checks the payload version only.
- **Built-in shaders** stay on ADR-0012's path (the shader verb, committed SPIR-V, layouts declared in C#) until the ADR that moves them to reflection.

**Tilemaps (`tiled`, `ldtk`).** Orthogonal maps only (the decision above); isometric, staggered and hexagonal maps are `BEC2601`, `Unsupported`.

- **Tiled:** JSON maps (`.tmj`) and tilesets (`.tsj`), and XML (`.tmx`, `.tsx`), format version 1.10 or later; older: `Unsupported`. Finite and infinite (chunked) maps; tile layer data in CSV or base64, uncompressed, zlib or gzip (decoded to exactly width x height x 4 bytes); zstd is `Unsupported`. Global tile ids keep their flip bits (horizontal, vertical, diagonal); the hexagonal 120° bit is `BEC2601`. Embedded and external tilesets, each tileset image resolved to its texture's id with `ResolveAsset` (so the image needs its own sidecar), image-collection tilesets `Unsupported` in M2. Object layers (rectangles, points, ellipses, polygons, polylines, tile objects; templates `Unsupported`), group layers flattened with their offsets, typed custom properties (bool, int, float, string, colour, file resolved to an asset id, object reference), layer offset, parallax, opacity and visibility, per-tile properties, animations and collision objects.
- **LDtk:** project files (`.ldtk`) with `jsonVersion` 1.5.0 or later, and external level files (`.ldtkl`, read with `ReadFile`). Each level is an output named `level-<iid>`, from the level's unique identifier in lower case, so renaming or reordering levels keeps their ids; the main output is the world (level list, positions, layer and tileset definitions). Layer instances: Tiles, IntGrid, AutoLayer (the tiles LDtk has already generated) and Entities with their typed fields. Tileset images resolved as for Tiled.
- **Output** (both): the map size, tile size, layers in order, cells as tileset-and-tile ids with flip bits, chunked as the tilemap note specifies, tilesets with their texture ids, properties and objects, in the tilemap note's layout. Before writing a byte, the `TMAP` writer checks the tilemap note's payload limits (every header count against its range, then the payload's total against the default `MaxAssetBytes`) and fails the import with `BEC2601` naming the count or the total and its limit ([tilemap note, section 7](tilemaps.md#7-the-cooked-format)). Auto-tiling rules are the Tilemaps module's runtime feature, not the importer's.

**Input maps (`input-map`).** The JSON form is the input note's (section 9 there): the importer validates the source with `InputMap.FromJson` and writes `InputMap.ToJson`'s canonical bytes as the `INPM` payload, with no dependencies. `FromJson`'s failure is reported as `BEC2701` with its message. Settings: none. **Mixer setups (`audio-mixer`).** Decision (recorded with #704): `brutal-cook` packs `*.audiomixer.json` files; the publish step copies no loose files. The importer validates the source with `AudioMixerSetup.FromJson` (the [audio note's](audio.md#mixer-setup-and-effects) JSON form) and writes the source bytes unchanged as a `BLOB` output (`AssetKind.Bytes`), with no dependencies, so a release build's `res://` serves the file from the pack, where the Audio module reads it by path (`AudioModuleOptions.MixerSetup`, [runtime note, the Audio module](runtime.md#the-audio-module)). `FromJson`'s failure is reported as `BEC2901` with its message. Settings: none. Importers references `BrutalEngine.Audio` for `FromJson`, a lower layer, as it references Input for input maps.

**Not in M2.** Animations (sprite-sheet clips from Aseprite tags, property curves, skeletal data) come with M5's Animation note; localisation tables with M5's localisation work; scenes and prefabs with M3's text scenes ([ADR-0022](../adr/0022-text-scenes.md): the cooker gains a scene and prefab importer). Each adds an importer through the same registry.

## 4. The assets command

```text
Usage: brutal-cook assets [options] <assets-dir>
       brutal-cook meta [--importer <id>] [--settings <json>] <source-file>...

assets   Import every source under <assets-dir> and write one pack.
  -o, --output <file>          The pack to write (required). Replaced atomically; untouched when the cook fails.
      --cache <dir>            The incremental cache. Default: <output>.cache, next to the pack.
      --no-cache               Import every source; read and write no cache.
  -j, --jobs <n>               Parallel imports, 1-64. Default: the processor count, at most 16.
      --locked                 Never create, move or change a .meta file; one that would change is an error (for CI).
      --importers <assembly>   Load user importers from an assembly (a project's Editor/ one, or a tool). Repeatable.
      --reference-pack <file>  A pack whose ids this pack's assets may depend on. Repeatable.
      --compression <mode>     auto (default), none, deflate or brotli. A .meta's "compression" overrides it.
      --manifest <file>        Also write the pack's manifest (JSON).
      --diagnostics <format>   text (default, on stderr) or json (one object per line, on stdout).
      --warnings-as-errors     Fail on warnings too.
      --verbose                Also print infos, timings and exception stacks (text only).
      --help                   Print this text and exit 0.

meta     Create the sidecar of each <source-file> that has none, with default settings or the given ones
         (shaders, whose importer creates none automatically, need --settings with their entry points).
      --importer <id>          The importer. Default: the one claiming the file's extension.
      --settings <json>        The settings object, checked against the importer's schema.
      --importers <assembly>   As for assets. Repeatable.

Exit codes (the cook tool's, plus the assets verbs' from 7 up):
   0 success          3 <assets-dir>, a source file, an --importers assembly or a --reference-pack file is missing
   4 the pack, its manifest, a .meta file or the cache can't be written    5 internal error, or an importer clash
   6 --locked found a .meta file to create, move or change (nothing was written)
   7 asset errors (diagnostics name each)    8 the cache is in use by another run    9 cancelled    64 usage error
```

- **The tool's shape.** M1's `brutal-cook` dispatches verbs through an immutable table of exact names (`tools/BrutalEngine.Cook/Cli/Dispatcher.cs:26-28`), each verb a `CookVerb` taking its arguments and the two writers (`tools/BrutalEngine.Cook/Cli/CookVerb.cs:11`). `assets` and `meta` are two more rows in that table and follow the shader verb's conventions ([the cook tool note](cook.md#command-line)): options in any order, each once unless it says repeatable, `--help` anywhere prints the verb's usage and exits 0, relative paths against the working directory. An option's value is the next argument, whatever it looks like, so `--help` behind an option that takes a value is that value. `--cache` together with `--no-cache` is a usage error, because one of the two must be a mistake. Exit codes come from `CookExitCode` (`tools/BrutalEngine.Cook/CookExitCode.cs`): the assets verbs reuse 0, 3 (input missing), 4 (output can't be written), 5 (tool failure), 6 (a check found differences and wrote nothing) and 64 (usage) in the meaning the cook tool note gives them ([its exit codes](cook.md#exit-codes)), and add 7, 8 and 9, since new verbs add codes from 7 up and 1 is never used. Nothing here changes the shader verb. A `meta` run that finds an existing sidecar leaves it as it is and reports `BEC1012` (info).
- **One exit code per run,** the first in this list that applies: 64 (usage, checked before anything runs); 3 (a missing input, a `--reference-pack` file included, checked before any import); 8 (the cache is in use); 5 (an internal error or an importer clash); 9 (cancelled); 4 (the pack, its manifest, a `.meta` file or the cache can't be written); 7 (any asset error, warnings included with `--warnings-as-errors`); 6 (the only errors are `--locked` findings: `BEC1001`, `BEC1010` and `BEC1013`); 0. So 7 outranks 6: a run with both asset errors and `--locked` findings exits 7, and 6 keeps the shader verb's meaning, a check that found differences and wrote nothing. Every diagnostic is printed whatever the code.
- **Steps.** (1) Mount `<assets-dir>` as `res://` through a read-only `DirectoryFileSystem` and walk it in ordinal order; load the `--importers` assemblies and build the registry (section 2, user importers); then, before step 2, compute atlas membership (section 1, `AtlasMembership.Compute`: every atlas definition read and the directories its patterns name listed, not cached, because definitions are small), because step 2's creation and step 3's source list both apply it. (2) Read every sidecar; report orphans and duplicates; match sources moved without their sidecar and create missing sidecars (section 1). (3) Import every source except atlas members, from the cache when it hits, on `--jobs` workers. (4) Without `--locked`, write the changed and created sidecars and delete matched orphans, through a writable `DirectoryFileSystem` over `<assets-dir>`, whose writes replace each file atomically (`src/BrutalEngine.Platform/Vfs/DirectoryFileSystem.cs:56`). (5) Check dependencies. (6) Write the pack, then the manifest. Any error stops before step 6: no pack is written and the old one is kept, but cache entries of sources that imported cleanly are saved, so the next run is still incremental.
- **The incremental cache.** One cache entry per source, in `<cache>/v1/sources/<hex SHA-256 of the source's relative path>`, holds the key and the outputs; payloads live once each in `<cache>/v1/payloads/<hex SHA-256>` (content-addressed, so identical outputs are stored once), with their compressed forms beside them under the codec and its settings. The **key** is: the cache format version; the cooker's version; the importer's id, `Version` and `Fingerprint`, and for an importer that isn't built in its assembly's `ModuleVersionId` (section 2, user importers); the canonical sidecar bytes; and every recorded read (section 2): files by path, length and SHA-256, absent paths by path, and listings by directory, entry count and the SHA-256 of the sorted listing. A run checks each again (`ImportReads.Matches`: files re-hashed, absent paths still absent, directories re-listed) and hits only if every one matches, so a file added under an atlas glob or a missing file that now exists misses the cache: content hashes, never timestamps, which differ between checkouts and which the VFS doesn't report. Compressed forms are keyed by codec, level and the .NET runtime version as well (section 5). Entries are written to a temporary file and renamed, so a crash leaves no half entry; an unreadable entry is a miss (`BEC3010`, info). A lock file held for the whole run makes a second cooker on the same cache exit 8. A successful run deletes entries of sources it didn't visit and payloads nothing references. `--no-cache` imports everything and touches no cache.
- **Dependency tracking.** File dependencies are the reads each import records: Tiled tilesets, LDtk level files, Slang imports, atlas members, the directories atlas globs list, the sidecars `ResolveAsset` read, and the paths found absent. They invalidate the cache entry and drive hot reload. Asset dependencies are the `Dependencies` of each output; after all imports, each must name an output of this cook or an entry of a `--reference-pack` (`BEC3001` otherwise), and the graph of this cook's outputs must be acyclic (`BEC3002`, naming the cycle in id order), as the asset database note expects of cooked packs ([section 3](assets.md#3-the-database)). An id that is both cooked and in a reference pack is `BEC3003`, because mounting both would fail.
- **Parallel import, deterministic output.** Sources are sorted ordinally and imported by a pool of `--jobs` workers; each result is stored by its source's index, never in completion order. Diagnostics are printed in source order as soon as every earlier source is done. The pack's entries are sorted by `AssetId`, as the format requires, so neither scheduling nor the OS's file order can change a byte. Payloads go to the cache's payload store as they finish (to a temporary store with `--no-cache`), so memory holds at most `--jobs` imports.
- **Pack writing** follows the asset database note's [section 6](assets.md#6-the-pack-format), version 1, exactly: the header, the 64-byte entries sorted by id, the dependency table (each output's ids ascending, without duplicates), the path table, zero padding, the data in entry order. The first asset a source's sidecar declares (its main output, `name` `""`) gets the source's path relative to `res://` as its path, which the asset database's path lookup resolves to that asset ([its section 1](assets.md#references-from-scenes-and-code)); other outputs get none (`PathLength` 0), because paths must be unique. **Compression** per entry: `none` stores; `deflate` is raw Deflate through `DeflateStream` with `ZLibCompressionOptions { CompressionLevel = 9, CompressionStrategy = Default }`; `brotli` is `BrotliEncoder` with quality 9 and window 22. `auto` chooses Deflate when the payload is at least 1 KiB and Deflate saves at least an eighth of it, and stores otherwise. Streamed audio (`ASTM`) and already-compressed payloads are always stored, as the reader requires. Levels are numbers, not `CompressionLevel` names, so a runtime that remaps the names can't change the output. The file is written to `<output>.tmp` and renamed over the output.
- **The manifest** (`--manifest`) lists the pack and every entry, canonical as the sidecars are: `{"version":1,"pack":{"length":…,"sha256":…},"entries":[{"id":…,"kind":…,"path":…,"compression":…,"length":…,"storedLength":…,"payloadSha256":…,"storedSha256":…},…]}`, entries in pack order, no absolute paths and no times. The determinism job (section 5) compares manifests.

**Diagnostics.** With `--diagnostics json`, stdout carries only one JSON object per line, with these properties in this order, each omitted when it doesn't apply:

```json
{"severity":"error","code":"BEC2202","file":"sprites/hero.aseprite","offset":4096,"asset":"0f8fad5b-d9cb-469f-a165-70867728950e","message":"cel 3 of frame 2: zlib data decodes to 4100 bytes, expected 4096"}
{"severity":"error","code":"BEC1002","file":"sprites/hero.png.meta","line":4,"column":13,"message":"\"settingsVersion\" must be a positive integer"}
{"severity":"info","code":"BEC0001","message":"cooked 120 assets from 87 sources (3 imported, 84 from the cache): 2 errors, 0 warnings"}
```

`severity` is `error`, `warning` or `info`; `code` is `BEC` and four digits, or 1 to 32 ASCII letters and digits of its own from an importer outside the engine; `file` is relative to `<assets-dir>` with `/` separators; `line` and `column` are 1-based (text formats); `offset` is a byte offset (binary formats); `asset` is the id when one is known. The last line is always the `BEC0001` summary. Text diagnostics on stderr use MSBuild's canonical form, so IDEs and CI annotate them: `assets/sprites/hero.png.meta(4,13): error BEC1002: "settingsVersion" must be a positive integer`. The rules of both forms:

- **What is counted is what is printed.** With `--warnings-as-errors` a warning is printed and counted as an error, so the summary never disagrees with the exit code. A severity that isn't defined is an error. The summary doesn't count itself, and says "1 error", "1 asset" and so on in the singular.
- **One diagnostic is one line.** Its path and its message come from files and importers. Text shows control characters, line and paragraph separators, the characters that reorder text (U+202A to U+202E and U+2066 to U+2069) and halves of surrogate pairs as `\uXXXX`, and cuts a message at 8,192 characters, counted before that, with `...` behind it. JSON never cuts. It writes everything outside ASCII as `\uXXXX`, so a console's code page can't damage it, half of a pair as `\uFFFD`, because .NET's readers throw on such a half, and `\n` at the end of a line on every system.
- **The file** is the diagnostic's own, or else the source. One that isn't below `res://`, such as `user://save.bin`, is printed whole. In text the folder stands in front as it was given, without the separators at its end, so `.` gives `./sprites/hero.png`; without a file, the line starts with `brutal-cook`.
- **The position.** Text has a line without a column as `(4)`, a column without a line not at all, and nothing without a file. A byte offset stands behind the message: ` (offset 4096)`. In JSON each number stands on its own. A line or column below 1 and an offset below 0 don't apply.
- **`--verbose`** adds infos, timings (`brutal-cook: import: 1234 ms`, without a severity or a code, so that no tool takes one for a diagnostic) and, under a `BEC0002`, the importer's exception with its stack, each line indented by two spaces. MSBuild's `Exec` task looks past the indentation, so it takes a line in there that has the form of an error for one. JSON always has infos, and never timings or stacks.
- **A writer that fails,** such as a closed pipe, ends the run as an error of the tool. A diagnostic is counted before it is written.

Codes are stable and never reused:

| Range | Area | Codes this note defines |
|-------|------|-------------------------|
| `BEC0xxx` | The command | `0001` summary; `0002` an importer threw; `0003` two importers claim an id or extension; `0004` an import failed and nobody reported why, or its outputs break a rule; also how many diagnostics were left out (info) |
| `BEC1xxx` | Sidecars | `1001` missing (`--locked`, unmatched while an orphan exists, or gone when its source is imported); `1002` malformed; `1003` duplicate id; `1004` unknown importer; `1005` orphan; `1006` newer version or settings version; `1007` output kind mismatch; `1008` a setting breaks its schema; `1010` would change (`--locked`); `1011` output has no id; `1012` created, or already exists (`meta`); `1013` moved source matched by content hash; `1014` no automatic sidecar for this importer |
| `BEC2xxx` | Importers: `20` images, `21` atlases and the packer, `22` Aseprite, `23` audio, `24` fonts, `25` shaders, `26` tilemaps, `27` input maps | `2101` sprite larger than a page; `2102` image in two atlases; `2103` atlas member has no sidecar yet; `2301` stream forced on a source that can't stream; `2302` long sound cooked to PCM (warning); `2303` loop start out of range; `2304` SDL_mixer loop tags in an Ogg Vorbis source; `2401` missing characters; `2402` glyphs don't fit the font's pages; `2501` compile error; `2502` import outside the assets root; `2503` unsupported binding; `2601` unsupported orientation or flag; `2701` invalid input map. Each importer issue lists the rest of its range in its importer's documentation |
| `BEC28xx`, `BEC29xx` | Importers: `28` materials ([rendering2d-materials.md](rendering2d-materials.md#4-material-assets)), `29` audio mixer setups | `2801` invalid material source; `2802` a shader or texture path that isn't a `.slang`, `.png` or `.tga` source with a sidecar; `2803` unknown built-in shader or parameter; `2901` invalid mixer setup (`FromJson`'s message) |
| `BEC3xxx` | Dependencies, packs, the cache | `3001` unresolved dependency (naming the atlas when the id is an atlas member's); `3002` cycle; `3003` id also in a reference pack; `3010` unreadable cache entry |

Errors set exit code 7; an exception in the cook tool itself, outside an import, is 5 with its stack on stderr. With `--diagnostics json`, stdout carries nothing but those lines (and `--help` prints only its text), so a CI step or the editor can parse it line by line.

## 5. Determinism

**What is guaranteed.** For one cooker build and one .NET runtime version, the same sources and sidecars give a byte-identical pack and manifest whatever `--jobs` is, whether the cache is cold, warm or off, in whatever order the OS lists files, from whatever directory and absolute location, at whatever time, under whatever user and culture. This follows from section 2's importer rules and section 4's ordering and pinned encoder settings, and is tested on every run of the determinism job on one OS.

**Across Windows and Linux** the same holds for payloads (uncompressed bytes) of managed importers and of native decoders whose arithmetic is integer (stb for PNG and TGA, SDL_mixer's WAV and FLAC paths), and therefore for packs cooked with `--compression none`. It is expected but not yet shown for three native paths, and the job decides: Slang (ADR-0012 already requires the first Linux re-cook PR to show Windows and Linux SPIR-V byte-identical), FreeType's rasterisation, and the floating-point Vorbis and MP3 decoders when they cook clips (ADR-0017's prototype compares decoded checksums across OSes, #279). Compressed bytes depend on the BCL's Deflate and Brotli encoders, which are native code inside the runtime; the asset database note lists their cross-OS equality as unverified, and the reader doesn't depend on it. The cooker pins their numeric settings (section 4) and the job checks them rather than assuming them.

**How CI shows it.** A `cook-determinism` workflow job (its issue in section 9) runs on Linux and Windows in the same workflow run, so both use the SDK and runtime `global.json` selects (each prints `dotnet --version`, and the comparison fails if they differ). It cooks a committed fixture project, `tests/fixtures/assets`, that contains every importer's fixtures, with `--locked`. On Linux it cooks twice, cold with `--jobs 1` and warm with `--jobs 8` from another directory, and compares bytes. Each OS uploads its manifest and pack; a final job compares them entry by entry and fails on any difference. Shader fixtures join the job with the shader payload (P34), and its Windows leg then restores the Slang native package: the Windows cook ADR-0012 asks for when it requires cross-OS SPIR-V to be shown equal. The job runs whenever a PR changes `tools/`, the fixture project or the assets reader (a path set added to `.github/scripts/ci-tier.sh` with its self-test cases), and nightly. Like the other required checks, a failure blocks the PR.

**If the OSes disagree,** the job prints each differing entry with its kind, its source and both hashes, and says whether the payload or only the stored (compressed) bytes differ. A payload difference is a bug in an importer or a native decoder that isn't portable: it is fixed at its source, never tolerated by excluding the entry. If a native decoder can't be made portable (a float decoder, say), its importer issue stops with `needs-decision`, offering to cook those payloads on one OS only or to ship them encoded and decode at load time. A difference only in stored bytes means the BCL's encoders aren't portable; the job stays red and the maintainer chooses between cooking release packs on one OS, storing them uncompressed, and an in-house encoder. The check itself is never loosened.

## 6. Security

Sources are untrusted input: a mod, a downloaded asset pack or a pull request can carry a crafted file. Every parser enforces fixed limits before it allocates, computes sizes in 64-bit or checked arithmetic, decompresses into a buffer of exactly the declared size and fails on more or fewer bytes (as the pack reader does), recurses only with a depth counter, and reports a limit as `InvalidData` naming the field and the limit. Limits are constants of each parser, not options, each tested on both sides (section 8). The generic per-import limits are `ImportLimits` (section 2). Reads per import are bounded by `ImportLimits.MaxReadFiles`, 16,384 context reads by default: the largest valid input fits, an atlas of 4,096 sprites making two reads per member (the image and its sidecar) plus a listing per pattern, and a Tiled map at its 256 tilesets making three per external tileset (the tileset, its image and the image's sidecar).

| Parser | Limits |
|--------|--------|
| `.meta` | 1 MiB; depth 32; 1,024 assets; strings 1,024 bytes |
| PNG, TGA (header check, then stb) | the source 256 MiB; width and height 1-16,384 (the texture payload's range); width x height at most 67,108,864 texels (256 MiB of RGBA); PNG signature and `IHDR` first; TGA fields as section 3 |
| Atlas definitions | 64 KiB; 4,096 `sprites` entries and 4,096 members, each counted separately (so at most 4,096 listings plus 8,192 context reads, inside the 16,384 reads of `MaxReadFiles`); 64 pages; every page within `maxPageSize` |
| Aseprite | 256 MiB; header size equals the file length; canvas 1-8,192 per side; 4,096 frames; 256 layers, group nesting 16; 65,536 chunks per frame; cel sizes within 16,384 and inside 2x the canvas; zlib output exactly width x height x bytes per pixel; 256 palette entries; 1,024 tags and slices; strings 1,024 bytes; composed frames together at most 256 MiB |
| Audio (Ogg reader, then SDL_mixer) | 512 MiB per source; 1-2 channels; 8,000-192,000 Hz; 30 minutes; a clip at most 2^32-1 frames and 1 GiB of samples (the clip payload's limits); a stream's encoded bytes 1 byte to 128 MiB (the stream payload's limit); Ogg pages within the format's 65,307 bytes with valid capture patterns and checksums; Vorbis header packets (the comment header included) 1 MiB; 65,536 comments |
| Fonts (then FreeType) | 64 MiB; 16 sizes of 4-512 px; 65,536 glyphs per size; 16 pages of at most 4,096 px |
| Shaders (then Slang) | 4 MiB per file; 256 imported files, 64 MiB in total; 16 entry points; 256 bindings; SPIR-V 16 MiB; strings 1,024 bytes |
| Tiled JSON and XML | 64 MiB per file; depth 64; map 1-16,384 tiles per side and 16,777,216 cells per layer; 1,024 layers, group nesting 16; 256 tilesets; 1,048,576 objects, 4,096 points per polygon; 256 properties per object; strings 64 KiB; tile data decoded to exactly width x height x 4 bytes. XML: `DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersInDocument` 64 Mi, no entity expansion |
| LDtk | 64 MiB per file; 256 external level files; 4,096 levels; 256 layer instances per level; 16,777,216 cells per layer; 1,048,576 entities; depth 64 |
| Input maps | the input note's 1 MiB and its rules |

All JSON is read with `Utf8JsonReader` or `JsonDocument` with `MaxDepth` set, comments and trailing commas rejected. Native decoders (stb, SDL_mixer, FreeType, Slang) only receive input that passed the managed checks above; their own robustness is upstream's, and a crash in one found by fuzzing goes to the BRUTAL issue draft, not to a workaround here.

**Fuzz targets** (SharpFuzz, nightly, 30 minutes per target, docs/05's fuzz tier, `docs/05-testing-strategy.md:19`): `AssetMeta.Read`; the image header check plus decode; the atlas definition reader; the Aseprite parser and compositor; Tiled JSON; Tiled XML; LDtk; the Ogg and Vorbis header reader; the audio importer end to end. Each target runs the whole importer over an in-memory file system, so native code is exercised too (SharpFuzz instruments managed code only, so coverage guidance stops at the native boundary). The corpus is seeded from the fixtures of section 8; every crash becomes a regression row in the importer's tests.

## 7. Packaging

- **The dotnet tool.** `BrutalEngine.Cook` is packed as a .NET tool (`PackAsTool`, `ToolCommandName` `brutal-cook`) in 0.3.0, carrying Importers, Importers.Shaders and their natives, as ADR-0012 defers to M2. Its package size (the Slang native alone is about 99 MB, `docs/02-tech-stack.md:33`) is why it ships as RID-specific tool packages for `win-x64` and `linux-x64`, the publishing note's answer ([answers to this note](publishing.md#answers-to-the-asset-pipeline-note), item 2).
- **The importer libraries.** `BrutalEngine.Importers` and `BrutalEngine.Importers.Shaders` are packed as ordinary libraries in 0.3.0, with `PublicAPI.Unshipped.txt` and XML docs like every engine library. Tools are unpackable, with internal code and no tracked public API (`tools/Directory.Build.props:7-11`), and missing XML docs don't warn there (`tools/Directory.Build.props:18`), so the two library projects turn the library rules back on in their own csproj files: required XML docs and the public API analyzers, as `src/` libraries have them. They are also the exception to that file's "never inside a game" (`tools/Directory.Build.props:5-6`), since a game's Debug build runs them; P1 updates its comment to say so. `BrutalEngine.Cook` is an executable with no public API and keeps the tools' settings, as the cook tool note says.
- **The ship gate today.** Nothing under `tools/` can pack: tools set `IsPackable` false and no `BrutalEngineMilestone` (`tools/Directory.Build.props:7-11`), on top of the root `Directory.Build.props`, which makes every project unpackable unless `src/Directory.Build.props` says otherwise (`Directory.Build.props:32-33`). CI's Pack step packs `BrutalEngine.slnx` (`.github/workflows/ci.yml:209`), and `check-packages.sh`, which expects only `src/*/*.csproj` (`.github/scripts/check-packages.sh:70`), fails on any package it doesn't expect (`.github/scripts/check-packages.sh:109`). So a tool project that set `IsPackable` early would fail CI. The architecture tests' ship-gate rule reads `src/` only (`tests/BrutalEngine.Architecture.Tests/Repository.cs:48-50`).
- **The gate for 0.3.0** must cover the three tool projects the way it covers libraries: each declares `BrutalEngineMilestone` 2; `IsPackable` is derived from it as `src/Directory.Build.targets` does; and `ShipGateRule` and `check-packages.sh` include the packable `tools/*/*.csproj`, and CI packs `BrutalEngine.Tools.slnx` too. Tools read `BrutalEngineReleaseMilestone` (today set only in `src/Directory.Build.props:30`, to 2) from that file through `tools/Directory.Build.props`, the publishing note's answer ([answers to this note](publishing.md#answers-to-the-asset-pipeline-note), item 1). The packaging issue is blocked by that note.
- **Debug-only reference.** A game references the importers in its Debug configuration only and creates the importer in `#if DEBUG` code, so a Release build neither compiles against nor ships it:

```xml
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
  <PackageReference Include="BrutalEngine.Importers" />
  <!-- Optional: in-process shader import and hot reload; brings the Slang native package. -->
  <PackageReference Include="BrutalEngine.Importers.Shaders" />
  <!-- Optional: the game's own importers, from its Editor/ project. -->
  <ProjectReference Include="..\Editor\MyGame.Editor.csproj" />
</ItemGroup>
```

The Release check is the asset database note's ([section 7](assets.md#7-development-mode)): the M2 sample game's Release publish must contain no importer assembly.

### Handing the importer to the host

The Runtime installs the asset database by default and, in development builds, takes the importer from the game ([Default wiring](assets.md#default-wiring), point 3); the Runtime never references Importers. The importer needs the host's `Logger` and the assets folder the host mounts as `res://`, which exist only once the host starts, so the game hands the host a factory, not an importer. The runtime note's revision names the member; this is what it must be: an `EngineOptions` property of type `Func<Logger, string, IAssetImporter?>?` (for example `AssetImporterFactory`), null by default, which step 90 calls with the host's logger and the absolute assets folder before it creates the database; a null result means no development mode; the host disposes what it returned after the database, if it is `IDisposable`. A game sets it from Debug-only code:

```csharp
#if DEBUG
static IAssetImporter? CreateImporter(Logger logger, string assetsDirectory) =>
    DevelopmentImporter.Create(logger, assetsDirectory, static registry => registry.Add(new HexMapImporter()));
#endif
```

and `options with { AssetImporterFactory = CreateImporter }` inside the same `#if DEBUG`; a `GameProject` game does this in its game type's `IConfigureEngine.Configure` hook ([publishing note, section 9](publishing.md#9-the-template)), so `Program.cs` stays one line. Without the shader package, a shader sidecar's import fails with `Unsupported` ("importer 'shader' isn't registered"), and the game uses cooked shaders from a pack. A game that drives the engine without `GameHost`, or wraps the database in its own module ([Default wiring](assets.md#default-wiring)), calls `DevelopmentImporter.Create` itself and disposes the result after the database. The editor creates its own (section 2, user importers).

### Packs the publish step writes

`dotnet publish` of a game runs the cooker through Runtime's MSBuild targets (`docs/06-ci-cd-and-release.md:150`, `:164`): `brutal-cook assets <project>/Assets -o <publish dir>/game.bepack` (the folder is `$(BrutalEngineAssetsDirectory)`, default `Assets/`) with the project's `Editor/` assembly as `--importers` when it has one, and the cache in the project's intermediate directory (`obj/<configuration>/brutal-cook/`), so a second publish is incremental. A CI publish sets `BrutalEngineCookLocked=true`, which adds `--locked`. In M2 a game ships one pack, `game.bepack`, in the application directory, which is `res://` in release builds ([the platform note](platform.md#5-virtual-file-system)); the host opens `res://game.bepack` when it exists and mounts it into the database (Default wiring, point 4). Several packs (per level, downloadable content) are deferred, and the publish targets run the tool with `dotnet tool exec BrutalEngine.Cook@<version> --yes`, not a local tool manifest ([the publishing note's answers](publishing.md#answers-to-the-asset-pipeline-note), items 3 and 4).

## 8. Testing

All in CI: `tests/BrutalEngine.Importers.Tests` in `BrutalEngine.slnx`, on Windows and Linux; `tests/BrutalEngine.Importers.Shaders.Tests` and `tests/BrutalEngine.Cook.Tests` in `BrutalEngine.Tools.slnx`, in the `cook` job that restores Slang. They run over `InMemoryFileSystem` (`src/BrutalEngine.Platform/PublicAPI.Unshipped.txt:602`) unless a test needs real files.

- **Fixtures.** Committed source files under `tests/fixtures/assets/` (the cook fixture project) and each test project's `Fixtures/`. Each directory has a `LICENSES.md` listing every file, its author and licence; fixtures are made for the tests (CC0 or MIT, by the contributor) or taken from sources whose licence allows redistribution, never from games. Binary fixtures are small (under 64 KiB each) and include hand-made edge cases: every PNG colour type and bit depth, every TGA image type, each Aseprite colour depth and cel type, Tiled maps in every encoding and compression, LDtk with external levels.
- **Unit tests per importer** for every rule of sections 1-3 and every limit of section 6, a row on each side of each limit, with expected values written from outside the code under test: hand-computed texels (premultiplication rounding at 0, 127, 128 and 255), packer layouts worked by hand for small sets, Aseprite composition of two layers at known opacities, tile ids with every flip bit.
- **Golden outputs.** Each fixture's cooked payload is committed beside it (`<fixture>.golden.bin` for this note's formats, and for owners' formats once their notes land). A golden test fails when output bytes change; the fix is to raise the importer's `Version` and regenerate the goldens in the same commit, which the review checks. Golden files are produced by the importer, so they guard against change, not correctness; correctness comes from the unit tests above and a reference reader in the tests for `SHDR`, written from section 3's table.
- **Packer properties** (CsCheck): random sprite sets never overlap, keep padding, stay within pages, and give the same layout for every input order.
- **`.meta` round trips:** `Read` then `ToJson` gives canonical bytes; random valid sidecars round-trip; every rule's rejection; settings migration from version 1 when an importer reaches version 2.
- **Creating and moving sidecars:** `CreateMeta` over an `InMemoryFileSystem` mounted read-only at `res://` and passed writable as `MetaFiles`: the written bytes equal `CreateNew`'s canonical form; a created sidecar's `{}` settings come back from every built-in importer's `NormalizeSettings` byte for byte, and a cook with `--locked` right after creation reports nothing; an existing sidecar is read, not replaced; `MetaFiles` null or read-only, an unclaimed file and a shader source each give their `Unsupported`; a failed write returns the file system's error and writes nothing. Moved sources: one candidate with the same hash moves the sidecar byte for byte and deletes the orphan (`BEC1013`); an edited file, two candidates with the same hash, an unknown hash and another importer's orphan each create no match; the cooker with an unmatched orphan creates nothing and fails; `--locked` reports a match as an error and writes nothing.
- **Settings schemas:** `ImporterRegistry.Add` rejects each bad schema rule; `ImporterSettings.Validate` rejects an unknown property, each wrong type, each bound (minimum, maximum, power of two, choices, list counts) on both sides and a missing required setting, naming the setting; every built-in importer's defaults pass its own schema (one row per importer).
- **User importers:** a test assembly with two `ImporterProviderAttribute`s loaded by `--importers` adds both providers' importers; a provider type that doesn't implement `IImporterProvider`, an assembly that doesn't exist and a clash with a built-in id each give their exit code and diagnostic; the cache misses after the importer's assembly changes and hits after an identical rebuild (the `ModuleVersionId` key); a released registry's assembly context unloads (a weak reference to it is collected).
- **Diagnostics per asset:** `TryGetDiagnostics` returns the last import's warnings and error with positions, replaced by the next import of the same sidecar and false for a sidecar never imported.
- **Shader parity:** the engine's committed built-in shader sources imported through `SlangShaderImporter` give, per entry point, the bytes of the committed `.spv` the `cook` job checks.
- **Determinism tests:** the fixture project cooked with `--jobs 1` and `--jobs 8`, cold and warm cache and `--no-cache`, from two directories, gives identical bytes; a test importer that reads files in a shuffled order still gives sorted outputs; plus the cross-OS job of section 5.
- **Cache tests:** each key input changed alone causes exactly that source's re-import (counted through a test importer), an unchanged rewrite (same bytes) doesn't, a corrupt entry is a miss, a second process on a locked cache exits 8.
- **Command tests:** every option and exit code (0, 3, 4, 5, 6, 7, 8, 9 and 64, and 1 never), and the precedence list with two failures at once for each adjacent pair (7 and 6 among them); the JSON diagnostics against hand-written expected lines; `--locked` with a missing, outdated, orphan or moved sidecar; a failed cook leaving the old pack untouched.
- **Recorded listings and absent reads:** an atlas with `hero/*.png`: adding a file the glob matches, deleting a member and renaming one each re-import the atlas, from a warm cache in the cooker and through the `readPaths` of `IAssetImporter.Import` in development (over `InMemoryFileSystem` with `RescanSources`), while adding a file in another directory re-imports nothing (a non-matching file inside `hero/` changes the listing and re-runs the import, with byte-identical outputs); a map whose tileset image has no sidecar records that sidecar as absent, and creating it re-imports the map; `Reads` holds each kind with its length and hash, and `ImportReads.Matches` answers each kind's change and no-change case.
- **Atlas members:** a member's sidecar from `CreateMeta` and from the cooker are equal apart from the id; the cooker cooks no standalone texture for a member (the pack's entries counted); `ReadMeta` of a member's sidecar returns nothing and `Load` by its id is `NotFound` in both modes; the atlas output's region carries the member's id; a member a definition stops matching becomes a standalone texture with the same id; an image in two atlases is `BEC2102`; a member with no sidecar yet fails with `BEC2103` until a creator writes one.
- **Audio:** each `mode` and `sampleFormat` and the `loopStart` bounds; a long WAV in `auto` cooks to a clip with `BEC2302`, with `stream` fails with `BEC2301`; an Ogg source over 128 MiB can't stream; an Ogg Vorbis file with each loop tag (`LOOPSTART`, `LOOPLENGTH`, `LOOPEND`, `LOOPCOUNT`), in upper and lower case, fails with `BEC2304` in both modes before a decoder opens, and one with other comments cooks; the `Int16` conversion at -1, -0.5, 0, 0.5 and 1, beyond both ends, at the halfway points either side of zero (ties to even), and NaN and both infinities; the written `ACLP` and `ASTM` checked against the audio note's tables by a reference reader in the tests.
- **Loops in sources:** each of these cooks to exactly the source's frame count, as a clip, with every sample equal to a decode of the unlooped file: a FLAC whose Vorbis comments carry `LOOPSTART` and `LOOPLENGTH`; a WAV with a forward `smpl` loop of play count 0 (infinite) and one of play count 2. An Ogg Vorbis file tagged `LOOP_START`, `loop-end`, `Loop-Length` or `LOOPCOUNT` fails with `BEC2304` naming the tag as written, and one with a `LOOPY` or `LOOP_` comment, which SDL_mixer doesn't read as a loop tag, cooks.
- **Cook-to-load round trips** (ADR-0005), in `tests/BrutalEngine.Integration.Tests`: cook the fixture project, open the pack with `AssetPack.Open` and mount it in an `AssetDatabase`, load every asset through its loader, and compare with a development-mode database using `SourceAssetImporter` over the same sources, byte for byte, as the asset database note's [section 12](assets.md#12-testing) asks.
- **Fuzz targets** of section 6, nightly.
- **Mutation self-checks**, for example: iterate a dictionary when ordering pack entries; skip re-hashing a recorded read on a cache hit; drop the colour-map check of the TGA header; accept a zlib cel longer than its size; premultiply with truncation instead of rounding.

## 9. Issue split

Sized from measured files on `main`, so every row can be recounted:

- `src/BrutalEngine.Platform/Vfs/VfsPath.cs` plus `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` are 495 source lines for 15 `PublicAPI` lines with 801 test lines (`tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs`, `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs`): a public parser, about 33 lines per API line (495/15), tests 1.6x (801/495).
- `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs` is 291 lines for 13 API lines with 952 test lines (`tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs`, `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemModelTests.cs`, `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemConcurrencyTests.cs`): a thread-safe service, about 22.4 lines per API line (291/13), tests 3.3x (952/291).
- `src/BrutalEngine.World/Entity.cs` is 105 lines for 15 API lines with 135 test lines (`tests/BrutalEngine.World.Tests/EntityTests.cs`): a value type, about 7 lines per member (105/15), tests 1.3x (135/105). A positional record struct of three fields is 8 API lines (`VfsEntry`, `src/BrutalEngine.Platform/PublicAPI.Unshipped.txt:613-620`).
- `src/BrutalEngine.Graphics/Validation/CopyValidator.cs` is internal and fully documented: 565 lines for 29 checks, each throwing with a message that names the field, the value and the bound, with 921 test lines (`tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs`, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs`, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs`): internal rule checking, about 19.5 lines per checked rule (565/29), tests 1.6x (921/565).

Public types are counted with the first three units, and their API lines are listed. Internal code (every built-in importer, the shader payload writer and the whole cook tool, none of which has API lines, section 7) is counted with the fourth: one rule per check or limit that sections 1-6 give it, plus the named fixed parts (a reader or writer, an importer class of about 40 lines), with tests at 1.6x, or 3.3x for concurrent code. Fixture and golden files are binary or generated and not counted. The Importers rows share one `PublicAPI.Unshipped.txt` and the `CreateDefault` list (one line per importer), so they run in order unless the column says otherwise. Every row is blocked by this note. Assets issues are named by what they add, because that note's own split may still be renumbered.

| Issue | Scope | Blocked by | Arithmetic: src + tests + API | Est. |
|-------|-------|------------|-------------------------------|-----:|
| P1 feat(importers): add the Importers project and the `.meta` model | Project, test project, solution and Architecture.Tests lines; `AssetMeta`'s properties, `AssetMetaEntry`, the JSON context; reading limits (size, depth, byte-order mark) and the format version | the Assets issue that adds `AssetId` and `AssetKind` | src scaffolding 40 + 5 members x 7 (35) + entry 33 + context 40 + 5 rules x 19.5 (98) = 246; tests (68 x 1.3) + (138 x 1.6) = 309; API 26 | ~581 |
| P2 feat(importers): check `.meta` properties and add diagnostics | Section 1's `importer`, `settingsVersion`, `settings`, `compression` and string rules; `ImportDiagnostic`, `DiagnosticSeverity` | P1 | src 6 rules x 19.5 (117) + diagnostic 62 + severity 22 = 201; tests (117 x 1.6) + (84 x 1.3) = 296; API 25 | ~522 |
| P3 feat(importers): check `.meta` asset entries | Section 1's `assets` rules: count, main entry first, ordinal names, name pattern, unique names and ids, id text, kind codes | P2 | src 8 rules x 19.5 (156) = 156; tests x 1.6 = 250 | ~406 |
| P4 feat(importers): write canonical `.meta` files | `ToJson`, `CreateNew`, `WithAssets` and its checks, `WithSettings`, `AssetCompression`; the canonical form's rules | P3 | src 4 members x 22.4 (90) + 5 rules x 19.5 (98) + enum 26 = 214; tests (90 x 1.6) + (98 x 1.6) + (26 x 1.3) = 335; API 10 | ~559 |
| P5 feat(importers): add the importer contract | `IImporter`, `ImporterInfo`, `ImportOutput`, `ImportLimits` | P4 | src interface 70 + info 40 + output 40 + limits 47 = 197; tests (157 x 1.3) = 204; API 56 | ~457 |
| P6 feat(importers): add the importer registry | `ImporterRegistry` with every lookup rule and `Freeze` (frozen, so tested as a parser, not a concurrent service) | P5 | src 9 public members x 22.4 (202) = 202; tests x 1.6 = 323; API 9 | ~534 |
| P7 feat(importers): add the import context's reads | `ImportContext`'s properties, `ReadSource`, `ReadFile`, `ResolveAsset`, `ListDirectory`: `res://` only, the read limits, recorded hashes, absent reads, sorted and hashed listings, `ImportReadKind`, `ImportReads.Matches` | P6 | src 6 members x 7 (42) + 9 rules x 19.5 (176) = 218; tests (42 x 1.3) + (176 x 1.6) = 336; API 15 | ~569 |
| P8 feat(importers): add the import context's outputs | `GetOutputId` with `AllowNewOutputs` and `BEC1011`, `AddOutput`'s checks, the output limits, `Report` | P7 | src 6 rules x 19.5 (117) = 117; tests x 1.6 = 187; API 3 | ~307 |
| P9 feat(importers): run one import for the cooker and the runtime | `SourceImport.Run`'s pipeline (sidecar, importer lookup, settings, context), `SourceImportRequest`, `SourceImportResult`, `ImportRead` with its kind | P8 | src records 142 + 5 rules x 19.5 (98) = 240; tests (142 x 1.3) + (98 x 1.6) = 341; API 50 | ~631 |
| P10 feat(importers): check import outputs and failures | `Run`'s output rules, failure handling (kept diagnostics and reads, the synthesised error diagnostic, `BEC0002`) | P9 | src 10 rules x 19.5 (195) = 195; tests x 1.6 = 312 | ~507 |
| P11 feat(importers): implement the asset database's import seam | `SourceAssetImporter`, its options, `ReadMeta`, `Import` | P10; the Assets issue that adds the seam types | src service 100 + options 40 = 140; tests (100 x 3.3) + (40 x 1.3) = 382; API 19 | ~541 |
| P12 feat(importers): reuse multi-output imports in development mode | The memo: its key, re-hashing, the byte bound, least-recently-used eviction, the per-source lock | P11 | src 5 rules x 19.5 (98) = 98; tests x 3.3 = 323 | ~421 |
| P13 feat(importers): check PNG and TGA headers | Section 3's header checks and section 6's image limits; fixtures | P10 | src 12 rules x 19.5 (234) = 234; tests x 1.6 = 374 | ~608 |
| P14 feat(importers): import PNG and TGA images | stb decoding and its checks, premultiplication, the texture payload writer, the importer; goldens | P13 | src 3 rules x 19.5 (59) + premultiply 30 + payload writer 60 + importer 40 = 189; tests x 1.6 = 302 | ~491 |
| P15 feat(importers): import input maps | The `input-map` importer | P10; the input note's `FromJson`/`ToJson` on `main` | src 3 rules x 19.5 (59) + importer 40 = 99; tests x 1.6 = 158 | ~257 |
| P16 feat(importers): add the atlas packer | MaxRects placement: the sort keys, best-short-side scoring, the tie-breaks, free-rectangle splitting and pruning; the property tests | P10 | src 8 rules x 19.5 (156) + free list 60 = 216; tests x 1.6 = 346 | ~562 |
| P17 feat(importers): add atlas pages, trimming and extrusion | New pages, `BEC2101`, trimming, extrusion, padding, page shrinking, the packer settings | P16 | src 9 rules x 19.5 (176) = 176; tests x 1.6 = 282 | ~458 |
| P18 feat(importers): read atlas definitions | `.atlas.json`: size, version, member paths and globbing through `ListDirectory`, ordinal order, the sprite limit, `AtlasMembership.Compute`, an image in two atlases (`BEC2102`), members without a sidecar (`BEC2103`) | P10 | src 12 rules x 19.5 (234) = 234; tests x 1.6 = 374 | ~608 |
| P19 feat(importers): import sprite atlases | Pages as `TXTR` outputs, the page limit, the atlas output, the importer | P14, P17, P18; the 2D renderer note merged | src 3 rules x 19.5 (59) + atlas output 60 + importer 40 = 159; tests x 1.6 = 254 | ~413 |
| P20 feat(importers): parse Aseprite headers and frames | The header (file size, magic, canvas, colour depth, frame count) and frame framing (magic, chunk count, duration) | P10 | src 9 rules x 19.5 (176) + reader 40 = 216; tests x 1.6 = 346 | ~562 |
| P21 feat(importers): parse Aseprite chunks, layers and palettes | Chunk framing and skipping, layer chunks with their `Unsupported` cases, group nesting, palettes | P20 | src 12 rules x 19.5 (234) = 234; tests x 1.6 = 374 | ~608 |
| P22 feat(importers): parse Aseprite cels | Raw, linked and zlib cels, their bounds and exact sizes | P21 | src 7 rules x 19.5 (137) = 137; tests x 1.6 = 219 | ~356 |
| P23 feat(importers): parse Aseprite tags and slices | Tags (range, direction, repeat), slices (keys per frame, nine-slice centre, pivot), their limits | P22 | src 8 rules x 19.5 (156) = 156; tests x 1.6 = 250 | ~406 |
| P24 feat(importers): import Aseprite sprites | Composition, `ignoreLayers`, the composed-size limit, packing, the atlas output, the importer | P17, P23; the 2D renderer note merged | src 6 rules x 19.5 (117) + atlas output 80 + importer 40 = 237; tests x 1.6 = 379 | ~616 |
| P25 feat(importers): decode audio with SDL_mixer | The decoder calls with every status checked, the ignore-loops properties set, the format checks, the size and duration limits | P10 | src 9 rules x 19.5 (176) + wrapper 40 = 216; tests x 1.6 = 346 | ~562 |
| P26 feat(importers): cook audio clips | `mode`, `sampleFormat`, `loopStart`, the audio note's threshold and long-source rule, `BEC2301`-`BEC2303`, the float-to-`Int16` conversion, the clip limits, the `ACLP` output, the importer | P25; the audio note merged | src 9 rules x 19.5 (176) + clip output 40 + importer 40 = 256; tests x 1.6 = 410 | ~666 |
| P27 feat(importers): cook streamed music | The Ogg page and Vorbis header reader with its checks, the loop-tag refusal (`BEC2304`), the full-decode frame count, the 128 MiB stream limit, the `ASTM` header and output | P26 | src 9 rules x 19.5 (176) + page CRC 30 = 206; tests x 1.6 = 330 | ~536 |
| P28 feat(importers): check font settings and limits | Section 3's font settings (with `mono` and the 2-32 spread) and section 6's font limits, collections `Unsupported` | P17; the text note merged | src 9 rules x 19.5 (176) = 176; tests x 1.6 = 282 | ~458 |
| P29 feat(importers): bake fonts | Mapping the settings onto `FontBakeOptions` (mode-only settings, page size), calling `FontBaker.Bake`, `BEC2401` and `BEC2402`, the `FONT` output, the importer | P28; the text note's `FontBaker` on `main` | src 5 rules x 19.5 (98) + importer 40 = 138; tests x 1.6 = 221 | ~359 |
| P30 feat(importers): add the shader importer project and compile Slang | `tools/BrutalEngine.Importers.Shaders` and tests in `BrutalEngine.Tools.slnx`, the two layer edges, `SlangShaderImporterOptions`, the compile request configured as M1's shader verb, the source string, the search directory, debug information off, every status checked, the parity test against the committed built-in `.spv` files | P10 | src project 40 + 8 rules x 19.5 (156) = 196; tests x 1.6 = 314 | ~510 |
| P31 feat(importers): hash shader imports and report Slang diagnostics | Imported files re-read through `ReadFile`, `BEC2502`, the file limits, `BEC2501` positions | P30 | src 6 rules x 19.5 (117) = 117; tests x 1.6 = 187 | ~304 |
| P32 feat(importers): reflect shader bindings and push constants | Section 3's parameter walk, the `BindingType` mapping, `BEC2503`, push-constant sizes and stages, the binding limit | P31 | src 12 rules x 19.5 (234) = 234; tests x 1.6 = 374 | ~608 |
| P33 feat(importers): reflect shader entry points and vertex inputs | Entry points, stages and group sizes, the `VertexFormat` mapping, their limits | P32 | src 10 rules x 19.5 (195) = 195; tests x 1.6 = 312 | ~507 |
| P34 feat(importers): write the shader payload | `SHDR` writer (one code range per entry point), `SlangShaderImporter` and its options (18 API lines), the reference reader in the tests | P33 | src writer 120 + importer 60 = 180; tests x 1.6 = 288; API 18 | ~486 |
| P35 feat(importers): add the tilemap model and its output | The model both tilemap importers fill, the tilemap output, the `TMAP` writer's limit check (every header count against its range, then the payload's total against the default `MaxAssetBytes`, each `BEC2601` before anything is written: the tilemap note's payload limits) | P10; the tilemap note merged | src model 100 + output 60 + 2 rules x 19.5 (39) = 199; tests x 1.6 = 318 | ~517 |
| P36 feat(importers): decode tile data | CSV, base64, zlib and gzip with exact sizes, zstd `Unsupported`, flip bits, `BEC2601` | P35 | src 9 rules x 19.5 (176) + plumbing 30 = 206; tests x 1.6 = 330 | ~536 |
| P37 feat(importers): import Tiled JSON maps and tile layers | `.tmj`: version, orientation, map and layer limits, finite and infinite maps, depth and size limits; maps past the payload limits fail with P35's writer check (`BEC2601`) | P36 | src 9 rules x 19.5 (176) + reader 40 = 216; tests x 1.6 = 346 | ~562 |
| P38 feat(importers): import Tiled tilesets and group layers | Embedded and external (`.tsj`) tilesets, images through `ResolveAsset`, per-tile data, group flattening and nesting | P37 | src 10 rules x 19.5 (195) = 195; tests x 1.6 = 312 | ~507 |
| P39 feat(importers): import Tiled objects | The six object shapes, templates `Unsupported`, the object and point limits | P38 | src 9 rules x 19.5 (176) = 176; tests x 1.6 = 282 | ~458 |
| P40 feat(importers): import Tiled custom properties | The seven property types, files resolved to ids, object references, the property limit | P39 | src 10 rules x 19.5 (195) = 195; tests x 1.6 = 312 | ~507 |
| P41 feat(importers): import Tiled XML maps | `.tmx`: the XML hardening, map, layer and data elements onto the same model | P40 (same model, shared tests) | src 4 rules x 19.5 (78) + element readers 90 = 168; tests x 1.6 = 269 | ~437 |
| P42 feat(importers): import Tiled XML tilesets and objects | `.tsx`, object and property elements | P41 | src 2 rules x 19.5 (39) + element readers 90 = 129; tests x 1.6 = 206 | ~335 |
| P43 feat(importers): import LDtk projects and levels | `.ldtk`, `.ldtkl`, version and limits, level outputs by iid, the world output, tileset images; levels past the payload limits fail with P35's writer check (`BEC2601`) | P36 | src 9 rules x 19.5 (176) + outputs 60 = 236; tests x 1.6 = 378 | ~614 |
| P44 feat(importers): import LDtk layer instances | Tiles, IntGrid, AutoLayer and Entities layers, their limits | P43 | src 7 rules x 19.5 (137) = 137; tests x 1.6 = 219 | ~356 |
| P45 feat(importers): import LDtk entity fields | Typed fields, arrays, entity references | P44 | src 10 rules x 19.5 (195) = 195; tests x 1.6 = 312 | ~507 |
| P46 feat(importers): declare settings schemas and importer providers | `ImporterSetting`, `ImporterSettingType`, `ImporterInfo.Settings`, `IImporterProvider`, `ImporterProviderAttribute` | P10 | src record 10 members x 7 (70) + enum 26 + provider interface 30 + attribute 40 = 166; tests (166 x 1.3) = 216; API 47 | ~429 |
| P47 feat(importers): check settings against their schemas | `ImporterSettings.Validate`, the registry's schema checks, `BEC1008` in `Run`, every built-in importer's schema rows as each importer lands | P46 | src 9 rules x 19.5 (176) = 176; tests x 1.6 = 282; API 1 | ~459 |
| P48 feat(importers): create sidecars in development mode | `CreateMeta` and its rules, `MetaFiles`, `OwnsImporters` and `Dispose`, atlas members in `ReadMeta` and `CreateMeta` and recomputed membership | P12, P18, P47 | src 3 members x 22.4 (67) + 7 rules x 19.5 (137) = 204; tests (67 x 3.3) + (137 x 1.6) = 440; API 7 | ~651 |
| P49 feat(importers): keep diagnostics per asset and add the development importer helper | `TryGetDiagnostics`, `DevelopmentImporter.Create` | P48 | src 2 members x 22.4 (45) + 3 rules x 19.5 (59) = 104; tests (45 x 3.3) + (59 x 1.6) = 243; API 4 | ~351 |
| P50 feat(importers): match sources moved without their sidecar | The hash map of seen sources (separate from the memo), candidates, the move, `BEC1013`, the unmatched cases and their warning | P48 | src 7 rules x 19.5 (137) = 137; tests x 1.6 = 219 | ~356 |
| P51 feat(importers): import audio mixer setups | The `audio-mixer` importer and Importers' reference to Audio | P10; the audio note's AU9 (`FromJson`) on `main` | src 2 rules x 19.5 (39) + importer 40 = 79; tests x 1.6 = 126 | ~205 |
| K1 feat(cook): add the assets command line | Usage, the options and their checks, the exit codes, the exit-code precedence | P10 | src 7 rules x 19.5 (137) + 13 options x 5 (65) + exit codes 30 = 232; tests x 1.6 = 371 | ~603 |
| K2 feat(cook): print text and JSON diagnostics | Both forms, property order and omission, the summary, `--warnings-as-errors`, `--verbose` | K1 | src 7 rules x 19.5 (137) + writer 40 = 177; tests x 1.6 = 283 | ~460 |
| K3 feat(cook): scan sources and check sidecars | Mounting, the ordinal walk, orphans, duplicates, missing sidecars, `--locked` | K2 | src 8 rules x 19.5 (156) + walker 40 = 196; tests x 1.6 = 314 | ~510 |
| K4 feat(cook): create and update `.meta` files | Creation, atlas membership before step 2 and members' sidecars, new and removed outputs, atomic writes, the `meta` command with `--settings` | K3 | src 9 rules x 19.5 (176) = 176; tests x 1.6 = 282 | ~458 |
| K5 feat(cook): check asset dependencies | Unresolved ids, reference packs, cycles, ids in both | K4; the Assets issue that adds `AssetPack.Open` | src 6 rules x 19.5 (117) + graph 40 = 157; tests x 1.6 = 251 | ~408 |
| K6 feat(cook): import in parallel with ordered output | The worker pool, results by index, ordered diagnostics, cancellation, the memory bound | K5 | src 6 rules x 19.5 (117) + pool 40 = 157; tests x 3.3 = 518 | ~675 |
| K7 feat(cook): add the cache index | Keys, hits by content hash, entry files, unreadable entries, removal of unvisited sources | K6 | src 11 rules x 19.5 (215) = 215; tests x 1.6 = 344 | ~559 |
| K8 feat(cook): add the cache's payload store | Content-addressed payloads and compressed forms, atomic writes, the lock file, collection | K7 | src 6 rules x 19.5 (117) + store 40 = 157; tests x 3.3 = 518 | ~675 |
| K9 feat(cook): write packs | Section 4's pack writing, the atomic replace, the round trip through `AssetPack` | K6; the Assets issue that adds `ReadContent` | src 9 rules x 19.5 (176) + writer 60 = 236; tests x 1.6 = 378 | ~614 |
| K10 feat(cook): compress pack entries and write manifests | The codecs and their pinned settings, `auto`, stored kinds, the sidecar override, the manifest | K9 | src 7 rules x 19.5 (137) + manifest 40 = 177; tests x 1.6 = 283 | ~460 |
| K11 ci: check cooked packs are byte-identical on Windows and Linux | The fixture project, the `cook-determinism` job, its compare script and self-test, the `ci-tier.sh` paths and cases | K10, P14, P15 (the job grows as importers land) | scripts 80 + self-test 80 + workflow 40 + fixtures index 50 | ~250 |
| K12 test(cook): cook-to-load round trips | The integration tests of section 8 | K9, P11; the Assets issue that adds the database's loads | tests 300 + harness 50 | ~350 |
| K13 test(importers): fuzz the importers | Section 6's targets, the seeded corpus, the nightly job | P14, P24, P27, P42, P45 | 9 targets x 30 + job 40 | ~310 |
| K14 build(cook): pack the dotnet tool and the importer libraries | `PackAsTool`, the ship gate over `tools/` (section 7) | K10; the publishing note merged | sized from the publishing note | — |
| K15 feat(cook): load user importers | `--importers`, reading the attributes, creating providers, clashes (`BEC0003`), the `ModuleVersionId` cache key | K7, P46 | src 8 rules x 19.5 (156) + loader 40 = 196; tests x 1.6 = 314 | ~510 |
| K16 feat(cook): match moved sources from the cache | Candidates from cache entries, the move and orphan deletion, `--locked` reporting | K7, P50 | src 5 rules x 19.5 (98) = 98; tests x 1.6 = 157 | ~255 |

Rows land at about 250-675 lines. The rows under 400 (P8, P15, P22, P29, P31, P42, P44, P49, P50, P51, K11, K12, K13, K16) are halves of one type or format whose other half would push a single row over 650, or rows with their own blocker (P15, P29, P49, P50, P51, K11-K13, K16); the rows at 600-650 (P9, P13, P18, P21, P24, P32, P43, K1, K9) are the ones where a further split would cut one rule table in half; P26 (666) and P48 (651) keep one setting set or one seam member's rules together, and K6 and K8 (675) are concurrent code whose stress tests the 3.3x ratio counts, which a split would separate from the code they test. Altogether about 31,900 lines in 66 sized issues. Each issue's CHANGELOG entry goes under `## [Unreleased]`. Order: P1-P12, P18 and P46-P50 first (the seam, atlas membership and the sidecar writer unblock development mode), K1-K10, K15 and K16 next, importers as their owners' notes merge.

## Levels of control

What each level of control offers for the pipeline ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`):

- **Use.** Put source files in `Assets/`. The editor, the development runtime or the cooker creates each `.meta` with default settings (section 1), the development runtime imports and hot-reloads them, and `dotnet publish` cooks `game.bepack` (section 7). The built-in importers cover the M2 formats (section 3). Nothing to write, and no setting to know about.
- **Configure.** Per-asset import settings in the `.meta`, edited in the inspector from each importer's schema (section 2) or by hand; a per-asset `compression`; the command's options (jobs, cache, `--locked`, compression, reference packs, diagnostics format; section 4); `ImportLimits` for a game that imports in-process.
- **Extend.** These are level-3 extension points: public API under semver, documented with their contracts (thread-safety, the determinism rules, versions), and covered by section 8's tests.
  - **User importers:** `IImporter` with its `ImporterInfo` and settings schema, added through `ImporterRegistry.Add` or an `IImporterProvider` in a project's `Editor/` assembly or a tool assembly (section 2, user importers). A user importer may produce game-defined kinds, which a game loader (the asset database's `IAssetLoader<T>`) loads.
  - **The source-import seam:** `IAssetImporter`, implemented here by `SourceAssetImporter`; a host or the editor may wrap or replace it (section 2).
  - **Tools reading the pipeline's output:** the JSON diagnostics lines and the manifest (section 4) are stable formats for CI steps and editors.
- **Replace.** Skip the library: implement `IAssetImporter` for development mode, and write packs with any tool, since the pack format is specified byte for byte ([the asset database note, section 6](assets.md#6-the-pack-format)); or use no packs and read files through the VFS. `SourceImport.Run` and `ImporterRegistry` work without a host or a database, which is how section 8 tests them.

## Editor needs

What the editor needs from the pipeline ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2):

- **Import on change.** The asset database watches the assets folder and re-imports what changed, by content hash ([its section 7](assets.md#7-development-mode)); the importer's part is recording every file an import reads (the `readPaths` of `IAssetImporter.Import`, section 2), so an edited tileset or Slang module re-imports the maps and shaders that use it, and creating the sidecar of a new file at once (section 1), so a file dropped into `assets/` is an asset with an id before anyone references it.
- **Reimport.** Editing settings in the inspector rewrites the `.meta`, which the watcher sees, so the asset reimports with nothing more. A Reimport command and an importer that changed after the `Editor/` assembly reloaded (section 2, user importers) need the database to reimport assets whose files didn't change; the asset database note has no call for that yet (its re-checks compare file hashes), so this note asks it for one (a follow-up on that note). `RescanSources` doesn't do it, because it re-imports only what hashes as changed, so the editor's Reimport command waits for that call.
- **Import errors per asset.** The database raises `Imported` with the error for every published import ([Editor events](assets.md#editor-events)); `SourceAssetImporter.TryGetDiagnostics` gives that asset's diagnostics with file, line and column, warnings included, for the inspector and the Console. The cooker's JSON diagnostics carry the same codes, so Build and Run shows cook errors the same way.
- **Import settings in the inspector.** Each importer's schema (section 2) drives the fields, the ranges and the defaults, with no reflection, and `ImporterSettings.Validate` gives the same answer the import will.
- **Creating `.meta` files on import** and **keeping ids when files move:** the editor moves a source and its sidecar together; files moved outside it are matched back by content hash (section 1).
- **User importers and code reload:** importers from the project's `Editor/` assembly, rebuilt into a new registry on every reload ([ADR-0021](../adr/0021-reload-game-code.md)), so nothing holds the old assembly (section 2).

## Consistency with the ADRs

- **ADR-0005:** the cooker writes versioned packs; development builds and the editor import in-process through the same importer code (`SourceImport.Run` serves all of them); identity is a GUID in `.meta` sidecars; cooked output is deterministic and tested (section 5); cook-to-load round trips and fuzzing are tested (sections 6 and 8). It holds.
- **ADR-0012:** the shader verb is unchanged, and so is its compiler, which stays internal to the cook tool; the shader importer repeats its configuration and a test pins equal output with the committed SPIR-V (section 3). Built-in shaders keep committed SPIR-V and C# layouts until their own ADR. Slang stays out of the engine's build jobs because the shader importer has its own project in `BrutalEngine.Tools.slnx`. The packaging ADR-0012 defers to M2 is section 7. It holds.
- **ADR-0017:** used as decided: SDL_mixer as a decoder only, the one-shot decode it describes, `MIX_Init` first and no audio subsystem, as its prototype measured. The choices it gives the audio note (sample format, threshold, long sources that aren't Ogg Vorbis) and the `ACLP` and `ASTM` payloads are that note's (#686); section 3 applies them and adds only the float-to-`Int16` conversion order, which that note leaves open.
- **ADR-0011:** Importers takes `Microsoft.Extensions.ObjectPool` through Stb, as allowed for L6 tools. **ADR-0016:** milestone 2 work, CHANGELOG entries under `## [Unreleased]`, nothing packed until the gate covers tools (section 7).
- **ADR-0019 and ADR-0020:** the Levels of control and Editor needs sections above. **ADR-0021:** registries holding game types are rebuilt on every code reload (section 2). **ADR-0022:** scene and prefab importers come with M3's text scenes (section 3); `.meta` files are JSON, as it says. **ADR-0022 rule 5** (serialisers and the inspector's field metadata come from the source generator) is about C# fields of components and assets. Importer settings are JSON inside the `.meta` with no C# type for the generator to read, so their inspector metadata is the importer's settings schema (section 2): data built in code, with no reflection, which is what rule 5 protects. Rule 7 asks of `.meta` files only that they are JSON, which they are.
- **docs/03 3.13** lists importers "in the cooker"; here they are a library the cooker, the development runtime and the editor share, which is ADR-0005's consequence. Animations, localisation tables, scenes and prefabs are deferred (section 3). **docs/03 3.24** says the `Editor/` assembly is one "that only the editor loads" (`docs/03-architecture.md:274`); the cooker loads it too, for its importers only, as the maintainer's scope for this note asks (section 2), and docs/03 gets that wording in a follow-up.

Nothing here deviates from an ADR.

## Not verified

- The note is design only; nothing in it has run. BRUTAL APIs are cited from the BRUTAL source, not observed: in particular stb's format detection (the TGA colour-map argument of section 3) is from stb's documented signatures, and the Slang reflection calls follow what spike S4 used on Windows (`docs/spikes/README.md:145-153`).
- That the importer's compile (a source string, debug information off, a search path) gives the same SPIR-V as the shader verb's (a source file): the cook tool note observed that the source path doesn't reach the module, and the parity test of section 8 checks the rest.
- Slang's thread-safety on one global session isn't documented; the shader importer serialises its calls until a stress test shows otherwise (section 3).
- SDL_mixer's counted `MIX_Init` and its `closeio` rule are the audio note's reading of SDL_mixer's source (#686), not observed here; that note's own tests pin them.
- Cross-OS equality of Slang, FreeType, the float audio decoders' clips and the BCL's compressors (section 5): the determinism job decides.
- That a deterministic build's `ModuleVersionId` changes exactly when an importer assembly's code changes (the cache key for user importers, section 2) is the compiler's documented behaviour with `Deterministic` on, not observed here; K15's tests check it.
- The owners' payload layouts (atlases, fonts, tile data, audio clips) don't exist yet; their notes do that. The Text rasteriser and the Assets project are not on `main` yet; the rows that need them say so.
