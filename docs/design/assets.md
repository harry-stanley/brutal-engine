# Design: asset database (`BrutalEngine.Assets`)

## Purpose

`BrutalEngine.Assets` finds, loads, reference-counts, budgets and unloads a game's assets: by stable GUID, asynchronously by priority, with their dependencies, in load groups, from versioned packs in release builds and from source files with hot reload in development builds ([Architecture 3.13](../03-architecture.md#313-assets-brutalengineassets-tool-brutalenginecook), `docs/03-architecture.md:187-194`; [ADR-0005](../adr/0005-offline-asset-cooking.md); [roadmap M2](../09-roadmap.md#m2-2d-essentials-03), `docs/09-roadmap.md:91`). It is an L3 library (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:30`): it references Core, Platform, Graphics and Audio, all lower layers, and no L3 peer. No binding type appears in its public surface.

This note is the API sketch for the Assets code issues (section 13) and the contract the asset pipeline note (#283) implements. Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). It references, and doesn't redefine, the [platform note](platform.md) (the VFS), the [render interface note](graphics.md) (textures, uploads, device loss), the [runtime note](runtime.md) (modules, the frame loop) and the audio note (#281, written after this one), whose types it names but doesn't design.

- Decision (maintainer, 2026-11-27): **layering.** Assets owns asset identity, typed handles, the database (reference counts, asynchronous loads, groups, budgets, hot reload), the pack format and its reader, a runtime loader contract (cooked bytes to an object) and a source-import seam (a source file and its `.meta` to cooked bytes, called in development builds). Loaders for types that L2 modules own (GPU textures through Graphics, audio clips and streams through Audio) live in Assets. Rendering2D, Text and Input register their own loaders through new listed same-layer edges `Rendering2D -> Assets`, `Text -> Assets` and `Input -> Assets`; the first code PR that needs each edge adds it. Assets never references those peers. Tilemaps (L4) needs no edge.
- Decision (maintainer, 2026-11-27): **importers in development builds only.** `BrutalEngine.Importers` (an L6 tool, `tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:48`) implements the import seam. A game references it in its Debug configuration only, so Release output contains no importer code (section 7). Runtime modules never reference tools (`tests/BrutalEngine.Architecture.Tests/LayeringRule.cs:62`), and Assets doesn't: the game hands the database an importer object.
- Decision (maintainer, 2026-11-27): **host-agnostic.** The note names the start and stop order and the per-frame call (section 3), and the database never references Runtime. A database that fails to start is fatal. The decision had a game wrap the database in its own `EngineModule` while Runtime's reserved asset-database step 90 (`docs/design/runtime.md:154`, `:182`) was still unimplemented. Since the editor re-plan the roadmap's M2 has the Runtime install it by default (`docs/09-roadmap.md:95`; the clarification on #282, comment 7836277009), so step 90 is the default wiring, and the module is how a game replaces it (section 3, Default wiring).
- Decision (maintainer, 2026-11-27): **uncompressed textures in M2:** `Rgba8UnormSrgb`, and `R8Unorm` for glyph atlases (section 9). Compressed formats are a later, optional addition.

**The project (ADR-0016).** `src/BrutalEngine.Assets/BrutalEngine.Assets.csproj` declares exactly `<BrutalEngineMilestone>2</BrutalEngineMilestone>` and never sets `IsPackable` or `BrutalEngineReleaseMilestone` ([ADR-0016](../adr/0016-trunk-based-milestones.md), decision 3). Since the 0.2.0 release the release milestone is 2 (`src/Directory.Build.props:30`), so the ship gate packs Assets in 0.3.0, M2's release. Its CHANGELOG entries go under `## [Unreleased]`, the section for the milestone released next (decision 5). It takes no BRUTAL package and no new NuGet package: compression is the BCL's `System.IO.Compression` (Deflate and Brotli, `docs/02-tech-stack.md:71`), checksums are a CRC-32 of its own (section 6), file watching is the BCL's `FileSystemWatcher` (section 7). Nothing here needs a change in Platform or Graphics: asynchronous I/O runs on the database's own workers over the synchronous, thread-safe VFS (section 5).

## 1. Identity

```csharp
namespace BrutalEngine.Assets;

public readonly struct AssetId : IEquatable<AssetId>, IComparable<AssetId>, ISpanFormattable, IUtf8SpanFormattable
{
    public bool IsNone { get; }                                       // default(AssetId) is "no asset"
    public static AssetId NewId();                                    // a random (version 4) GUID
    public static AssetId Parse(string text);                         // FormatException, ArgumentNullException
    public static bool TryParse(ReadOnlySpan<char> text, out AssetId id);
    public static AssetId FromGuid(Guid guid);                        // Guid.Empty gives default
    public static AssetId ReadBytes(ReadOnlySpan<byte> source);       // 16 bytes, canonical order; ArgumentException if shorter
    public void WriteBytes(Span<byte> destination);                   // 16 bytes, canonical order
    public Guid ToGuid();
    public int CompareTo(AssetId other);
    public bool Equals(AssetId other);
    public override string ToString();                                // "0f8fad5b-d9cb-469f-a165-70867728950e", allocates
    public string ToString(string? format, IFormatProvider? provider); // IFormattable, public; provider ignored; allocates
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider);
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider);
    // plus ==, !=, <, <=, >, >= and GetHashCode
}
```

- **The value is a GUID** (128 bits), as ADR-0005 and docs/03 3.13 say. It is stored as two `ulong`s holding its **canonical bytes**: the 16 bytes in the order of the text form (RFC 9562 network order, what `Guid.TryWriteBytes(destination, bigEndian: true, out _)` writes). `WriteBytes`/`ReadBytes` use that order, packs store it (section 6), and `CompareTo` compares the bytes as unsigned values from the first, so the order of ids equals the ordinal order of their text forms. A second implementation can sort ids without knowing .NET's `Guid` memory layout, whose byte order (`Guid.ToByteArray()`: the first three groups little-endian) sorts differently.
- **Text form:** 36 characters, lower-case hexadecimal, hyphens after characters 8, 13, 18 and 23 (`Guid` format `D`). `Parse` accepts exactly that shape with either letter case; braces, whitespace, other `Guid` formats and the all-zero id are rejected (`TryParse` returns false, `Parse` throws `FormatException`). `ToString` and `TryFormat` always write lower case; `format` must be null (for `ToString(format, provider)`), empty or `"D"`, otherwise `FormatException`, and `provider` is ignored. `TryFormat` allocates nothing.
- **Generation:** `NewId` is `Guid.NewGuid()` (122 random bits from the OS generator). Random ids need no coordination, so two people adding assets on separate branches never collide, and they reveal nothing about when or where an asset was made. Ids are generated once, when a `.meta` file is created (the asset pipeline note, #283), and never change: renames and moves keep them.
- Immutable value, any thread, no allocation except `ToString` and `Parse`'s exception.

```csharp
public readonly struct AssetKind : IEquatable<AssetKind>
{
    public uint Value { get; }                       // the four ASCII bytes, little-endian
    public static AssetKind FromCode(string code);    // ArgumentException unless 4 characters of [A-Za-z0-9]
    public static bool TryFromCode(ReadOnlySpan<char> code, out AssetKind kind);
    public static AssetKind FromValue(uint value);    // ArgumentException unless each byte is [A-Za-z0-9]
    public bool IsDefault { get; }
    public bool Equals(AssetKind other);
    public override string ToString();               // the code, e.g. "TXTR"; allocates
    public static AssetKind Texture { get; }          // TXTR (section 9)
    public static AssetKind Bytes { get; }            // BLOB (section 4)
    public static AssetKind AudioClip { get; }        // ACLP (section 9)
    public static AssetKind AudioStream { get; }      // ASTM (section 9)
    // plus ==, != and GetHashCode
}
```

- **A kind is a four-character code**, stored as the little-endian `u32` of its ASCII bytes, so a hex dump of a pack shows it as text (`BLOB` is `42 4C 4F 42`, value `0x424F4C42`). The static properties compute their value on each read (no static field, per the static-state rule).
- **Who names kinds.** Engine kinds are four upper-case letters or digits. Assets declares the four above. Each module that registers a loader declares its own kind in its note; this note reserves `INPM` for Input's input maps and `FONT`, `ATLS` and `TMAP` for Text, Rendering2D and Tilemaps, so those notes need not coordinate. Game-defined kinds must contain at least one lower-case letter, so they can never collide with an engine kind.
- **References between assets** are always `AssetId`s. In cooked data they are the 16 canonical bytes. Every asset lists the ids it depends on in its pack entry (section 6) or in its import result (section 4), and the database loads those first (section 3). Inside its own payload, a kind stores ids wherever its format puts them; its loader resolves them through the load context (section 4).

### References from scenes and code

```csharp
public readonly struct AssetRef<T> : IEquatable<AssetRef<T>> where T : class
{
    public AssetRef(AssetId id);                   // default(AssetId) gives the none reference
    public AssetId Id { get; }
    public bool IsNone { get; }                    // default(AssetRef<T>) is none
    public bool Equals(AssetRef<T> other);
    public override string ToString();             // "AssetRef<TextureAsset>(0f8fad5b-...)", allocates
    // plus == and != and GetHashCode
}
```

- **The type of serialised asset fields.** A component or script field that refers to an asset is an `AssetRef<T>`, `T` being the loaded object's type as for handles (`AssetRef<TextureAsset>` for a sprite's texture). It holds only the id: 16 bytes and unmanaged, so components can hold it, and it means the same asset in every run, which a handle doesn't. Text scenes and prefabs store it as the id's text form, and a none reference as JSON `null`: the GUID, never a path ([ADR-0022](../adr/0022-text-scenes.md)). Their cooked form stores the 16 canonical bytes, all zero for none. The serialisers and the inspector's field metadata come from the generator in M3 (ADR-0022 decision 5), which recognises `BrutalEngine.Assets.AssetRef<T>` by metadata name, so World needs no reference to Assets. Equality is the id's; `T` is checked against the asset only when the reference resolves. Immutable value, any thread, no allocation except `ToString`.
- **Resolving.** A reference holds no reference count. A scene or prefab instance resolves its references when it loads: it loads each distinct non-none id through an `AssetGroup` it owns (section 3; the scene note, M3, says when the group is disposed), so the referenced assets live as long as the instance. Code then reads through a reference with `assets.TryGet(reference, out T? asset)` (section 3: an id lookup, no allocation, no reference taken), or keeps the handle the group's `Load` returned. References aren't pack dependencies of the scene (section 6), because one missing texture must not fail a level.
- **Unresolved references.** A reference is unresolved when its id isn't catalogued (the asset was deleted, or its sidecar is missing), or names a kind that has no loader or one whose loader doesn't produce `T` (`Load` fails with `NotFound`, `Unsupported` or `InvalidData` and takes no reference), or when its asset is `Failed`. Then `TryGet` returns false and nothing throws (only through a base type or an interface of the object, which `Load` refuses, does `TryGet` still find an asset that something else has loaded); the resolver logs a `Warning` naming the id (a scene names the entity and field too); and the reference keeps its id, so saving the scene again never loses it, and it resolves once the asset is back (section 7's catalogue events tell the editor when). What a missing texture looks like on screen is the drawing code's choice (the 2D renderer's note).
- **Code-only use: paths.** `assets.Load<TextureAsset>(VfsPath.Parse("res://sprites/player.png"))` finds the id by source path (section 3): in development from the sidecars, in release from the pack entries' paths (section 6). A path names one asset, the first its `.meta` declares, so the cooker writes each source file's path on that asset's entry (#283), and paths stay unique in a pack. Paths change when files move, so code that must survive renames uses ids or the generated constants below.
- **Code-only use: generated constants.** `BrutalEngine.Generators`, which ships in the World package (`docs/design/world.md:462`), gains a third generator beside the component and system generators (`tests/BrutalEngine.Generators.Tests/PackLayoutTests.cs:56` pins that list and changes with it). It runs when the compilation references `BrutalEngine.Assets`, and reads the game's `.meta` files as `AdditionalFiles`, which the Assets package's `buildTransitive` props add from `$(BrutalEngineAssetsDirectory)` (default `Assets/`), the one setting for the assets folder: the Assets package's `.meta` items, Runtime's input-map items and development `res://` root, and the cooker all read it ([project note, who owns what](project.md#who-owns-what)). For `Assets/sprites/player.png` it emits:

```csharp
internal static partial class GameAssets                       // in the project's root namespace
{
    public static partial class Sprites
    {
        public static AssetRef<TextureAsset> Player => new(AssetId.ReadBytes(
            [0x0f, 0x8f, 0xad, 0x5b, 0xd9, 0xcb, 0x46, 0x9f, 0xa1, 0x65, 0x70, 0x86, 0x77, 0x28, 0x95, 0x0e]));
    }
}
```

- **Names.** The class is `GameAssets` (the MSBuild property `BrutalEngineAssetsClass` renames it). Each directory under the assets folder is a nested class and each asset a property, named by turning the path segment into PascalCase: split at every character that isn't a letter or digit, upper-case each part's first letter, drop the extension; a name starting with a digit gets a leading `_`. Two members that come out with the same name in one class (`player.png` and `player.ase`) both get their extension appended (`PlayerPng`, `PlayerAse`). A name still shared after that (`Player.png` and `player.png`) is an error naming both paths, and neither is emitted. A sidecar that declares several assets becomes a nested class named after the file, with one property per asset named by its name in the sidecar (#283's schema names each). Properties compute their value on each read (no static field, the static-state rule), and `ReadBytes` over a collection expression of constants allocates nothing.
- **Types.** A property is `AssetRef<T>` when the generator knows the kind's loaded type: the engine's kinds (`TXTR` `TextureAsset`, `BLOB` `BytesAsset`, `ACLP` `AudioClip`, `ASTM` `AudioStreamAsset`, and the kinds the other notes declare, such as `INPM` `InputMap`, when the compilation can see the type). Other kinds, game-defined ones included, get a plain `AssetId`.
- **Diagnostics** ([Coding standards](../07-coding-standards.md#generator-diagnostics-brutalenginegenerators-ids-be2xxx), `docs/07-coding-standards.md:50`): an unreadable `.meta` is a warning and gets no constant; a remaining name clash is an error. The issue that adds the generator takes the next free `BE2xxx` ids.
- So code writes `assets.Load(GameAssets.Sprites.Player)`, a typo (`GameAssets.Sprites.Playr`) is a compile error, a renamed file renames its constant (a compile error where a path string would fail at run time), and a moved file keeps its id. The generator reads only the id, the kind and the declared names from #283's `.meta` schema, and nothing runs at load time, so NativeAOT needs nothing more. A new asset gets its constant at the next build; in the editor, game-code reload picks it up ([ADR-0021](../adr/0021-reload-game-code.md)).

## 2. Handles

```csharp
public readonly struct AssetHandle<T> : IEquatable<AssetHandle<T>> where T : class
{
    internal AssetHandle(Handle value);            // only the database creates handles
    public bool IsNull { get; }                    // default is null
    public bool Equals(AssetHandle<T> other);
    public override string ToString();             // "Asset<TextureAsset>(index:generation)", allocates
    // plus == and != and GetHashCode
}

public enum AssetState { Loading = 1, Loaded, Failed }
```

- **Typed generational handles** over Core's `Handle` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:20`) from one `HandleAllocator` (`:28`) in the database ([handles](handles.md)), as docs/03 3.4 asks. `T` is the loaded object's type, so a texture handle can't be read as an input map. A handle is 8 bytes and unmanaged, so ECS components can hold it (`docs/03-architecture.md:118`).
- **One handle per loaded asset.** While an asset has references, every `Load` of its id returns the same handle and adds one reference. A handle never changes while the asset is alive, including across hot reload and device-loss recreation (sections 7 and 9), so the game keeps the handle and reads the current object through it each time (`TryGet` allocates nothing). An object reference kept across a swap is the old version, already released.
- **Reference counting is explicit:** `Load`, `LoadNow` and `AddReference` add one, `Release` removes one (section 3). `Release` throws `InvalidOperationException` when the count is 0, and when only the references that dependants hold are left, because one call too many could otherwise unload what a loaded asset uses. Handles are non-owning values that copy freely, as docs/03 3.3 says of all handles, so they aren't `IDisposable`: a disposable struct is released twice as soon as it is copied. `AssetGroup` (section 3) is the disposable owner for sets of references.
- **Before loading** a handle reports `Loading`: `TryGet` returns false. **After a failure** it reports `Failed`: `GetError` returns the error, the reference is still counted and the game still releases it. In development mode a failed asset whose source changes is imported again (section 7).
- **Staleness.** When the count reaches zero, the asset is unloaded at the next safe point (section 3) and its handle is freed: every copy is stale from then on, and passing one to any database member throws `StaleHandleException`. A `Load` between the last `Release` and the safe point revives the asset with the same handle and nothing is unloaded. `AddReference` doesn't revive: on a handle whose count is 0 it throws `InvalidOperationException`, because the caller kept a handle past its last `Release`. `default` throws `ArgumentException`. A handle from another database is detected only when its index or generation doesn't match there (the documented limit of `Handle`).

## 3. The database

```csharp
public sealed record AssetDatabaseOptions
{
    public VirtualFileSystem? Files { get; init; }                 // needed with an Importer; read from any thread (thread-safe)
    public required Logger Logger { get; init; }                   // category "Assets"
    public GraphicsDevice? Graphics { get; init; }                 // set: the database registers as a device owner (section 9)
    public IAssetImporter? Importer { get; init; }                 // set: development mode (section 7)
    public AssetDevelopmentOptions Development { get; init; } = new();
    public int WorkerCount { get; init; } = 1;                     // 0..8; 0 = no threads (section 5)
    public long MaxInFlightBytes { get; init; } = 64L << 20;       // > 0 (section 5)
    public long MaxAssetBytes { get; init; } = 3L << 29;           // 1..Array.MaxLength; larger assets fail; 1.5 GiB
    public IReadOnlyList<AssetBudget> Budgets { get; init; } = [];  // section 8
    public TimeProvider Clock { get; init; } = TimeProvider.System; // hot-reload debounce only
}

public sealed class AssetDatabase : IDisposable
{
    public static Result<AssetDatabase> Create(AssetDatabaseOptions options);
    public bool IsDevelopmentMode { get; }
    public GraphicsDevice? Graphics { get; }                       // the options' device; not owned
    public void RegisterLoader<T>(IAssetLoader<T> loader) where T : class;   // one per kind
    public void UnregisterLoader(AssetKind kind);
    public bool HasLoader(AssetKind kind);
    public Result MountPack(AssetPack pack);
    public void UnmountPack(AssetPack pack);

    public bool Contains(AssetId id);
    public bool TryGetKind(AssetId id, out AssetKind kind);
    public bool TryGetSourcePath(AssetId id, out VfsPath path);
    public bool CanLoad<T>(AssetId id) where T : class;            // catalogued, and its kind's loader produces T
    public int CatalogueCount { get; }
    public void GetCatalogue(List<AssetSource> destination);       // appends, in id order
    public bool TryResolve(VfsPath path, out AssetId id);          // a res:// source or pack path to its id; false for other schemes

    public Result<AssetHandle<T>> Load<T>(AssetId id, AssetPriority priority = AssetPriority.Normal) where T : class;
    public Result<AssetHandle<T>> Load<T>(AssetRef<T> reference, AssetPriority priority = AssetPriority.Normal) where T : class;
    public Result<AssetHandle<T>> Load<T>(VfsPath path, AssetPriority priority = AssetPriority.Normal) where T : class;
    public Result<AssetHandle<T>> LoadNow<T>(AssetId id) where T : class;
    public void AddReference<T>(AssetHandle<T> handle) where T : class;
    public void Release<T>(AssetHandle<T> handle) where T : class;

    public AssetState GetState<T>(AssetHandle<T> handle) where T : class;
    public bool TryGet<T>(AssetHandle<T> handle, [NotNullWhen(true)] out T? asset) where T : class;
    public bool TryGet<T>(AssetRef<T> reference, [NotNullWhen(true)] out T? asset) where T : class;   // no reference taken
    public T Get<T>(AssetHandle<T> handle) where T : class;          // InvalidOperationException unless Loaded
    public EngineError GetError<T>(AssetHandle<T> handle) where T : class;   // InvalidOperationException unless Failed
    public AssetId GetId<T>(AssetHandle<T> handle) where T : class;
    public int GetVersion<T>(AssetHandle<T> handle) where T : class;  // +1 per swap (sections 7, 9)
    public int GetReferenceCount<T>(AssetHandle<T> handle) where T : class;

    public AssetGroup CreateGroup(string name);
    public void ProcessCompletions();
    public void RescanSources();                                    // development mode only (section 7)
    public event EventHandler<AssetReloadedEventArgs>? Reloaded;
    public event EventHandler<AssetImportedEventArgs>? Imported;                  // development mode (section 7)
    public event EventHandler<AssetCatalogueChangedEventArgs>? CatalogueChanged;  // development mode (section 7)
    public AssetStatistics Statistics { get; }
    public AssetBudgetUsage GetBudgetUsage(AssetKind kind);
    public void Dispose();
}

public enum AssetPriority { Low = -1, Normal = 0, High = 1 }
```

- **`Create`** validates the options (misuse: `ArgumentException`, `ArgumentOutOfRangeException`), captures Core's `ThreadAffinity` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:254`, `:314`) as its owner thread, registers the built-in `BytesLoader` (section 4), starts its workers and, when `Graphics` is set, registers with the device (section 9). In development mode it scans `res://` for sources before returning (section 7), so `Contains` and `Load` work at once. Only that mode reads `Files`, so they are needed with an `Importer` alone (`ArgumentException`). It fails when `res://` can't be listed (the file system's error) or has too many folders (`Unsupported`, section 7), and starts nothing then. A sidecar that can't be read doesn't make it fail.
- **Loaders** are registered before or after `Create`'s return, at any time before the first load of their kind. A second loader for a kind, or a loader whose traits need a device when `Graphics` is null, throws `InvalidOperationException`. The database holds loaders and never disposes them. `UnregisterLoader` removes a kind's loader, `BytesLoader` included, after which the database doesn't hold it any more, and any loader can be registered for the kind, also one of another type. It throws `InvalidOperationException` when no loader is registered for the kind, while any asset of the kind has a handle, or while the database still waits for a cancelled load of one (section 5), because an object goes back to the loader that made it (release the assets and call `ProcessCompletions` until they are gone). The assets of the kind stay in the catalogue, and loading one without a loader is `Unsupported`; an asset that is already queued fails the same way when it turns out to depend on one. A host clears the loaders the game registered this way before game code reloads, because those loaders and their objects are game types ([ADR-0021](../adr/0021-reload-game-code.md), decision 3: registries holding game types are cleared and rebuilt). `HasLoader` lets a host that reuses one database across runs register its built-in loaders once, and `Graphics` tells it for which device: the one in the options, also after a device loss, or null.
- **Catalogue queries.** `CatalogueCount`, `GetCatalogue` (one `AssetSource` per catalogued id, in id order; a pack entry without a path has a default `SourcePath`), `TryGetSourcePath` and `CanLoad<T>` answer from catalogue metadata: they load nothing, take no reference and work for assets that aren't loaded. An id that several sidecars declare has the first one's path and kind. A pack keeps its paths as text, so `TryGetSourcePath` and `GetCatalogue` allocate a path for each pack entry they return; `GetCatalogue` also allocates to grow the caller's list. The others allocate nothing.
- **Packs:** `MountPack` adds a pack's entries to the catalogue. An id already in another mounted pack fails with `InvalidData` naming both packs, and nothing is mounted (overlay packs for patches are a later addition, a pack-format question). So does a path, looked at after the ids, because it would otherwise lead to whichever pack came first; only equal paths clash, not a file and a folder of the same name. Both also hold for an entry that a source shadows. In development mode a source shadows a pack entry of the same id (logged at `Debug`), and still does once the pack is unmounted. `UnmountPack` throws `InvalidOperationException` while any asset from the pack has references, or a worker still has a cancelled load of one (section 5): the database re-reads loaded assets after device loss (section 9), so their pack must stay. Mounting the same `AssetPack` object twice, or unmounting one that isn't mounted in this database, throws `InvalidOperationException`; a different `AssetPack` with the same ids is the `InvalidData` case above. The caller owns each `AssetPack` and disposes it after unmounting it or disposing the database.
- **`Load`** fails synchronously, with no reference taken, when the id is unknown (`NotFound`), no loader is registered for its kind (`Unsupported`), or `T` isn't the type its kind's loader produces (`InvalidData`: data named the wrong kind). `T` is exactly the type the loader is registered with, not a base type or an interface of it, because the handle carries the type. An undefined `AssetPriority` throws `ArgumentOutOfRangeException` before any of that. Otherwise it returns the handle, adds a reference and, if the asset isn't loaded, queues it at `priority`. A second `Load` at a higher priority raises the asset; dependencies inherit the highest priority of their dependants. Within a priority, requests run in the order they were made, raised ones too, by their first `Load` (section 5, Raising). Every load-time failure after that (I/O, checksums, decompression, the loader, a dependency) puts the handle in `Failed`. A failed asset isn't retried by `Load` (it returns the same handle, still `Failed`, with one more reference) or `LoadNow` (it returns the stored error); only a source change retries it (section 7).
- **References and paths** (section 1). `Load(reference)`, on the database or a group, is `Load(reference.Id)`; a none reference throws `ArgumentException`, as a default handle does. `Load(path)` finds the id with `TryResolve` and fails with `NotFound`, taking no reference, when no catalogued asset has that path; otherwise it is `Load(id)`. `TryResolve` compares paths exactly, on every platform. It answers from the sidecars first, with the first asset that the path's sidecar declares, and then from the mounted packs' entry paths. The path of a pack entry whose id has a source isn't found, because that asset lives at its source's path. It keeps no index over the packs, but asks each. When the first asset's id is declared by another sidecar too, `TryResolve` still gives it, and its load fails as by id. `Load(path)` allocates nothing beyond `Load(id)`, except for its error. `TryGet(reference, out asset)` looks up the live handle of the reference's id without taking a reference and returns true only when that asset is `Loaded` and its object is a `T`; a none, unknown or unloaded reference returns false. It allocates nothing (one hash lookup).
- **`LoadNow`** loads the asset and its missing dependencies on the calling thread, blocking until done, and returns a handle in `Loaded` with one reference, or the failure with no reference taken. Requests already queued for those assets are taken off the queue and run inline; one a worker has already started is waited for, never run twice, and run again inline if its completion is stale (below). It exists for start-up and loading screens; in a measured frame it makes the frame non-steady.
- **Dependencies.** Before an asset is handed to its loader, the database takes one reference on each id it depends on (owned by the dependant, released when it unloads or fails) and loads them first. A queued load is looked up once, and from then on every asset it needs holds its dependencies, also while it only waits for them. So nothing that a waiting asset needs is unloaded, and what a failed load held loses that reference when it fails. When a request has failed, what it needed and hasn't loaded isn't loaded for it; an asset that is queued itself is looked up again in its own turn. `LoadNow` takes the references of each asset when that one's turn comes. The dependency walk runs on the owner thread over catalogue metadata, colouring nodes, so a cycle fails every asset on it with `InvalidData` naming the cycle; cycles are a cook-time error too (#283). A dependency that fails fails its dependants with the dependency's kind and the message "dependency <id> failed: ...", nested once for each dependency in between. Messages stay short however long a chain is: at most 16 dependencies are nested, and at most 16 ids of a cycle are named, starting and ending with its lowest id. A longer path has its first 8 and its last 8, with "... (<n> more) ..." between them. When the message itself can't be made, as when memory runs out, the asset fails with a fixed one: no asset stays `Loading` because of an exception. The failure of a dependency counts first for an asset that waits, also when its own content would be refused, because that is looked at only when its turn comes.
- **Stale completions.** When a request is dispatched it records the version (`GetVersion`) of every dependency it is handed and, in development mode, its own change generation (section 7). `ProcessCompletions` compares both before it publishes a result. If a dependency was swapped or recreated meanwhile (sections 7 and 9), or a change to the asset itself was detected, the result isn't published: an object the loader returned is released with `Replaced`, and the request goes back on the queue at its priority with its references kept (no `Reloaded`, no `LoadsCompleted`). A dependency that is no longer `Loaded` fails the dependant as above. So no asset ends up `Loaded` from a dependency object that was replaced while it loaded, or from source bytes that changed under its import. An `OwnerThread` loader reads its dependencies when it runs, on the owner thread, so for it only the bytes read on the worker can be stale.
- **Replaced objects outlive the requests that hold them.** An old object handed to an in-flight request is released (`Replaced`) only once every such request has completed or been cancelled, in the `ProcessCompletions` that applies them, so a `Worker` loader never reads a released object; `TryGet` returns the new object meanwhile. `DeviceLost` releases run at once (section 9), because the device's objects are already gone; the stale-completion rule then re-queues the dependant.
- **Safe points.** Assets whose count reached zero are unloaded only in `ProcessCompletions` (and `Dispose`): the loader's `Release` runs, the dependency references are released (their own unloads run in the same call), and the handle is freed. A load that no worker has started is dropped; one that a worker has is cancelled (section 5). The handle is freed in this call either way, so a `Load` after it is a new asset, also while the cancelled load still runs. Only the references of a cancelled load on its dependencies stay until its result has arrived.
- **Inside a loader's `Load` or `Release`,** on the owner thread, the members that change the database (`Load`, `LoadNow`, `AddReference`, `Release`, `ProcessCompletions`, `RegisterLoader`, `UnregisterLoader`, `MountPack`, `UnmountPack`, `CreateGroup`, `Dispose`, and a group's `Load` and `Dispose`) throw `InvalidOperationException`; the read members work. A loader could otherwise unload what is being loaded, load it again without end, or bring back what is being released. The same goes for what a loader has registered with its cancellation token (section 5). A `Release` that `Dispose` calls can't read either (below).
- **`Dispose`** first ends the groups, then cancels the loads that are on their way, and waits for them (section 5). It releases every loaded object through its loader with `DatabaseDisposed`, the last loaded first, so a dependant goes before what it depends on. An exception from a loader's `Release` is logged at `Error`, and the other objects are still released. An object's content source ends right after its release, because the object may read from it until then. The database counts as disposed from the start of the call, because an object read during it may be released already: a `Release` that calls the database gets `ObjectDisposedException` from every member, reads included, and nothing from another `Dispose`.
- **`ProcessCompletions`** is the per-frame call (docs/03 3.2, `docs/03-architecture.md:74`): it applies finished worker results (publishing objects, states and errors), runs main-thread loaders (section 4), applies catalogue changes and hot-reload swaps and raises their events (section 7, Editor events), then runs the unloads. With nothing completed and nothing to unload it allocates nothing.
- **Inside event handlers** (`Reloaded`, raised by `ProcessCompletions` and by `Recover` during device recovery; `Imported` and `CatalogueChanged`, raised by `ProcessCompletions`) the read members, `Load`, `AddReference`, `Release`, `CreateGroup` and group members may be called; they work as at any other time, and an asset released to zero there unloads at the next safe point. `ProcessCompletions`, `LoadNow`, `RescanSources`, `RegisterLoader`, `UnregisterLoader`, `MountPack`, `UnmountPack` and `Dispose` throw `InvalidOperationException` there. Events are raised after every swap of the call is applied, so a handler sees the final state. An exception from a handler propagates to the caller; the call's remaining events aren't raised, and its unloads run in the next call.
- **Statistics** are counts that change where an asset's state does, so reading them costs the same with 10 and 100,000 assets. An asset counts while it has a handle: the asset of a cancelled load is gone from the call that cancels it, while the bytes of that load are still in flight (section 5). `ResidentBytes` counts an asset from when it gets its handle, before it's read. `LoadsCompleted` counts an asset once each time it goes from `Loading` to `Loaded` or `Failed`, whatever the reason: a dependency that fails counts its dependants too, while a cancelled load doesn't count, and neither does a loaded asset that is lost with the device. A count of swaps, `Reloads`, comes with the first swap (sections 7 and 9).

```csharp
public readonly record struct AssetStatistics
{
    public int Live { get; init; }              // assets with a handle (any state); not the asset of a cancelled load
    public int Loading { get; init; }
    public int Failed { get; init; }
    public long ResidentBytes { get; init; }    // section 8's sizes, all kinds: loaded and loading assets
    public long InFlightBytes { get; init; }    // section 5's bound
    public long LoadsCompleted { get; init; }   // since Create: assets that went from Loading to Loaded or Failed
}

public sealed class AssetReloadedEventArgs : EventArgs
{
    public AssetId Id { get; }
    public AssetKind Kind { get; }
    public AssetReloadReason Reason { get; }
    public EngineError? Error { get; }          // set when the new version failed and the old one stays
}

public enum AssetReloadReason { SourceChanged = 0, DependencyChanged, DeviceRecreated }
```

### Load groups

```csharp
public sealed class AssetGroup : IDisposable     // main thread; owned by the caller of CreateGroup
{
    public string Name { get; }
    public Result<AssetHandle<T>> Load<T>(AssetId id, AssetPriority priority = AssetPriority.Normal) where T : class;
    public Result<AssetHandle<T>> Load<T>(AssetRef<T> reference, AssetPriority priority = AssetPriority.Normal) where T : class;
    public int Count { get; }                    // distinct ids in the group
    public int LoadedCount { get; }
    public int FailedCount { get; }
    public bool IsComplete { get; }              // nothing in the group is Loading
    public void Dispose();                       // releases every reference; idempotent
}
```

A group holds one reference per distinct id (a second `Load` of an id returns the same handle and takes no second reference), so a level loads its assets through a group, shows progress from `LoadedCount` and `Count`, and releases everything with `Dispose`, the last loaded first. A failed asset stays in its group and counts as failed; a `Load` that the database refuses adds nothing. A disposed group's `Load` throws `ObjectDisposedException`, and its counts are 0. Disposing the database ends its groups before its first release, so a loader's `Release` finds them ended. `Name` (1-64 characters, not unique) is for messages and the debug overlay.

A group's handles aren't released by hand, because their references are the group's. When a game does it all the same, `Count` stays, and `LoadedCount`, `FailedCount` and `IsComplete` throw `StaleHandleException` once the asset is unloaded. `Dispose` gives the other references back, ends the group, and then throws the first exception; when somebody else holds a reference to that asset, the group can't tell that its own is gone, and gives that one back without an exception. A `Load` of the id through the group repairs it: the group keeps the new reference and the returned handle when its own reference is certainly gone, which is when the handle is another one, or when the new reference is the only one that isn't a dependant's.

### Host integration

Start after the platform (and its `res://` mount), the graphics device and the audio engine, and before every module that loads assets; dispose after those modules stop and before the graphics device and audio engine are disposed (docs/03's order, `docs/03-architecture.md:51-54`; Runtime's step 90). Per frame, call `ProcessCompletions` once after the frame is submitted (Runtime's `EndFrame` hook, "after submit: e.g. completing asynchronous loads", `docs/design/runtime.md:237`), so GPU uploads it makes go into the next frame (section 9). Call it on every pass of the host's loop, including passes that render nothing (a minimised window): otherwise completions, unloads and hot reloads stall until rendering resumes. Device recovery happens inside `GraphicsDevice.Recover`, which the host calls outside a frame (`docs/design/graphics.md:774`).

### Default wiring

The Runtime installs the database by default at its reserved step 90 (`docs/design/runtime.md:154`, `:182`), as the roadmap's M2 asks (`docs/09-roadmap.md:95`), so a game loads assets with no setup: its `Initialize` calls `Load` on the database the context exposes. The runtime note's revision names the members and owns the code; this is what Assets needs from the Runtime:

1. **Step 90** creates the database after `GraphicsDevice` and the audio device's step 80 and before `Modules`, from the context's `Files` and `Logger` and the device (`Graphics`, null under `NoSurface`). A failure is fatal (`docs/design/runtime.md:182`). Teardown disposes it after the modules stop and before the device and the audio engine, and a partial teardown undoes it in that place.
2. **Loaders for what it started:** `TextureLoader` when there is a device and the audio loaders (section 9) always: step 80 leaves an engine, a silent one included, in every run ([runtime note, section 15](runtime.md#step-90-the-asset-database)); each only when `HasLoader` reports the kind free. Input's default module registers its loader from its `Start`; Text and Rendering2D, which aren't M2 defaults, have theirs registered by the game (section 4).
3. **Development builds:** the importer and `WatchDirectory`, the assets folder the host mounted as `res://`. The importer comes from the game's Debug-only reference (section 7), as the `AssetImporterFactory` the asset pipeline note designs ([handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host)), which a `GameProject` game sets from its game type's `IConfigureEngine` hook; the Runtime never references `BrutalEngine.Importers`.
4. **Release builds:** the host opens the packs the publish step wrote (#283 names them), mounts them into the database, and remounts `res://` over an `AssetPackFileSystem` with the application directory as its fallback (section 6, Packs under `res://`).
5. **Access:** the database is on the engine context (for example `EngineContext.Assets`, null when the default is off), so the game, modules, scripts and the editor reach it.
6. **The per-frame call:** `ProcessCompletions` once per pass of the loop, after submit (Host integration, above).
7. **Configure:** an options hook (for example a `Func<AssetDatabaseOptions, AssetDatabaseOptions>` on `EngineOptions` that the host applies to the options it built), so a game changes the worker count, the in-flight and per-asset bounds, budgets and the development options with a `with` expression and never fills `Files` or `Logger` itself.
8. **Replace:** a switch that turns the default off, and a way to pass in a database the game or the editor created. With a database passed in, the host uses it, never disposes it, and registers only the loaders `HasLoader` reports missing; turned off, the context has none and the game wraps its own in a module, as below. The editor passes one database for its whole lifetime to every run it hosts (Editor needs).

A game that turns the default off wraps the database in its own module:

```csharp
sealed class GameAssetsModule(IAssetImporter? importer) : EngineModule(new ModuleInfo { Name = "game.assets" })
{
    private AssetPack? _pack;
    public AssetDatabase? Assets { get; private set; }

    public override Result Start(EngineContext context)
    {
        Result<AssetDatabase> created = AssetDatabase.Create(new AssetDatabaseOptions
        {
            Files = context.Files, Logger = context.Logger, Graphics = context.Graphics, Importer = importer,
        });
        if (!created.TryGetValue(out AssetDatabase? assets)) return created.Error;   // Fatal: ModuleInfo's default
        if (context.Graphics is not null) assets.RegisterLoader(new TextureLoader(context.Graphics));
        Result mounted = Result.Success;
        if (!assets.IsDevelopmentMode)
        {
            Result<AssetPack> pack = AssetPack.Open(context.Files, VfsPath.Parse("res://game.bepack"));
            mounted = pack.TryGetValue(out _pack) ? assets.MountPack(_pack) : pack.ToResult();
        }
        if (mounted.IsFailure) { assets.Dispose(); _pack?.Dispose(); _pack = null; return mounted; }  // Stop isn't called
        Assets = assets;
        return Result.Success;
    }

    public override void EndFrame(in FrameContext frame) => Assets!.ProcessCompletions();

    public override void Stop(EngineContext context)
    {
        Assets?.Dispose();
        _pack?.Dispose();
    }
}
```

`EngineModule`, `ModuleInfo`, `EngineContext` and `FrameContext` are Runtime's (`docs/design/runtime.md:240-251`, `:222-227`, `:188-205`, `:344-350`); `ModuleFailurePolicy.Fatal` is `ModuleInfo`'s default (`:226`), so a failed `Start` ends start-up; a module whose `Start` failed is never stopped (`:267`), so it disposes what it created itself. Modules that load assets list `DependsOn = ["game.assets"]`. The game passes `importer` from `#if DEBUG` code (section 7). Mounting packs under `res://` for path-based reads is section 6's `AssetPackFileSystem`. The same shape serves a game that drives the engine without `GameHost`: create the database, call `ProcessCompletions` once per pass of its own loop, dispose it before the device.

## 4. The loader contract and the import seam

```csharp
public interface IAssetLoader<T> where T : class
{
    AssetKind Kind { get; }
    AssetLoaderTraits Traits { get; }                       // read once, at registration
    Result<T> Load(in AssetLoadContext context);
    void Release(T asset, AssetReleaseReason reason);       // owner thread
}

public readonly record struct AssetLoaderTraits
{
    public AssetLoadThread Thread { get; init; }           // default Worker
    public AssetContentMode Content { get; init; }         // default Bytes
    public bool RecreateOnDeviceLoss { get; init; }        // section 9; needs AssetDatabaseOptions.Graphics
}

public enum AssetLoadThread { Worker = 0, OwnerThread }
public enum AssetContentMode { Bytes = 0, Stream }
public enum AssetReleaseReason { Unloaded = 0, Replaced, DeviceLost, DatabaseDisposed }

public readonly ref struct AssetLoadContext
{
    public AssetId Id { get; }
    public AssetKind Kind { get; }
    public string Name { get; }                             // the source path, or the id's text; for messages and debug names
    public ReadOnlySpan<byte> Data { get; }                 // Bytes mode: the uncompressed cooked payload; empty in Stream mode
    public AssetContentSource? Content { get; }             // Stream mode only
    public ReadOnlySpan<AssetId> Dependencies { get; }      // ascending; every one Loaded
    public TDep GetDependency<TDep>(AssetId id) where TDep : class;              // InvalidOperationException if not listed or of another type
    public AssetHandle<TDep> GetDependencyHandle<TDep>(AssetId id) where TDep : class;
    public CancellationToken CancellationToken { get; }    // cancelled when the request is dropped or the database disposed
}

public sealed class AssetContentSource             // thread-safe; owned by the database; valid while the asset is loaded
{
    public long Length { get; }
    public Result<Stream> OpenRead();               // a new read-only, seekable stream each call; the caller disposes it;
                                                    // after the asset is released, or its pack disposed:
                                                    // ErrorKind.Unavailable (streams already open keep working
                                                    // until their pack is disposed)
}
```

- **A loader turns cooked bytes into an object.** In `Bytes` mode the database reads, checks and decompresses the payload (section 6) and passes it in `Data`, valid only during the call: the loader copies what it keeps. In `Stream` mode (long audio) nothing is read up front: the loader keeps the `AssetContentSource` and reads from it later, from any thread; a `Stream` asset must be stored uncompressed (section 6), or the load fails with `InvalidData`. In development mode the source serves the imported bytes from memory.
- **Threads.** `Worker` loaders run on a database worker and must be thread-safe (several workers may call them at once). Three calls run them elsewhere: `LoadNow` calls them on its caller's thread, `ProcessCompletions` on the owner thread when `WorkerCount` is 0, and `Recover` on the owner thread for the dependants it loads again after a device loss (section 9). `OwnerThread` loaders, which call the graphics device, run in `ProcessCompletions` or `LoadNow`, after the bytes were read on a worker if there is one. A loader on a worker can't call the database: every member throws `WrongThreadException` there. `Release` always runs on the owner thread. Both may allocate: loads are load-time work.
- **Dependencies** are all `Loaded` before `Load` is called. The context hands out the loaded objects for immediate use and handles for keeping; the handle needs no reference of its own, because the dependant's reference keeps the dependency alive. When a dependency is swapped, its loaded dependants are loaded again (section 7) and those still loading are re-queued (section 3's stale completions), so values a loader copied out of a dependency are never stale.
- **Failures** are the loader's `Result`: `InvalidData` for a bad payload, `Unsupported` for a valid one this device or version can't use, the device's kinds for GPU failures. A loader throws only for its own bugs; an exception from `Load` fails the asset with `ErrorKind.Unspecified` and the exception's message, and is logged at `Error` with the stack. An exception from `Release` is logged the same way, but the asset is gone for the game: its content source ends, its handle is freed, and the other unloads still run. When reading the exception's own text throws, its type's name stands in for the text.
- **`Release` reasons:** `Unloaded` (count reached zero), `Replaced` (a hot-reload or recreation swap installed a new object), `DeviceLost` (drop GPU handles without calling the device, section 9; the object's fields must stay readable, because a worker may still be reading them), `DatabaseDisposed`. A loader whose objects own nothing makes it a no-op.

The built-in loader for raw bytes, registered by `Create`, also serves tests:

```csharp
public sealed class BytesAsset { public ReadOnlyMemory<byte> Data { get; } }     // immutable; any thread
public sealed class BytesLoader : IAssetLoader<BytesAsset>                     // stateless; thread-safe
{
    public BytesLoader();
    public AssetKind Kind { get; }                                             // BLOB
    public AssetLoaderTraits Traits { get; }                                   // Worker, Bytes
    public Result<BytesAsset> Load(in AssetLoadContext context);               // copies Data into a new array
    public void Release(BytesAsset asset, AssetReleaseReason reason);          // no-op
}
```

**Input's loader fits as sketched** by the input note (#286, its section 9): `InputMapLoader : IAssetLoader<InputMap>` with `Kind` `INPM`, default traits (`Worker`, `Bytes`), `Load` returning `InputMap.FromJson(context.Data)` (it takes a `ReadOnlySpan<byte>`; its `Result<InputMap>` is the loader's result), no dependencies, and a no-op `Release`. Input provides the loader type, in its own assembly through the `Input -> Assets` edge; Runtime's default Input module registers it from its `Start` when the database exists (`assets.RegisterLoader(new InputMapLoader())`, as `GameAssetsModule` does for `TextureLoader` in section 3); a game that removes that module registers it itself ([runtime note, section 16](runtime.md#who-registers-inputmaploader)). Input stays host-agnostic: the database belongs to the host. Rendering2D's and Text's loaders are registered by the game, as their notes' game-side modules do.

### The import seam (development builds)

```csharp
public interface IAssetImporter                 // implemented by BrutalEngine.Importers (#283); thread-safe
{
    Result<IReadOnlyList<AssetSource>> ReadMeta(VirtualFileSystem files, VfsPath metaPath);
    Result<IReadOnlyList<AssetSource>> CreateMeta(VirtualFileSystem files, VfsPath sourcePath);
    Result<ImportedAsset> Import(AssetImportRequest request, out IReadOnlyList<VfsPath> readPaths);   // the paths after a failure too
}

public readonly record struct AssetSource(AssetId Id, AssetKind Kind, VfsPath SourcePath);

public sealed record AssetImportRequest
{
    public required AssetSource Source { get; init; }
    public required VfsPath MetaPath { get; init; }
    public required VirtualFileSystem Files { get; init; }
    public CancellationToken CancellationToken { get; init; }
}

public sealed record ImportedAsset
{
    public required ReadOnlyMemory<byte> Data { get; init; }          // exactly what a pack entry holds, uncompressed
    public IReadOnlyList<AssetId> Dependencies { get; init; } = [];
}
```

- **`ReadMeta`** parses one `.meta` sidecar (its schema is #283's) and returns the assets it declares: usually one, several when one source yields several assets (an Aseprite file's texture and animation), none for a source that is only part of another asset (an image in an atlas). **`CreateMeta`** writes the missing sidecar of a source with default settings and returns what it declares, as `ReadMeta` would; a file no importer handles is `Unsupported` (section 7 says when it's called; #283 says how it writes). **`Import`** reads the source through the VFS and returns the cooked payload a pack entry would hold for that id and its dependency ids. The cooker writes the same payloads into packs, so both paths share importer code by construction (ADR-0005's consequence).
- **`readPaths`** has every other path that the outcome depends on, without the source and its sidecar, each once and in any order: a file that was read, a directory whose entries were listed, or a path where nothing was. Plain paths are enough, because the database can see what is at each. A failed import gives them too: otherwise an asset that failed because a file was missing could never load again when that file appears. That is why they are beside the result and not in it. An implementation that can't name the file that a failure depends on returns `Io` or `Unavailable`, so the list is complete for every kind after which a caller waits. After an exception there is no list.
- **Threads and failures.** All three members are called from database workers, concurrently when `WorkerCount > 1`, and from the owner thread for `Create`'s initial scan, for `LoadNow` and with `WorkerCount = 0`, so implementations are thread-safe. Calls for one source can overlap; when they write new ids into its sidecar, `CreateMeta` or `Import`, all of them end with the same ids, and cancelling one doesn't affect another. An import whose sidecar has every id it needs doesn't write it, so importing again after such a change comes to an end. Expected failures are `Result`s (`InvalidData` for a bad source or `.meta`, in `CreateMeta` for one that was there already, also when the `.meta` doesn't declare the asset with the requested kind any more; `Unsupported` for what this importer can't handle; the VFS's kinds for I/O). After `Io`, `Unavailable` and `OutOfMemory`, and after an exception, a caller tries again without waiting for a change: the file that failed may not be in `readPaths`, and memory can be there again; after every other kind it waits until the source, its sidecar or one of the paths has changed, after a `Cancelled` that it didn't ask for too. An exception is a bug, and the caller takes it for a failure of that one file, and a `null` or a list that throws for an exception, because nobody checks the results on the way. What `ReadMeta` returns can depend on other files than the sidecar (the definition of an atlas, for an image in it), and a caller that reads only changed sidecars again doesn't see that. `Data` larger than `MaxAssetBytes` fails the asset with `Unsupported`.
- **Ownership:** the game creates the importer and keeps it until the database is disposed; the database holds it and never disposes it. The importer never changes or reuses memory that it has returned, but may return it again, so the database keeps a result for as long as it likes and doesn't write to it.

## 5. Asynchronous I/O

- **Workers.** `WorkerCount` dedicated background threads ("BrutalEngine.Assets.Worker 0", ...), started by `Create` and joined by `Dispose`. Each takes the highest-priority runnable request (all dependencies loaded) and reads its stored bytes: from a pack (section 6) or, in development mode, through the importer. It verifies the checksum, decompresses, runs a `Worker` loader, and posts the result to a completion queue the owner thread drains in `ProcessCompletions`. Docs/03 says asset I/O completes on the main thread (`docs/03-architecture.md:88`); this is that thread.
- **Reads go through the VFS**, synchronously, on the workers: `VirtualFileSystem` and every `IFileSystem` are thread-safe (`docs/design/platform.md:446`), so the asynchronous reads that note promises "with the asset database (M2), behind the same paths" (`:448`) need no Platform change. Pack reads use the pack's own stream (section 6).
- **What a call does.** `Load` hands nothing to a worker. `ProcessCompletions` first takes the results that had arrived when it was called: it calls `OwnerThread` loaders on their bytes, publishes, and fails what has failed with everything that waits for it, so of several failed dependencies the one with the lowest id is named. Then it looks up the new requests, raises what they or a later `Load` have made more urgent, hands over what can run, and unloads. It never waits for a worker, and its work follows from what arrived and what was asked for, not from how much is on its way. A dependant is handed over only after its dependencies were published, so each level of a graph takes at least one call.
- **Order.** A request is looked up once. From then on every asset it needs holds its dependencies, also while it waits (section 3, Dependencies). What can run is ordered by priority, then by the order in which the requests were made, then by the order of the walk. An asset that several requests need has the highest priority among them and the place of the one that was made first, whichever of them was looked up first.
- **Raising.** A `Load` at a higher priority counts from the next `ProcessCompletions` on, as a new one does, if the asset still has a reference then. The asset and everything it waits for get that priority, each visited once and without recursion, and keep their places among the requests. The same happens when a new request needs what was looked up before for one of a lower priority. A load that was handed over and that no worker has started is raised too; one that was started isn't affected. No asset is ever behind one that waits for it, so a raise goes no further than to an asset that is as high already. A raise that runs out of memory changes nothing. Nothing lowers an asset again: not a `Load` at a lower priority, and not the release, the failure or the `LoadNow` of the one that raised it. With `WorkerCount = 0` nothing waits between two calls, so only the order of the queue changes.
- **Released on its way.** An asset without references that no worker has started by the next `ProcessCompletions` is dropped unread; a free worker can still start it before that. One that waits for its dependencies is never handed over. When a worker has it, or its result arrived after that call had taken the others, its load is cancelled, and an `OwnerThread` loader isn't called for it any more. A `Load` before that call brings the asset back, and the one result serves it.
- **`LoadNow`** takes back what no worker has started and runs it on its own thread, waits for what one has, and publishes these and what has arrived of its own graph, so nothing runs twice. What waited for one of them is handed over at once. Other results stay for `ProcessCompletions`. A cancelled load of the asset isn't waited for: the new one runs beside it.
- **Exceptions.** A loader's exception fails its asset, on a worker as on the owner thread (section 4). Any other one, from the pack's own stream or from a log call, travels back with the load and fails the asset too, and the `ProcessCompletions` or `LoadNow` that takes the result throws it with its own stack, also for an asset without references or a cancelled load, because nobody else would learn of it. A newer load of the same asset isn't affected. No exception ends a worker. Handing a result back takes no memory, so it always arrives.
- **`Dispose`** keeps the workers from starting another load, then cancels the ones they have, and waits for them. In this order, because a worker whose load ends early would take the next one. What they made is released with `DatabaseDisposed`, also what comes of a load that was cancelled before. The objects that were never published are released first, because they depend on published ones. An exception that came with such a load is dropped with it.
- **`WorkerCount = 0`** starts no thread: `ProcessCompletions` looks up one request after the other and runs each to its end inline, in priority order. Tests and tools use it, because every step then runs on one thread in a fixed order.
- **Cancellation.** Each load that is handed over has a `CancellationTokenSource`; the token reaches the importer and the loader. It is cancelled when the asset has no references at the safe point (section 3), and by `Dispose`. A worker checks it before reading, between reading and decompressing, and before calling the loader. The asset is gone from the safe point on: a `Load` of its id makes a new one, whose load can run beside the old one. The cancelled load outlives it until its result has arrived, because a worker may still read the pack or a dependency's object: it keeps its references on its dependencies, and its pack can't be unmounted. The call that takes the result never publishes it, whether or not the worker noticed the token: it releases an object that was made all the same, with `Unloaded`, gives the references back and disposes the source. A load that the owner thread runs without handing it over has no source, and its token is `CancellationToken.None`.
- **What a cancelled load shows.** An error is dropped, whatever its kind, and so is an `OperationCanceledException` from the loader once the token is cancelled, whichever token it names. Any other exception of the loader is a bug, and is logged as always (section 4); one from the pack's stream or from a log call is thrown as above. A device that is lost meanwhile changes nothing: the object is still released with `Unloaded`, not with `Replaced` (section 9).
- **Callbacks of the token.** What a loader registers with the token runs on the owner thread, inside `ProcessCompletions` or `Dispose`, while the loader may be at work on its own. Only what it registers after the cancelling runs at once, on the loader's own thread, and an exception from that comes out of the registering call. The database holds no lock then, so a callback can wait for the loader. When callbacks throw, one `Error` line has the text of each exception, and the call goes on with the next asset. When that log call throws too, its exception reaches the caller of `ProcessCompletions`, and the next call goes on; `Dispose` throws it once everything is released.
- **Bound on in-flight memory.** `InFlightBytes` is what the loads count that a worker has started and that the owner thread isn't done with, and `MaxInFlightBytes` bounds it, so a level's worth of queued loads can't hold gigabytes between two frames. A load counts the stored and the uncompressed length of its pack entry, which are known before the read; one that is stored uncompressed counts both too, although it needs one buffer. A `Stream` asset counts 0, because nothing is read for it. How much an import gives is known only when it returns, so its bytes count from then until the call that takes them, and imports that run at once can go past the bound together. While the asset then waits for its dependencies, and in its loader's step, they don't count: a large asset could otherwise keep its own dependencies from starting, for ever. The bytes come back as soon as the owner thread is done with the result, whether it publishes it, fails the asset or drops what came of a cancelled load, and also when that throws. So while a `ProcessCompletions` takes its results one by one, the workers go on with the room that the first ones left. Cancelling alone gives nothing back, because the worker, or the result that waits, still has them.
- **Waiting for the bound.** A worker starts the first load of the queue when the sum then stays within the bound, or when nothing is counted, so an asset larger than the bound still loads, with nothing beside it but loads that count 0 and were on their way already. Otherwise the workers wait until results have been taken. A smaller load behind that one doesn't start before it, or a large `High` asset could wait for ever; only a raise brings one in front. What the queue still has of loads that were raised, dropped or taken back holds nothing up. `LoadNow` isn't bounded: it runs one asset at a time and hands it over at once, and waiting there could never end, because only the waiting thread takes results. `ProcessCompletions` doesn't wait for the bound either, and `Dispose` ends the workers that do.

## 6. The pack format

A pack is one file (by convention `<name>.bepack`) holding cooked assets. Everything is little-endian, offsets are from the start of the file, and the layout is fully determined by the contents, so the same assets always give the same bytes. The cooker (#283) writes packs; a reference writer in the tests writes them independently (section 12).

```text
[header: 64 bytes][entries: EntryCount x 64 bytes][dependency ids: DependencyCount x 16 bytes][paths: PathTableLength bytes]
[zero padding to a multiple of 16][entry 0 data][zero padding to 16][entry 1 data] ... [last entry data]   <- end of file
```

**Header** (64 bytes at offset 0):

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 8 | Magic | `89 42 45 50 4B 0D 0A 1A` (`\x89BEPK\r\n\x1a`): the high byte catches 7-bit transfers, the CR LF pair line-ending conversion, `1A` DOS `type` |
| 8 | 4 | FormatVersion | `u32`, 1 |
| 12 | 4 | Flags | `u32`, 0 |
| 16 | 8 | FileLength | `u64`, the file's length in bytes |
| 24 | 4 | EntryCount | `u32`, at most 1,048,576 |
| 28 | 4 | DependencyCount | `u32`, the dependency ids in the table, at most 16,777,216 |
| 32 | 4 | PathTableLength | `u32`, at most 67,108,864 |
| 36 | 4 | TocCrc32 | `u32`, CRC-32 of the bytes from 64 to the end of the path table |
| 40 | 8 | DataStart | `u64`, the end of the path table rounded up to a multiple of 16 |
| 48 | 12 | Reserved | 0 |
| 60 | 4 | HeaderCrc32 | `u32`, CRC-32 of bytes 0-59 |

**Entry** (64 bytes each, sorted by `AssetId`, strictly ascending):

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 16 | Id | canonical bytes (section 1), not all zero |
| 16 | 4 | Kind | `u32`, four ASCII bytes of `[A-Za-z0-9]` |
| 20 | 1 | Compression | 0 none, 1 Deflate (raw RFC 1951, `DeflateStream`), 2 Brotli (RFC 7932, `BrotliDecoder`) |
| 21 | 3 | Reserved | 0 |
| 24 | 8 | DataOffset | `u64`: `DataStart` for the first entry, then the previous entry's end rounded up to a multiple of 16 |
| 32 | 8 | StoredLength | `u64`, bytes in the file; equals `Length` when Compression is 0 |
| 40 | 8 | Length | `u64`, uncompressed bytes; 0 only with Compression 0 |
| 48 | 4 | DataCrc32 | `u32`, CRC-32 of the stored bytes |
| 52 | 4 | FirstDependency | `u32`, index into the dependency table: the sum of the previous entries' `DependencyCount` |
| 56 | 2 | DependencyCount | `u16` |
| 58 | 2 | PathLength | `u16`, at most 1,024; 0 means the asset has no path |
| 60 | 4 | PathOffset | `u32`, into the path table: the sum of the previous entries' `PathLength` |

- **Dependency table:** each entry's ids, ascending, without duplicates, none equal to the entry's own id or all zero. An id need not be in the same pack (packs can depend on each other).
- **Path table:** UTF-8, no terminators. A path is the asset's source path relative to `res://`, already normalised: `VfsPath.TryParse("res://" + path)` succeeds and its `RelativePath` equals the path (the rules are in [platform note section 5](platform.md#5-virtual-file-system)). Paths are unique within a pack, and no path is a directory prefix of another (`a` and `a/b`).
- **Data:** the last entry's data ends at `FileLength`; padding bytes are zero. Entries are in id order, so the order of data in the file is fixed too.
- **CRC-32** is the zlib and PNG polynomial (reflected `0xEDB88320`, initial value and final XOR `0xFFFFFFFF`; `"123456789"` gives `0xCBF43926`), a small table-driven function in Assets, because the BCL's `Crc32` is in the separate `System.IO.Hashing` package. It catches truncation and bit rot, not tampering.
- **Compression is chosen per entry by the cooker** (docs/03 3.13, docs/02's Deflate and Brotli, `docs/02-tech-stack.md:71`); the reader accepts any valid stream. Already-compressed payloads (Ogg) and streamed entries are stored with 0.

### Versions

`FormatVersion` 1 is the only version. 0 is never written: `InvalidData`. Above 1: `Unsupported`, "pack format 2 is newer than this runtime reads (1); update the engine or re-cook with its cooker". A future version 2 reader decides whether to read version 1 and says so when it is written; there is no minor version, because every reader rule above is exact. A non-zero `Flags` or reserved byte is `InvalidData`: version 1 defines none, and a later version that does bumps `FormatVersion`. Each kind's payload carries its own version (section 9's textures; the owning note for the others).

### What the reader checks, in order

1. The stream is seekable and at least 64 bytes long (otherwise `Unsupported`, `InvalidData`). The header is read into a stack buffer: magic, version, `HeaderCrc32`, flags and reserved bytes, `FileLength` equal to the stream's length, each count within its limit.
2. `TocEnd = 64 + 64 x EntryCount + 16 x DependencyCount + PathTableLength`, computed in 64 bits, is at most `FileLength`, and `DataStart` is `TocEnd` rounded up to 16 and at most `FileLength`. Only then is the table of contents allocated (at most 64 MiB + 256 MiB + 64 MiB by the limits, and never more than the file) and read, and `TocCrc32` checked.
   The 0-15 padding bytes from `TocEnd` to `DataStart` are read with the table of contents and must be zero. Padding between entries' data is never read: no reader rule depends on it, writers write zeros (the determinism rule above), and the reference writer's tests check it.
3. Every entry, in this order: ids ascending, kind characters, compression and reserved bytes, `Length` and `StoredLength` at most `Array.MaxLength` (2,147,483,591), `DataOffset` exactly as specified and at most `FileLength`, then `StoredLength <= FileLength - DataOffset` (never the sum, which a hostile `StoredLength` could wrap in 64 bits), the dependency and path ranges exactly as specified, each path valid UTF-8 and normalised (1,018 bytes is the longest path that passes, because `VfsPath`'s 1,024-byte limit counts the 6 bytes of `res://`). After the last entry, the running sums of `DependencyCount` and `PathLength` must equal the header's `DependencyCount` and `PathTableLength` exactly, so no table has unused bytes, and the last entry ends at `FileLength` (or `DataStart == FileLength` with no entries). The path rules over the whole pack are checked last, in path order: no two paths are equal, and no path is a directory prefix of another.
4. On each `ReadContent` (not at open): `DataCrc32` over the stored bytes, then decompression into a buffer of exactly `Length` bytes. The stored bytes must be exactly one whole stream that gives exactly `Length` bytes: more or fewer bytes, a corrupt stream, a stream cut off before its end, and bytes after a stream's end are each `InvalidData`. The decoders don't report the last two by themselves: `DeflateStream` ends normally on a cut-off stream, and `BrotliDecoder.TryDecompress` accepts bytes after one. So the reader notes a read at the input's end, which a whole stream never makes, and compares the bytes consumed with `StoredLength`. A decompression bomb can't allocate past the declared `Length`, which the database has already checked against `MaxAssetBytes`. The bytes of an `OpenContent` view aren't checked, because `DataCrc32` is over the whole entry.

Every failure is a `Result` with `InvalidData` (or `Unsupported` for a version or an unseekable stream), naming the pack and the field: "game.bepack: entry 12 DataOffset 4096, expected 4112". The pack is never partly opened.

### A worked example

Two entries: `11111111-2222-4333-8444-555555555555`, kind `BLOB`, path `hello.txt`, the 12 bytes `Hello, pack!` stored uncompressed; and `aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee`, kind `BLOB`, path `greet/b.bin`, 32 bytes of `A` stored as 5 bytes of raw Deflate, depending on the first. The table of contents ends at 228, so data starts at 240; the second entry's data starts at 252 rounded up, 256; the file is 261 bytes.

```text
0000  89 42 45 50 4b 0d 0a 1a 01 00 00 00 00 00 00 00   magic; version 1; flags 0
0010  05 01 00 00 00 00 00 00 02 00 00 00 01 00 00 00   FileLength 261; EntryCount 2; DependencyCount 1
0020  14 00 00 00 63 8c 66 b7 f0 00 00 00 00 00 00 00   PathTableLength 20; TocCrc32 b7668c63; DataStart 240
0030  00 00 00 00 00 00 00 00 00 00 00 00 d7 75 34 64   reserved; HeaderCrc32 643475d7
0040  11 11 11 11 22 22 43 33 84 44 55 55 55 55 55 55   entry 0: id
0050  42 4c 4f 42 00 00 00 00 f0 00 00 00 00 00 00 00   BLOB; none; DataOffset 240
0060  0c 00 00 00 00 00 00 00 0c 00 00 00 00 00 00 00   StoredLength 12; Length 12
0070  7e e8 76 e1 00 00 00 00 00 00 09 00 00 00 00 00   DataCrc32 e176e87e; deps 0 + 0; path 9 bytes at 0
0080  aa aa aa aa bb bb 4c cc 8d dd ee ee ee ee ee ee   entry 1: id
0090  42 4c 4f 42 01 00 00 00 00 01 00 00 00 00 00 00   BLOB; Deflate; DataOffset 256
00a0  05 00 00 00 00 00 00 00 20 00 00 00 00 00 00 00   StoredLength 5; Length 32
00b0  9a 78 33 8d 00 00 00 00 01 00 0b 00 09 00 00 00   DataCrc32 8d33789a; deps 0 + 1; path 11 bytes at 9
00c0  11 11 11 11 22 22 43 33 84 44 55 55 55 55 55 55   dependency table: entry 1 depends on entry 0
00d0  68 65 6c 6c 6f 2e 74 78 74 67 72 65 65 74 2f 62   paths: "hello.txt" "greet/b
00e0  2e 62 69 6e 00 00 00 00 00 00 00 00 00 00 00 00   .bin"; padding to 240
00f0  48 65 6c 6c 6f 2c 20 70 61 63 6b 21 00 00 00 00   entry 0 data "Hello, pack!"; padding to 256
0100  73 74 c4 0f 00                                    entry 1 data: raw Deflate of 32 x "A"
```

### Reading packs

```csharp
namespace BrutalEngine.Assets.Packs;

public sealed class AssetPack : IDisposable          // thread-safe; owns its stream
{
    public static Result<AssetPack> Open(VirtualFileSystem files, VfsPath path);
    public static Result<AssetPack> Open(Stream stream, string name);   // takes the stream: disposed on failure too
    public string Name { get; }                       // the path's text, or name; for messages
    public int EntryCount { get; }
    public AssetPackEntry GetEntry(int index);        // ArgumentOutOfRangeException
    public ReadOnlySpan<AssetId> GetDependencies(int index);
    public bool TryFind(AssetId id, out int index);   // binary search; no allocation
    public bool TryFindPath(string path, out int index);
    public Result ReadContent(int index, Span<byte> destination);   // destination.Length == Length, else ArgumentException
    public Result<Stream> OpenContent(int index);     // Compression 0 only (else Unsupported); a read-only seekable view
    public void Dispose();
}

public readonly record struct AssetPackEntry
{
    public AssetId Id { get; init; }
    public AssetKind Kind { get; init; }
    public PackCompression Compression { get; init; }
    public long Length { get; init; }
    public long StoredLength { get; init; }
    public string? Path { get; init; }                // null when PathLength is 0
}

public enum PackCompression : byte { None = 0, Deflate = 1, Brotli = 2 }
```

- **Open** runs the checks above and builds the path index; it allocates the table of contents, the dependency ids and the path strings, once. `GetEntry`, `GetDependencies` and `TryFind` allocate nothing.
- **Reads are thread-safe:** the pack keeps the one stream it opened and serialises each seek-and-read under its own lock, reading at most 256 KiB per hold: a larger read is a loop of locked chunks. .NET's `Lock` isn't fair (the thread that releases it can take it again before a waiting one runs), so content reads give way to `OpenContent` views: before each chunk, a `ReadContent` waits until no view is waiting for the lock, or one view read has got it. So a view (a streamed music track's decoder) waits for at most one chunk of each `ReadContent` already running, plus, each time another view's read goes first, one more chunk of each `ReadContent` running then (one view read ends the wait of every content read that is giving way); and a content read gives way to at most one view read per chunk, so views that are read without a pause can't stop it. Checksums and decompression run outside the lock. An uncompressed `ReadContent` reads straight into `destination` and allocates nothing. A compressed one first reads the stored bytes into a new array of `StoredLength` bytes, because the checksum is over them and `BrotliDecoder.Decompress` takes them as one span (section 5 counts that array), then decompresses into `destination` with the decoder's state. `OpenContent` returns a view whose reads take the same lock, so the views and the workers share the file: one `Read` holds it once and returns at most one chunk, straight into the caller's buffer, and a failed one throws the stream's own exception. A view belongs to one reader at a time. The stream from `VirtualFileSystem.OpenRead` must be seekable, as the directory and in-memory file systems' streams are.
- **Dispose** closes the stream; reads and open views fail with `ObjectDisposedException` afterwards. The caller disposes a pack after unmounting it from every database and file system.

### Packs under `res://`

```csharp
public sealed class AssetPackFileSystem : IFileSystem    // read-only; thread-safe; owns nothing
{
    public static Result<AssetPackFileSystem> Create(AssetPackFileSystemOptions options);
    public bool IsReadOnly { get; }                                    // true
    public Result<VfsEntryKind> GetEntryKind(string relativePath);
    public Result<byte[]> ReadAllBytes(string relativePath);
    public Result<Stream> OpenRead(string relativePath);
    public Result<IReadOnlyList<VfsEntry>> List(string relativePath);
    public Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents);   // Unsupported
    public Result Delete(string relativePath);                                        // Unsupported
    public Result CreateDirectory(string relativePath);                               // Unsupported
}

public sealed record AssetPackFileSystemOptions
{
    public required IReadOnlyList<AssetPack> Packs { get; init; }
    public IFileSystem? Fallback { get; init; }    // loose files, e.g. a DirectoryFileSystem over the application directory
}
```

- **Paths** are the entries' paths; directories are implied by them. `ReadAllBytes` returns the uncompressed payload in a new array, `OpenRead` the entry's view (uncompressed entries) or a read-only `MemoryStream` over the payload, `GetEntryKind` and `List` answer from the index (sorted ordinally, `Length` the uncompressed size), and writes, deletes and `CreateDirectory` fail with `Unsupported`, as for any read-only mount (`docs/design/platform.md:434`). It implements Platform's `IFileSystem` exactly as merged.
- **Fallback:** a path no pack holds is passed to `Fallback`; `List` merges both, and pack entries win on equal names. Without a fallback, it is `NotFound`. A path in two packs, or one that is a file in one pack and a directory in another, fails `Create` with `InvalidData`.
- **Mounting.** In a release build the game opens its packs through the host's `res://` (the application directory, `docs/design/platform.md:425`), then replaces that mount: `files.Unmount("res")`, then `files.Mount("res", packFileSystem)` with a fallback over the same directory (`DirectoryFileSystem`, `:441`), so `res://` reads see packed files first and loose files second (`VirtualFileSystem.Mount` and `Unmount`). The open packs keep their streams across the remount. Runtime's step 90 does this itself in release builds (section 3, Default wiring); a game that turned the default off does it as above.

## 7. Development mode

- **Sources.** With an `Importer` the database is in development mode. The host mounts the game's `Assets/` folder (`$(BrutalEngineAssetsDirectory)`) as `res://` in development (`docs/design/platform.md:425`). `Create` walks `res://` through `VirtualFileSystem.List` and, for every `<file>.meta` sidecar (ADR-0005; next to the file it describes), calls `ReadMeta` and adds the declared assets to the catalogue. An id that is declared more than once is logged at `Error` with the first 8 sidecars and their number, and fails to load (`InvalidData`) until that is fixed.
- **One bad file doesn't stop the game.** Each of these is one `Error` line, in the ordinal order of the paths, and only what it names is left out: a folder that can't be listed; a folder, a sidecar or a file with a sidecar whose name can't be part of a `VfsPath`; a sidecar without its file, with an ending in other letters than `.meta`, or of another sidecar; and one that `ReadMeta` fails or throws for, or answers with null, with an asset that has no id or no kind, or with one of another source. Files without a sidecar aren't assets: one `Information` line has their number and the first 8 paths. A file without a sidecar whose name can't be part of a path, one called just `.meta`, and the temporary files of `DirectoryFileSystem` are passed over.
- **The same folder in the cook tool.** Its scan has the same rules for names ([asset pipeline](asset-pipeline.md)), with three differences. A folder called `a.png.meta` is a folder like any other here. A source that is a link without a target is catalogued and fails when it is loaded, because `DirectoryFileSystem` calls it a file, and to ask for each source would list its folder once more. And the database doesn't know which files an importer takes, so it says nothing about one without a sidecar, where the cook tool reports a name that can't be part of a path or has no room for `.meta`.
- **Links to folders** are followed, because a `VirtualFileSystem` can't tell them from folders. One that leads to a folder above it gives every id below that many times (41 on Linux, which gives up after 40 links), and the line on a shared id shows it. Two of them make a tree without a practical end, so `Create` lists at most 100,000 folders, `res://` included. With more it fails with `Unsupported` and the path where it stopped, and logs nothing of the scan.
- **Missing `.meta` files.** The development-mode runtime creates a missing `.meta` with default settings and reports it, so nobody writes one by hand: for a source with no sidecar, the scan in `Create`, and the change handling below for files that appear later, call the importer's `CreateMeta` (section 4) on a worker (on the owner thread during `Create` and with `WorkerCount = 0`), catalogue what it declares, log at `Information` naming the path and the new id, and raise `CatalogueChanged` with `MetaCreated` (Editor events, below). How it is created (the schema, the default settings, where it is written, since `res://` is a read-only mount, `docs/design/platform.md:425`, and what happens to a file moved without its sidecar) is the asset pipeline note's (#283). A file no importer handles (`Unsupported`) is ignored and logged at `Debug`; any other failure is logged at `Error`, and the file is tried again at its next change.
- **Loads** call `Import` on a worker instead of reading a pack; the rest of the pipeline (dependencies, loaders, budgets) is the same. A source's dependencies are known only when its import returns, so section 3's dependency walk runs when the import is taken, on the owner thread. The asset then holds and waits for them like any other, with the imported bytes kept, and its loader runs as a second step on the workers. So a source needs one `ProcessCompletions` more than an asset in a pack. This walk also goes into assets that wait already, because a cycle over two sources closes only with the import of the last one, which gets the error that a pack's asset would get; the others fail with it. What waits for the asset is placed behind it again, so a failure names the same dependency as in a pack. `LoadNow` goes in rounds: a walk, the imports of the sources it comes to, the next walk, and the loads once nothing new comes. The dependency list is copied, sorted and freed of duplicates. Import results aren't cached across runs (that is the cooker's incremental cache, #283).
- **Watching. Decision (this note): `FileSystemWatcher` as a change signal, with content hashes as the test.** The VFS has no change notifications and its listings carry no modification times (`VfsEntry` is `Name`, `Kind` and `Length`), so polling through it would have to hash the whole tree; a watch API in the VFS would be a Platform addition every `IFileSystem` has to implement, for one development-only consumer. `AssetDevelopmentOptions.WatchDirectory` is the absolute OS directory backing `res://`. A watcher (subdirectories included) records changed relative paths into a bounded set (4,096 paths; beyond that, or on the watcher's `Error` event, such as a buffer overflow, a full rescan is flagged). After `Debounce` (default 200 ms, on `Clock`) with no new event, a worker re-reads every affected `.meta`, source and `ReadPaths` file through the VFS and compares a SHA-256 of their bytes with the hashes recorded at the last import, so editors' save patterns (temporary files, double writes) never cause a spurious reload. `RescanSources()` flags a full rescan explicitly; with `WatchDirectory` null it is the only trigger, which is how tests drive hot reload over an `InMemoryFileSystem` (section 12).

```csharp
public sealed record AssetDevelopmentOptions
{
    public string? WatchDirectory { get; init; }                        // absolute; null: RescanSources only
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(200);   // 0..10 s
}
```

- **Which bytes are hashed.** Before calling `Import`, the worker reads the `.meta`, the source and the previous import's `ReadPaths` through the VFS and hashes them; those are the hashes recorded for that import. They are taken before the importer's own reads, so an edit that lands during the import differs from them and is caught by the next check: at worst one extra import, never a lost edit. A path an import reports that wasn't hashed before it ran (a first import, or a newly read file) can only be hashed when `Import` returns, possibly after an edit the importer missed, so such an import runs once more at once with every path hashed first, and only that run's result is published. If the `ReadPaths` still grow after 4 runs, the asset fails with `InvalidData`.
- **Change generations.** Every catalogued asset has a change generation. Before applying completions, `ProcessCompletions` takes the paths the watcher recorded since the last call (or `RescanSources`' flag, which counts as every path) and increments the generation of every asset whose `.meta`, source or `ReadPaths` include one, whether it is loaded, failed or still loading. A request records the generation at dispatch, so an import in flight when its files change is re-queued by section 3's stale-completion rule, not published. The debounce and the hash comparison then decide which loaded or failed assets are imported again.

- **Hot swap.** A changed asset that is loaded or failed is imported again at `Normal` priority; one still loading has its request re-queued (above). In `ProcessCompletions` its slot gets the new object, the old one is released with `Replaced`, `GetVersion` goes up by one and `Reloaded` is raised (`SourceChanged`). The handle and the reference count don't change (docs/03 3.13: "handles stay valid"). Changed dependency lists take references on new dependencies before the swap and release dropped ones after it; a new cycle fails the new version.
- **Dependants are notified by being loaded again:** every loaded asset that depends on a swapped one, transitively, is loaded again from its own payload once its dependencies are swapped, in dependency order, and raises `Reloaded` with `DependencyChanged`; dependants still loading are re-queued by section 3's stale-completion rule. So a loader that copied a value out of a dependency (a font reading its atlas size) never keeps a stale copy. Systems that cache derived data compare `GetVersion`, which allocates nothing.
- **Failed reloads keep the old version:** the asset stays `Loaded` with its old object, the error is logged at `Error` and raised in `Reloaded` with `Error` set. A sidecar edited to another kind fails the new version (`InvalidData`). A deleted source keeps the loaded object (`Warning`); new loads of its id fail with `NotFound`. A new or moved sidecar updates the catalogue, so moves keep the id and its handles; each catalogue change raises `CatalogueChanged`.
- **What Release builds contain.** The game's project references `BrutalEngine.Importers` with `Condition="'$(Configuration)' == 'Debug'"` and creates the importer in `#if DEBUG` code, so a Release build neither compiles against nor ships it; #283 designs that reference and the Importers packaging. Assets itself contains no importer code: only the seam's interfaces and the watcher, which is BCL. **The check:** a CI step on the M2 sample game's Release publish (JIT and NativeAOT) fails if the output contains `BrutalEngine.Importers.dll`, if the JIT publish's `.deps.json` names `BrutalEngine.Importers`, or if `dotnet msbuild <game> -getItem:ProjectReference -p:Configuration=Release` lists it; the sample's issue adds it (section 13).

### Editor events

```csharp
public sealed class AssetImportedEventArgs : EventArgs
{
    public AssetId Id { get; }
    public AssetKind Kind { get; }
    public VfsPath SourcePath { get; }
    public bool IsReimport { get; }              // false for the asset's first import in this database
    public EngineError? Error { get; }           // set when the import failed
}

public sealed class AssetCatalogueChangedEventArgs : EventArgs
{
    public AssetCatalogueChange Change { get; }
    public AssetId Id { get; }
    public AssetKind Kind { get; }               // for KindChanged, the new kind
    public VfsPath SourcePath { get; }           // where the asset is now; for Removed, where it was
    public VfsPath PreviousPath { get; }         // Moved only; default otherwise
}

public enum AssetCatalogueChange { Added = 0, MetaCreated, Removed, Moved, KindChanged }
```

- **What is raised.** In development mode: `CatalogueChanged` for each change to the catalogue (an asset added by a new sidecar; `MetaCreated` when the runtime created its sidecar; `Removed` when its sidecar or source is deleted; `Moved` when its id turns up in a sidecar at another path and the old one is gone; `KindChanged` when its sidecar now declares another kind); `Imported` for every import whose result is published, first imports and reimports alike, failures included, so an editor can show import errors per asset; and `Reloaded` (section 3) whenever a reimport, a dependency or device recreation swaps a loaded object: the hot-reload notification. Imports re-queued as stale (section 3) raise nothing. The catalogue `Create` builds raises nothing, because nobody can subscribe before `Create` returns: a subscriber reads it with `GetCatalogue`, and sidecars that scan created are in the log. Outside development mode only `Reloaded` is raised, for device recreation.
- **Order and thread.** All three are raised on the owner thread inside `ProcessCompletions` (`Reloaded` also inside `Recover`), never on a worker: the call's catalogue changes first, then its imports in completion order, then its reloads, each after everything the call applies. Section 3's handler rules apply to all three. Event args are immutable, so a handler may pass them to another thread.
- **Reaching a host the database doesn't own** ([ADR-0020](../adr/0020-editor-before-1-0.md): the editor owns the loop, the windows and the device, and runs the runtime inside it). The events need no host of their own: whoever drives `ProcessCompletions` makes them fire, and any holder of the database can subscribe. When the Runtime creates the database (section 3, Default wiring), the editor and modules reach it through the engine context; when the editor creates it, the editor hands it to every run it hosts and subscribes once for its own lifetime (Editor needs). Game code removes its handlers before game code reloads, as the host removes its loaders (ADR-0021): a handler left behind keeps the old code loaded, which the reload's unload check reports.

## 8. Memory budgets

```csharp
public readonly record struct AssetBudget(AssetKind Kind, long MaxBytes, AssetBudgetAction Action = AssetBudgetAction.Warn);
public enum AssetBudgetAction { Warn = 0, FailLoad }
public readonly record struct AssetBudgetUsage
{
    public AssetKind Kind { get; init; }
    public long Bytes { get; init; }
    public long MaxBytes { get; init; }              // 0: no budget for the kind
    public bool IsExceeded { get; init; }
}
```

- **Sizes are CPU-side** until Graphics has a GPU memory query (a later Graphics addition): an asset counts its uncompressed payload `Length` while it is loaded or loading. For M2's uncompressed textures that is also their GPU texel size (section 9). A pack's `Stream` assets count 0: their data stays in storage, and their decode buffers are Audio's to report. An asset from a source counts its imported bytes from the call that takes the import, a `Stream` asset too, because they stay in memory while it is loaded.
- **Exceeding a budget.** `Warn`: the load completes, a `Warning` is logged once each time the kind crosses its budget, and `GetBudgetUsage` reports `IsExceeded`. `FailLoad`: a load that would take the kind over its budget fails with `OutOfMemory` ("TXTR budget 256 MiB exceeded: 270 MiB"), checked when the request is dispatched (pack entries, whose sizes are known) and again when it completes (both sources). Nothing is evicted: assets with references are in use, and assets without are already unloaded at the next safe point.
- One budget per kind (`ArgumentException` for duplicates, `MaxBytes <= 0`); kinds without a budget are unlimited.

## 9. GPU resources and audio

**Cooked texture payload** (kind `TXTR`, payload version 1), written by the image importers (#283):

| Offset | Size | Field | Rule |
|-------:|-----:|-------|------|
| 0 | 2 | Version | `u16`, 1 (above: `Unsupported`; 0: `InvalidData`) |
| 2 | 2 | Format | `u16`, a `TextureFormat` value: `Rgba8UnormSrgb` (4) or `R8Unorm` (1) (`src/BrutalEngine.Graphics/PublicAPI.Unshipped.txt:1199`, `:1191`); others `Unsupported` |
| 4 | 4 | Width | `u32`, 1..16,384 texels |
| 8 | 4 | Height | `u32`, 1..16,384 texels |
| 12 | 4 | Reserved | 0 |
| 16 | W x H x 4 or 1 | Texels | rows top to bottom, tightly packed; the payload is exactly this long |

Every field is little-endian. The reader checks that the payload has the 16 header bytes, then the fields in the table's order, then the exact length, and reports the first failure with the field, its value and what is allowed.

```csharp
namespace BrutalEngine.Assets.Loaders;

public sealed class TextureAsset                 // immutable; any thread may read it, the device's thread uses the handles
{
    // Wraps a texture and a view of it, which stay the caller's: the asset never destroys them.
    public TextureAsset(TextureHandle texture, TextureViewHandle view, int width, int height, TextureFormat format);
    public TextureHandle Texture { get; }
    public TextureViewHandle View { get; }        // a view of the texture, usually its default one
    public int Width { get; }                      // texels
    public int Height { get; }
    public TextureFormat Format { get; }
}

public sealed class TextureLoader : IAssetLoader<TextureAsset>
{
    public TextureLoader(GraphicsDevice device);                            // the database's device; doesn't own it
    public AssetKind Kind { get; }                                          // TXTR
    public AssetLoaderTraits Traits { get; }                                // OwnerThread, Bytes, RecreateOnDeviceLoss
    public Result<TextureAsset> Load(in AssetLoadContext context);
    public void Release(TextureAsset asset, AssetReleaseReason reason);     // Destroy, except with DeviceLost
}
```

- **`TextureAsset` never owns its texture.** Whoever made the texture destroys it: the loader what it loaded (in `Release`), and a game what it made itself. The constructor is public for that second case, so that a game can give its own texture to code that takes a `TextureAsset`, such as a tileset ([tilemaps note, section 2](tilemaps.md#2-tilesets-and-tile-ids)). It throws for a null handle, a size below 1 and an undefined format. It can't check that the view belongs to the texture, or that the size and format are the texture's own.
- **Load** (owner thread, in `ProcessCompletions` or `LoadNow`): checks the payload (`InvalidData`, or `Unsupported` for a newer version or another format), checks the size against the device's `MaxTextureDimension2D` (`Unsupported`), then `CreateTexture` with `Usage = Sampled | CopyDestination`, one mip and `DebugName` the asset's name (`docs/design/graphics.md:300`, `:324-334`), and `WriteTexture` of the texels (`:399`). Writes made between frames go into pending upload blocks copied at the start of the next submitted frame (`:462`), so a texture is usable from the next submitted frame on. If the write fails the texture is destroyed and the failure returned. The largest payload, 16,384 x 16,384 x 4 + 16 bytes, fits the default `MaxAssetBytes` of 1.5 GiB. Premultiplied or straight alpha is the importer's choice (#283); the loader uploads texels as given. `Release` destroys the texture (its view goes with it, `:67`) except with `DeviceLost`.
- **Device loss.** With `Graphics` set, `Create` registers an internal `IGpuResourceOwner` implementation (`docs/design/graphics.md:765-769`) with `GraphicsDevice.RegisterOwner` (`:749`), as its last step, and `Dispose` ends the registration once every object is released. `OnDeviceLost` releases every loaded object whose loader has `RecreateOnDeviceLoss` with `DeviceLost`, the last loaded first (handles are dropped, the device isn't called), and its asset has then `Failed` with `Unavailable`. The asset's handle, its references and a pending unload stay. A loaded asset without the trait stays loaded, also when it depends on one that is lost. An asset that is still loading goes on, and its loader finds the recovered device; but when something it depends on was lost, it fails with that one's error, also when it has one of its own, and an object that was made of it meanwhile is released with `Replaced`: a loader that calls the device has made it on the recovered one, and has to destroy it there. A handler of the device's `DeviceLost` event can call `Recover` inside a device call that a loader makes, so `OnDeviceLost` changes no list of the database, and no object is released twice. `OnDeviceRecreated` does nothing: a game releases what was lost and the loaded assets that depend on it, calls `ProcessCompletions` and loads them again. `RegisterLoader` refuses a `TextureLoader` for another device than `Graphics`.
- **Loading again after a device loss (not built yet: A32).** docs/03 3.5's "recreates GPU resources from the asset database" (`docs/03-architecture.md:111`) happens through the device's contract (`docs/design/graphics.md:782`: "M2's asset database registers as one owner and reloads what it loaded"). `OnDeviceRecreated` then loads each lost asset again, dependencies first, reading the payload again from its pack or importer, swaps it in (`Reloaded` with `DeviceRecreated`, `GetVersion` + 1) and reloads their dependants as in section 7, all on the owner thread inside `Recover`, which raises those `Reloaded` events too. Recreation raises the version, so a dependant still on a worker when `Recover` runs is re-queued by section 3's stale-completion rule and loads against the recreated object. A data or I/O failure fails that asset and is logged; recovery continues. A device failure (`Unavailable`, `OutOfMemory`) is returned, and the host treats it as fatal (`docs/design/graphics.md:774`). The GraphicsDevice front end is merged: `RegisterOwner`, `IGpuResourceOwner`, `GetDefaultView` and the `MaxTextureDimension2D` limit are on `main` (`src/BrutalEngine.Graphics/PublicAPI.Unshipped.txt:805`, `:914-916`, `:800`, `:861`).
- **Audio** owns the decoded clip type `AudioClip` (PCM in `INativeAllocator` memory), the streaming source contract and their creation APIs (#281). Assets owns two loaders that call that API:

```csharp
public sealed class AudioClipLoader : IAssetLoader<AudioClip>          // thread-safe
{
    public AudioClipLoader(INativeAllocator allocator);                 // where clip PCM lives; the caller owns it
    public AssetKind Kind { get; }                                      // ACLP
    public AssetLoaderTraits Traits { get; }                            // Worker, Bytes
    public Result<AudioClip> Load(in AssetLoadContext context);
    public void Release(AudioClip asset, AssetReleaseReason reason);    // disposes the clip
}

public sealed class AudioStreamAsset                                   // immutable; thread-safe
{
    public AssetContentSource Content { get; }                         // the encoded stream, stored uncompressed in packs
}

public sealed class AudioStreamLoader : IAssetLoader<AudioStreamAsset> // stateless; thread-safe
{
    public AudioStreamLoader();
    public AssetKind Kind { get; }                                         // ASTM
    public AssetLoaderTraits Traits { get; }                               // Worker, Stream
    public Result<AudioStreamAsset> Load(in AssetLoadContext context);     // keeps context.Content
    public void Release(AudioStreamAsset asset, AssetReleaseReason reason); // no-op; the source closes itself
}
```

- **Clips:** `Load` passes `context.Data` (the cooked clip payload, whose layout #281 defines with its creation API) to Audio's clip creation and returns its `Result<AudioClip>`; `Release` disposes the clip. **Streams:** each playback needs its own decoder state, so the asset is the source, not a decoder: `Load` keeps `context.Content`, and the game creates one Audio streaming source per playback through Audio's API from `Content.OpenRead()`'s stream. What Assets requires of #281's API: clip creation from a `ReadOnlySpan<byte>` and an `INativeAllocator`, callable on any thread, returning `Result<AudioClip>`; disposing a clip on the owner thread while a voice plays it is safe (Audio's rule); a streaming source created over a seekable read-only `Stream` that it disposes, read on Audio's decoder thread. If #281's creation API also needs its engine object, `AudioClipLoader`'s constructor takes it as well; the issue that adds the loaders follows the merged audio note.

## 10. Threading, ownership and allocation

**Threads.** `AssetDatabase` and `AssetGroup` are owner-thread only (the thread that called `Create`, the main thread in a host): **every** member checks `ThreadAffinity.ThrowIfNotCurrentThread` (`src/BrutalEngine.Core/PublicAPI.Unshipped.txt:258`) in every build and throws `WrongThreadException` naming the API, as in Platform and Graphics (stricter than docs/03's debug-only assertion, `docs/03-architecture.md:91`). `Reloaded` is raised on that thread. Workers never call the database; they post results.

| Type | Threads | Ownership | Allocation |
|------|---------|-----------|------------|
| `AssetId`, `AssetKind`, `AssetHandle<T>`, `AssetRef<T>`, `AssetSource`, `AssetPackEntry`, `AssetBudget`, `AssetBudgetUsage`, `AssetStatistics`, `AssetLoaderTraits`, the enums | any (immutable values) | values | none, except `ToString` and `Parse` failures |
| `AssetDatabaseOptions`, `AssetDevelopmentOptions`, `AssetImportRequest`, `ImportedAsset`, `AssetPackFileSystemOptions` | any (immutable; read by the call that takes them) | the caller's | at creation |
| `AssetDatabase` | owner thread | the creator; `Dispose` ends the groups, cancels and joins the workers, releases every object with `DatabaseDisposed` (dependants first), then disposes the device registration | the list below |
| `AssetReloadedEventArgs`, `AssetImportedEventArgs`, `AssetCatalogueChangedEventArgs` | any (immutable) | the handler's, to keep or drop | when raised |
| `AssetGroup` | owner thread | the caller of `CreateGroup`; the database ends it at the latest | at creation; `Load` |
| `AssetLoadContext` | the loader's call only (`ref struct`) | the database's | none |
| `AssetContentSource`, `AssetPack`, `AssetPackFileSystem` | any (thread-safe) | the database's; the caller's (owns its stream); the caller's (owns nothing) | open and reads |
| Loaded objects (`TextureAsset`, `BytesAsset`, `AudioStreamAsset`, `AudioClip`, others' types) | as their type says | the database: released through their loader; the game never disposes them | at load |
| Loaders, the importer | `Load` per traits, `Release` owner thread; importer on workers | the caller's; the database holds them | at load and import |

**Owner-thread allocation.** Steady-state frames allocate nothing in: `ProcessCompletions` with nothing completed, nothing to unload and no reload; `TryGet` (by handle or by reference), `Get`, `GetState`, `GetVersion`, `GetId`, `GetReferenceCount`, `Contains`, `TryGetKind`, `TryResolve`, `TryGetSourcePath` of an asset from a source, `CanLoad`, `CatalogueCount`, `HasLoader`; `AddReference`; `Release` (each asset brings its own entry of the pending-unload list, made when it loads); `Statistics`; a group's counts and its `Dispose`; `GetBudgetUsage`; handle copies and equality; `AssetId` comparison and `TryFormat`. These allocate and belong to load time (Runtime's `MarkFrameNonSteady`, `docs/design/runtime.md:204`): `Create`, `MountPack`, `Load` and `LoadNow` (requests, slot growth), `CreateGroup` and group loads, completions that publish results, unloads that run loader `Release`s, reloads, catalogue changes and their events, `GetCatalogue` and `TryGetSourcePath` making the paths of pack entries, `GetCatalogue` growing its list, failures (their messages). Workers allocate per load (buffers, decoder state, the loader's object); their memory is bounded by section 5.

**Unmanaged memory** is the loaders' own (clip PCM through the `INativeAllocator` given to `AudioClipLoader`; GPU memory through the device). The database's payload buffers are managed arrays, released after each load.

## 11. Failure modes

| Failure | Result |
|---------|--------|
| Unknown id; no loader for its kind; `T` not the kind's type | `Load`/`LoadNow` fail synchronously: `NotFound`, `Unsupported`, `InvalidData`; no reference taken |
| A pack or source file missing or unreadable | The handle `Failed` with the VFS's kind (`NotFound`, `Unavailable`, `Io`); `MountPack`/`AssetPack.Open` fail with it |
| Corrupt pack: bad magic, checksums, offsets, counts, paths, sorting, compression | `AssetPack.Open` fails `InvalidData` naming the field (section 6); a bad entry checksum or stream fails that asset only |
| Newer pack format or texture payload version | `Unsupported`, with the versions in the message |
| Duplicate id across packs or sidecars | `MountPack` fails `InvalidData`; sidecars: `Error` logged, the id fails `InvalidData`; in a pack and a sidecar: the source wins (`Debug`) |
| A sidecar that can't be read, or has no file | `Error` logged, its assets aren't in the catalogue |
| Dependency cycle, or a failed dependency | Every asset on the cycle, and every dependant, `Failed` (`InvalidData`; the dependency's kind) |
| Loader or importer failure | The handle `Failed` with its `Result`'s error; an exception becomes `Unspecified` and is logged with its stack |
| Asset over `MaxAssetBytes`; a `FailLoad` budget exceeded | `Unsupported`; `OutOfMemory` |
| Hot reload fails | Old version kept, `Error` logged, `Reloaded` with `Error` |
| An import fails | The handle `Failed` (first import) or the old version kept (reimport); `Imported` with `Error` |
| Creating a missing `.meta` fails | `Unsupported`: the file is ignored (`Debug`); otherwise `Error` logged and retried at the file's next change |
| Device recreation fails | That asset `Failed`; a device failure is returned to `Recover` (fatal) |
| `Create` fails (`res://` can't be listed or has over 100,000 folders, options) | `Result` failure, nothing started; misuse is an exception; the host treats a failed start as fatal |
| Wrong thread; a stale or default handle, or a none `AssetRef<T>` passed to `Load`; more `Release`s than references, or `AddReference` at count 0; an undefined `AssetPriority` | `WrongThreadException`; `StaleHandleException`, `ArgumentException`; `InvalidOperationException`; `ArgumentOutOfRangeException` |
| A second loader for a kind; `UnregisterLoader` of a kind with no loader, with assets that have handles, or with a cancelled load that hasn't come back; the same pack mounted twice, or `UnmountPack` of a pack with live assets or not mounted; `Get`/`GetError` in the wrong state; `RescanSources` outside development mode; a forbidden call inside an event handler; use after `Dispose` | `InvalidOperationException`; `ObjectDisposedException` |

## 12. Testing

All in `tests/BrutalEngine.Assets.Tests` on Windows and Linux CI, without a GPU except the texture loader's, over Platform's `InMemoryFileSystem` and a fake importer.

- **Unit tests** for every rule: `AssetId` text form (every rejection: braces, whitespace, wrong hyphens, all-zero, upper-case accepted, lower-case written), ordering equal to the text order, canonical bytes against hand-written vectors; `AssetKind` characters each side of every range; the CRC-32 against the published check value; every reader check of section 6 with one row per field and per side of each limit (including a `StoredLength` near 2^64 that would wrap `DataOffset + StoredLength`, unused trailing table bytes and non-zero table-of-contents padding), the version rule (0, 1, 2), and a row proving a rejected pack is never partly opened; database rules (synchronous failures, priorities and raising, the same handle per id, revival before the safe point, staleness after it, cycles, failed dependencies, `LoadNow` stealing and waiting, groups, budgets in both modes, the in-flight bound with an asset larger than it, cancellation at each worker stage, every misuse exception, including `AddReference` at count 0, a pack mounted twice or unmounted when not mounted, each forbidden call from a `Reloaded` handler and an undefined `AssetPriority` below and above the defined values).
- **Pack round trips** through a reference writer in the test project, written from section 6's tables, not from the reader: random entry sets (kinds, sizes 0 and over-sampled boundaries, each compression, dependencies, paths with nesting) written and read back with CsCheck; the worked example's 261 bytes as a committed fixture that must open and read exactly as section 6 says; `TryFind` against a sorted-list model.
- **Reference counts against a model:** CsCheck sequences of `Load`, `AddReference`, `Release`, group loads and disposes, `ProcessCompletions`, source changes and failures, with `WorkerCount = 0`, against a model written separately; after every step each handle's state, count, validity and version, `Statistics` and the loader's release log equal the model's.
- **Hot reload** over `InMemoryFileSystem` with `RescanSources`: a change swaps the object and keeps the handle; dependants reload in order; a failed reload keeps the old version; a moved sidecar keeps the id; an unchanged rewrite (same bytes) doesn't reload. Two in-flight rows, each with `WorkerCount = 1` and a loader or importer held on a gate (waits bounded by the test's token): a dependency swapped while a dependant's `Worker` loader is held, where the dependant's first result is released with `Replaced` and never published, the old dependency object is released only after that, and the dependant ends `Loaded` against the new version; and a source edited while its first import is held, then `RescanSources`, where the asset ends `Loaded` with the edited bytes. Also: an edit between the pre-import hash and the importer's read causes one extra import; an import whose `ReadPaths` grow runs again, and one whose `ReadPaths` grow 4 times fails. One test drives a real `FileSystemWatcher` over a temporary directory, bounded by the test's token, never by sleeps.
- **Editor events and the catalogue:** for one scripted sequence over `InMemoryFileSystem` (a sidecar added, a source without one, a sidecar moved, edited to another kind, deleted, a source changed, a failing import), the exact list of `CatalogueChanged`, `Imported` and `Reloaded` events with their args and order within each `ProcessCompletions`; nothing raised for `Create`'s scan or for a stale import; `CreateMeta` called once for a source without a sidecar at `Create` and once for one added later, `Unsupported` ignored, another failure retried at the next change; `GetCatalogue`, `TryGetSourcePath` and `CanLoad<T>` for loaded and unloaded assets; `UnregisterLoader` refused while an asset of the kind has a handle and accepted after the safe point, then the kind registered again; `HasLoader`.
- **References, paths and constants:** `AssetRef<T>` equality, none and `ToString`; `Load` by reference and by path in both modes (a path with no asset, a path declared by a multi-asset sidecar resolving to its first asset); `TryGet` by reference for each state and for a reference whose kind produces another type, allocating nothing. The constants generator in `tests/BrutalEngine.Generators.Tests`: emitted names for nested directories, digits and punctuation, the extension suffix on a clash, the clash error, multi-asset sidecars, the kind-to-type table and the `AssetId` fallback, the unreadable-`.meta` warning, the `GameAssets` rename, and an incremental run that re-emits nothing when no `.meta` changed.
- **Concurrency:** two and eight workers loading a random graph, with results compared to `WorkerCount = 0`; `AssetPack` reads from several threads at once (a barrier, then concurrent `ReadContent` and `OpenContent` views).
- **Allocation tests** (`GC.GetAllocatedBytesForCurrentThread`, background GC off in the project, as in Core): 1,000 frames of `ProcessCompletions` with nothing to do, every read member of section 10's list, and `AddReference`/`Release` pairs allocate 0 bytes.
- **Fuzz targets** (SharpFuzz, nightly, docs/05's fuzz tier, `docs/05-testing-strategy.md:19`): `AssetPack.Open` plus every `ReadContent`, and the table of contents alone; the corpus is seeded from the reference writer's outputs and the cooker's fixtures. Crashes become regression rows.
- **GPU:** the texture loader against the graphics conformance device on lavapipe in CI and the RTX 2070 SUPER locally (each PR says where it ran): upload and read back texels, and device-loss recovery through the device's fault-injection seam, recreating and reloading dependants, including a dependant held on a worker during `Recover`, which is re-queued and ends `Loaded` against the recreated texture.
- **Cook-to-load round trips** with #283's cooker (ADR-0005): cook fixture sources, mount the pack, load every asset, and compare with a development-mode import of the same sources, byte for byte.
- **Extension points:** a game-defined kind (`levl`, as in Levels of control) registered, loaded on a worker, reloaded after a source change, refused by `UnregisterLoader` while loaded, unregistered after its unload and registered again; an `AssetPackFileSystem` over a custom `IFileSystem` fallback.
- **Architecture:** `BrutalEngine.Assets` joins `tests/BrutalEngine.Architecture.Tests` (layering, binding surface, static state, the ship gate).

Mutation self-checks, for example: compare ids as signed bytes; skip the `DataOffset` alignment rule; accept a decompressed stream longer than `Length`; unload at `Release` instead of at the safe point; skip reloading dependants.

## Levels of control

Every design note names what each level of control offers ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`). For assets:

- **Use.** The Runtime's default database (section 3, Default wiring). Games set `AssetRef<T>` fields in the editor and load by reference, by `GameAssets` constant or by `res://` path (section 1), hold handles, and read objects with `TryGet`. Hot reload in development needs nothing from them.
- **Configure.** `AssetDatabaseOptions` through the Runtime's options hook: workers, the in-flight and per-asset bounds, budgets per kind and the development options (sections 3, 5, 7 and 8); groups for levels; the packs the publish step writes (#283).
- **Extend.** These are level-3 extension points: public API under semver, documented with their contracts, and covered by section 12's tests and the example below.
  - **Custom loaders and asset kinds:** `IAssetLoader<T>`, registered with `RegisterLoader` and removed with `UnregisterLoader` (sections 3 and 4). A game-defined kind has a lower-case letter in its code (section 1), so it never collides with an engine kind. The contract is section 4's: the thread from the traits, the bytes or stream given, `Release` on the owner thread with its reason, allocation allowed. Loaders run when assets load and unload, never once per frame, so ADR-0019's hot-path rule (decision 6) doesn't bind them, and section 4 says they may allocate. Engine modules register their kinds the same way (section 4).
  - **Importers:** `IAssetImporter`, the source-import seam (section 4). Which importers exist, user importers and how they're found are the asset pipeline note's (#283).
  - **Notifications:** `Reloaded`, `Imported` and `CatalogueChanged` for tools and caches (section 7, Editor events).
  - **Where bytes come from:** the database reads through the VFS, so any `IFileSystem` mounted at `res://` (Platform's extension point) serves packs and sources; `AssetPackFileSystem` takes a fallback of any kind.
- **Replace.** Turn the default off and create the database yourself (the module in section 3), or drive the engine without `GameHost` with the same calls. Use `AssetPack` and `AssetPackFileSystem` without a database, or skip Assets and read files through the VFS. Every test in section 12 creates and drives a database without a host, so this level is tested by construction.

A game-defined kind, registered at start-up with `context.Assets.RegisterLoader(new LevelLoader())`:

```csharp
public sealed class LevelData { public required string Name { get; init; } }

public sealed class LevelLoader : IAssetLoader<LevelData>          // stateless, so thread-safe on workers
{
    public AssetKind Kind => AssetKind.FromCode("levl");             // a lower-case letter: a game kind
    public AssetLoaderTraits Traits => default;                      // Worker, Bytes
    public Result<LevelData> Load(in AssetLoadContext context) => new LevelData { Name = Encoding.UTF8.GetString(context.Data) };
    public void Release(LevelData asset, AssetReleaseReason reason) { }   // owns nothing
}
```

## Editor needs

What the editor needs from the database ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2):

- **Asset identity in the Project panel.** The panel lists `GetCatalogue` and keeps up with `CatalogueChanged`: added, created, moved, removed and re-kinded assets, each by id with its source path. Ids never change on a move, so selections and references survive renames. Import errors come from `Imported` (section 7, Editor events); the import settings the inspector shows are #283's.
- **Drag-and-drop references.** An `AssetRef<T>` field's metadata (from the generator, M3) names `T`; the picker and a drop check `CanLoad<T>(id)` and write the id, which the scene saves as its GUID text (section 1). A missing reference shows as missing and keeps its id until the asset returns.
- **Hot reload while playing.** Play runs in the editor's process on the same database, so an edited texture is reimported and swapped while the game plays: handles stay valid, dependants reload, `Reloaded` fires, and a failed reimport keeps the old version (section 7). Nothing pauses play.
- **Several worlds sharing one database.** The editor creates one database for its lifetime and hands it to every world and run it hosts (section 3, Default wiring, point 8): the edit world, each play world, preview views. Each scene instance holds its references through its own group (section 1), so Stop disposes the play world's groups and releases only the play world's references; assets the edit world also uses stay loaded with the same handles. The editor calls `ProcessCompletions` once per editor frame, not once per world, and device recovery happens once for all of them.
- **Game-code reload.** Before game code reloads the editor releases assets of game-defined kinds, lets `ProcessCompletions` unload them, unregisters the game's loaders and registers the new ones after the reload ([ADR-0021](../adr/0021-reload-game-code.md)). Scenes hold ids, not handles, so they resolve again afterwards.

## 13. Issue split

Every row is counted the same way: source with every XML doc section, in units measured on `main`; one `PublicAPI.Unshipped.txt` line per public type and member, the compiler-generated members of records and structs included (`Entity` has 15); tests at the measured ratio of the row's closest analogue on `main`, plus any fixed part the row names. Project scaffolding has no tests of its own.

| Unit | Lines | Measured on `main` |
|------|------:|--------------------|
| `D`: a data member (property, factory, small method) | 13 | `src/BrutalEngine.Platform/Vfs/VfsPath.cs`: 188 for 14 members |
| `L`: a member with an algorithm or I/O behind it | 24 | `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`: 291 for 12 members |
| `R`: one behaviour or format rule | 24 | `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs`: 307 for its 13 failure kinds |
| `C`: one checked field or limit, with its message | 20 | `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`: 565 for 29 checks |
| `V`: a positional record struct of up to 4 fields | 35 | `src/BrutalEngine.Platform/MouseWheelData.cs`: 35 |
| `E`*n*: an enum of *n* members | 11 + 4*n* | `src/BrutalEngine.Platform/MouseButton.cs`: 35 for 6 members |
| `ID`: a value struct with equality, hash, `ToString` and operators | 105 | `src/BrutalEngine.World/Entity.cs`: 105 |
| `GP`: a generator's incremental pipeline | 53 | `src/BrutalEngine.Generators/ComponentGenerator.cs`: 53 |
| `GM`: a generator's model and its checks | 177 | `src/BrutalEngine.Generators/ComponentModel.cs`: 177 |
| `GE`: a generator's emitter | 72 | `src/BrutalEngine.Generators/ComponentEmitter.cs`: 72 |
| `S`: project scaffolding | 35 | `src/BrutalEngine.Platform/BrutalEngine.Platform.csproj`: 11 and `tests/BrutalEngine.Platform.Tests/BrutalEngine.Platform.Tests.csproj`: 17, plus `PublicAPI.Shipped.txt`, the solution line, the Architecture.Tests reference and CHANGELOG, about 7 |

| Tests | Ratio or lines | Measured on `main` |
|-------|---------------:|--------------------|
| Values and parsing | 1.6 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathTests.cs` 597 and `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` 204, for the 495 of `src/BrutalEngine.Platform/Vfs/VfsPath.cs` and `src/BrutalEngine.Platform/Vfs/VfsPathParser.cs` (`tests/BrutalEngine.World.Tests/EntityTests.cs` is 135 for `Entity.cs`'s 105) |
| Checks | 1.6 × src | `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.cs` 390, `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Textures.cs` 273 and `tests/BrutalEngine.Graphics.Tests/CopyValidatorTests.Writes.cs` 258, for `src/BrutalEngine.Graphics/Validation/CopyValidator.cs`'s 565 |
| Stateful services | 1.5 × src | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemTests.cs` 438, for `src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs`'s 291 |
| File systems | 2.3 × src | `tests/BrutalEngine.Platform.Tests/Vfs/InMemoryFileSystemTests.cs` 786, for `src/BrutalEngine.Platform/Vfs/InMemoryFileSystem.cs`'s 346 |
| Generators | 1.8 × src | `tests/BrutalEngine.Generators.Tests/ComponentGeneratorTests.cs` 363 and `tests/BrutalEngine.Generators.Tests/ComponentDiagnosticTests.cs` 181, for the 302 of `src/BrutalEngine.Generators/ComponentGenerator.cs`, `src/BrutalEngine.Generators/ComponentModel.cs` and `src/BrutalEngine.Generators/ComponentEmitter.cs` |
| `M`: a reference-model property test | 358 | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemModelTests.cs` |
| `K`: a concurrency test class | 156 | `tests/BrutalEngine.Platform.Tests/Vfs/VirtualFileSystemConcurrencyTests.cs` |
| `P`: a round-trip property test class | 204 | `tests/BrutalEngine.Platform.Tests/Vfs/VfsPathPropertyTests.cs` |
| `W`: the test-side pack reference writer | 160 | no analogue: 8 `C` (the header, entries, both tables, padding, three compressions) |

In the Scope column each term is its lines, then its unit in parentheses; Src is their sum; "Tests from" is the row's ratio times its source without scaffolding, plus any fixed part; Counted is Src + API + Tests. The issues share one project and one `PublicAPI.Unshipped.txt`, so they run one at a time in this order unless noted. Every row is under the ~800-line PR cap, and most land at 400-600.

| Issue | Blocked by | Scope: lines (unit) | Src | API | Tests from | Tests | Counted |
|-------|------------|---------------------|----:|----:|------------|------:|--------:|
| A1 feat(assets): add the Assets project with asset ids | this note | project scaffolding 35 (S); `AssetId`'s shell: `IsNone`, equality, hash, `ToString`, `==`, `!=` 105 (ID); `NewId`, `FromGuid`, `ToGuid`, `ReadBytes`, `WriteBytes` 65 (5 D); `CompareTo` and the four comparison operators 24 (L); the canonical-byte order 24 (R) | 253 | 19 | 1.6 × 218 | 349 | 621 |
| A2 feat(assets): parse and format asset ids | A1 | `Parse`, `TryParse` 48 (2 L); `TryFormat` twice and `ToString(format, provider)` 72 (3 L); rules 96 (4 R: the 36-character shape, hexadecimal in either case, the all-zero id, format strings) | 216 | 5 | 1.6 × 216 | 346 | 567 |
| A3 feat(assets): add asset kinds | A1 | `AssetKind`'s shell: `Value`, `IsDefault`, equality, hash, `ToString`, `==`, `!=` 104 (8 D); `FromCode`, `TryFromCode`, `FromValue` 72 (3 L); `Texture`, `Bytes`, `AudioClip`, `AudioStream` 52 (4 D); the character rule 24 (R) | 252 | 17 | 1.6 × 252 | 403 | 672 |
| A4 feat(assets): open packs and check their headers | A1 | `Crc32` (internal) 48 (L + R); `AssetPack.Open` twice 48 (2 L); `Name`, `EntryCount`, `Dispose` 39 (3 D); header checks 100 (5 C: seekable and long enough, magic, versions, `HeaderCrc32`, flags and reserved bytes) | 235 | 6 | 1.6 × 235 | 376 | 617 |
| A5 feat(assets): check the pack table of contents | A4 | reading the table 24 (L); checks 160 (8 C: `FileLength`, three count limits, `TocEnd`, `DataStart`, `TocCrc32`, the padding) | 184 | 0 | 1.6 × 184 + W 160 | 454 | 638 |
| A6 feat(assets): check pack entries | A5 | `AssetPackEntry` 78 (6 D); `PackCompression` 23 (E3); `GetEntry` 13 (D); checks 120 (6 C: ids ascending, the all-zero id, kind characters, compression, reserved bytes, the two length limits) | 234 | 25 | 1.6 × 234 | 374 | 633 |
| A7 feat(assets): check pack data ranges and dependencies | A6 | `GetDependencies` 13 (D); `TryFind` 24 (L); checks 160 (8 C: `DataOffset`, the end check, stored and uncompressed lengths, empty entries, `FirstDependency`, dependency order and uniqueness, own and all-zero ids, the last entry's end) | 197 | 2 | 1.6 × 197 | 315 | 514 |
| A8 feat(assets): check pack paths | A7 | `TryFindPath` and the path index 48 (2 L); checks 140 (7 C: `PathOffset`, the 1,024-byte limit, UTF-8, normalisation, uniqueness, directory prefixes, the table totals) | 188 | 1 | 1.6 × 188 | 301 | 490 |
| A9 feat(assets): read pack contents | A8 | `ReadContent` 24 (L); checks 80 (4 C: the destination length, `DataCrc32`, Deflate's exact length, Brotli's exact length) | 104 | 1 | 1.6 × 104 + P 204 | 370 | 475 |
| A10 feat(assets): open streamed pack views | A9 | `OpenContent` and its view stream 48 (2 L); the chunked stream lock 24 (L); checks 40 (2 C: compressed entries, use after `Dispose`) | 112 | 1 | 1.6 × 112 + K 156 | 335 | 448 |
| A11 feat(assets): add the pack file system | A10 | `AssetPackFileSystem.Create` 24 (L); `AssetPackFileSystemOptions` 26 (2 D); `IsReadOnly` 13 (D); the three writes 39 (3 D); rules 48 (2 R: implied directories, conflicts across packs) | 150 | 21 | 2.3 × 150 | 345 | 516 |
| A12 feat(assets): read packs through the file system | A11 | `GetEntryKind`, `ReadAllBytes`, `OpenRead`, `List` 96 (4 L); rules 48 (2 R: the fallback, merged listings) | 144 | 4 | 2.3 × 144 | 331 | 479 |
| A13 feat(assets): add asset handles and loader enums | A3 | `AssetHandle<T>` 105 (ID); `AssetState` 23 (E3); `AssetLoadThread`, `AssetContentMode` 38 (2 E2); `AssetReleaseReason` 27 (E4) | 193 | 24 | 1.6 × 193 | 309 | 526 |
| A14 feat(assets): add the loader contract | A13 | `IAssetLoader<T>` 52 (4 D); `AssetLoaderTraits` 39 (3 D); `AssetLoadContext`'s properties 91 (7 D); `GetDependency`, `GetDependencyHandle` 48 (2 L) | 230 | 29 | 1.6 × 230 | 368 | 627 |
| A15 feat(assets): add content sources and the bytes loader | A14, A10 | `AssetContentSource` 37 (D + L); its released-asset rule 24 (R); `BytesAsset` 13 (D); `BytesLoader` 65 (5 D) | 139 | 11 | 1.6 × 139 | 222 | 372 |
| A16 feat(assets): create and dispose the asset database | A15 | `AssetDatabaseOptions` with `Files`, `Logger`, `WorkerCount`, `MaxInFlightBytes`, `MaxAssetBytes` 65 (5 D); their validation 24 (R); `Create`, `Dispose`, `RegisterLoader` 72 (3 L); `IsDevelopmentMode` 13 (D); rules 48 (2 R: one loader per kind, the owner-thread check) | 222 | 23 | 1.5 × 222 | 333 | 578 |
| A17 feat(assets): mount packs into the catalogue | A16, A8 | `MountPack`, `UnmountPack` 48 (2 L); `Contains`, `TryGetKind` 26 (2 D); rules 72 (3 R: ids in two packs, a pack mounted twice or not mounted, unmounting with live assets) | 146 | 4 | 1.5 × 146 | 219 | 369 |
| A18 feat(assets): load assets synchronously | A17, A9 | `LoadNow` 24 (L); the synchronous failures 24 (R); `GetState`, `TryGet`, `Get`, `GetError`, `GetId` 65 (5 D); `ProcessCompletions` with unloads only 24 (L) | 137 | 7 | 1.5 × 137 | 206 | 350 |
| A19 feat(assets): count references and unload at safe points | A18 | `AddReference`, `Release` 48 (2 L); `GetReferenceCount`, `GetVersion` 26 (2 D); rules 96 (4 R: revival before the safe point, staleness after it, `AddReference` at count 0, unload order) | 170 | 4 | 1.5 × 170 | 255 | 429 |
| A20 feat(assets): load dependencies and reject cycles | A19 | the dependency walk 24 (L); rules 72 (3 R: references owned by the dependant, cycles, failed dependencies) | 96 | 0 | 1.5 × 96 + M 358 | 502 | 598 |
| A21 feat(assets): load assets on workers | A20 | `Load` 24 (L); `AssetPriority` 23 (E3); the workers and the completion queue 48 (2 L); `ProcessCompletions` in full 24 (L); rules 96 (4 R: order within a priority, `WorkerCount = 0`, `OwnerThread` loaders, undefined priorities) | 215 | 5 | 1.5 × 215 | 322 | 542 |
| A22 feat(assets): raise priorities, cancel loads and re-queue stale ones | A21 | rules 120 (5 R: raising and inheriting priorities, cancellation at each stage, `LoadNow` stealing and waiting, stale completions, replaced objects kept for in-flight requests) | 120 | 0 | 1.5 × 120 + K 156 | 336 | 456 |
| A23 feat(assets): bound in-flight bytes and report statistics | A22 | the in-flight bound 24 (R); `AssetStatistics` 91 (7 D); `Statistics` 13 (D); the zero-allocation rule 24 (R) | 152 | 23 | 1.5 × 152 | 228 | 403 |
| A24 feat(assets): add load groups | A23 | `CreateGroup` 24 (L); `AssetGroup`'s `Name`, `Count`, `LoadedCount`, `FailedCount`, `IsComplete` 65 (5 D); its `Load`, `Dispose` 48 (2 L); rules 48 (2 R: one reference per id, groups disposed with the database) | 185 | 9 | 1.5 × 185 | 278 | 472 |
| A25 feat(assets): add memory budgets | A23 | `AssetBudget` 35 (V); `AssetBudgetAction` 19 (E2); `AssetBudgetUsage` 52 (4 D); `Budgets` 13 (D); `GetBudgetUsage` 24 (L); rules 72 (3 R: `Warn` once per crossing, `FailLoad` at dispatch and completion, one budget per kind) | 215 | 38 | 1.5 × 215 | 322 | 575 |
| A26 feat(assets): add the import seam | A3 | `IAssetImporter` 26 (2 D); `AssetSource` 35 (V); `AssetImportRequest` 52 (4 D); `ImportedAsset` 39 (3 D) | 152 | 49 | 1.6 × 152 | 243 | 444 |
| A27 feat(assets): load source assets in development mode | A26, A21 | `Importer` 13 (D); the `res://` scan 24 (L); `TryResolve` 24 (L); imports on workers 24 (L); rules 96 (4 R: duplicate sidecars, sources without sidecars, sources shadowing pack entries, `MaxAssetBytes` on imports) | 181 | 3 | 1.5 × 181 | 272 | 456 |
| A28 feat(assets): detect changed sources | A27 | `AssetDevelopmentOptions` 26 (2 D); `Development` 13 (D); `RescanSources` 24 (L); the watcher 24 (L); rules 120 (5 R: the debounce, the bounded path set and full rescans, the hashed bytes and repeated imports, change generations, deleted sources and moved sidecars) | 207 | 15 | 1.5 × 207 | 310 | 532 |
| A29 feat(assets): swap reloaded assets | A28 | the swap 24 (L); `Reloaded` 13 (D); `AssetReloadedEventArgs` 52 (4 D); `AssetReloadReason` 23 (E3); rules 120 (5 R: changed dependency lists, dependant reloads, failed reloads keeping the old version, changes to assets still loading, `Reloaded` handlers) | 232 | 10 | 1.5 × 232 | 348 | 590 |
| A30 feat(assets): read cooked texture payloads | A3 | payload checks 120 (6 C: version, format, width, height, reserved bytes, exact length); `TextureAsset` 65 (5 D) | 185 | 6 | 1.6 × 185 | 296 | 487 |
| A31 feat(assets): load textures | A30, A21; the GraphicsDevice front end on `main` | `Graphics` 13 (D); `TextureLoader`'s constructor, `Kind`, `Traits` 39 (3 D); its `Load`, `Release` 48 (2 L); the device size check 24 (R); the device-owner registration 24 (L) | 148 | 8 | 1.5 × 148 | 222 | 378 |
| A32 feat(assets): recreate textures after device loss | A31 | `OnDeviceLost`, `OnDeviceRecreated` 48 (2 L); rules 72 (3 R: recreation order with dependants, data failures against device failures, dependants in flight during `Recover`) | 120 | 0 | 1.5 × 120 | 180 | 300 |
| A33 feat(assets): load audio clips and streams | A21; #281 merged and Audio's clip and stream APIs on `main` | `AudioClipLoader` 87 (3 D + 2 L); `AudioStreamAsset` 13 (D); `AudioStreamLoader` 87 (3 D + 2 L) | 187 | 14 | 1.5 × 187 | 280 | 481 |
| A34 test(assets): fuzz the pack reader | A10 | the fuzz project 35 (S); SharpFuzz targets for `AssetPack.Open` with every `ReadContent`, and the table of contents alone 48 (2 L); the corpus seeding 24 (L); the nightly job 24 (L) | 131 | 0 | 1.5 × 96 | 144 | 275 |
| A35 feat(assets): add asset references | A24 | `AssetRef<T>` 105 (ID); `Load` and `TryGet` by reference 48 (2 L); the group's `Load` by reference 24 (L); rules 48 (2 R: a none reference passed to `Load`, a reference whose kind produces another type) | 225 | 13 | 1.6 × 225 | 360 | 598 |
| A36 feat(assets): look up paths, query the catalogue and remove loaders | A27 | `Load` by path 24 (L); `TryResolve` over pack paths 24 (L); `TryGetSourcePath`, `CatalogueCount` 26 (2 D); `GetCatalogue`, `CanLoad` 48 (2 L); `UnregisterLoader`, `HasLoader` 37 (L + D); rules 96 (4 R: a path names the first declared asset, pack entries without a path, unregistering while an asset of the kind has a handle, registering a kind again) | 255 | 7 | 1.5 × 255 | 382 | 644 |
| A37 feat(assets): raise import and catalogue events | A29, A36 | `Imported`, `CatalogueChanged` 26 (2 D); `AssetImportedEventArgs` 65 (5 D); `AssetCatalogueChangedEventArgs` 65 (5 D); `AssetCatalogueChange` 31 (E5); rules 72 (3 R: the order within a call, nothing raised for `Create`'s scan or stale imports, the handler rules) | 259 | 20 | 1.5 × 259 | 388 | 667 |
| A38 feat(assets): create missing sidecars in development mode | A37; #283's `CreateMeta` in `BrutalEngine.Importers` for the end-to-end row | `CreateMeta` 13 (D); calls from the scan and from the change handling 48 (2 L); rules 72 (3 R: `Unsupported` files ignored, other failures retried at the next change, `MetaCreated` raised) | 133 | 1 | 1.5 × 133 | 200 | 334 |
| A39 feat(generators): read asset sidecars into a model | A35 | the pipeline 53 (GP); the model 177 (GM); identifiers from path segments 24 (R); an unreadable `.meta` 20 (C) | 274 | 0 | 1.8 × 274 | 493 | 767 |
| A40 feat(generators): emit typed asset constants | A39 | the emitter 72 (GE); rules 72 (3 R: clashes and extension suffixes, multi-asset sidecars, the kind-to-type table); a remaining clash 20 (C); the Assets package's `buildTransitive` props 13 (D) | 177 | 0 | 1.8 × 177 | 319 | 496 |

Rows below 400 are kept where merging two would pass 600: A15 (with A16, 950), A17 and A18 (719 together), A31 and A32 (678; recovery is verified through the device's fault-injection seam on lavapipe and the RTX 2070 SUPER, so it stays a separate review), and A38 (with A37, 1,001). A34 adds SharpFuzz, which isn't in `Directory.Packages.props` yet (a new dependency needs the maintainer's approval), and a nightly job, so it stays apart too. The rows come to about 20,400 counted lines. A39 and A40 change `BrutalEngine.Generators` and its tests (the generator list that `PackLayoutTests` pins, section 1). The Runtime's default wiring (section 3) is a Runtime issue drafted from the runtime note's revision, blocked by A16, A31, A33 and A36; it isn't in this split. The `Rendering2D -> Assets`, `Text -> Assets` and `Input -> Assets` edges are added by those modules' first loader issues (Input's is the input note's `InputMapLoader` issue), each blocked by A14 and A16. The Release check of section 7 is part of the M2 sample game's issue, blocked by #283's packaging. Each issue's CHANGELOG entry goes under `## [Unreleased]`.

## Consistency with ADR-0005 and Architecture 3.13

| They say | This note | Why |
|----------|-----------|-----|
| "Asset decoding" runs on job workers (docs/03 3.2, `docs/03-architecture.md:86`) | Decoding runs on the database's own workers | The engine has no job system yet; a worker pool can be swapped for jobs behind the same API |
| Thread checks "asserted in debug builds" (3.2) | Checked in every build | As in Platform and Graphics |
| "Dependants are notified" (3.13) | Dependants are loaded again, then `Reloaded` is raised for them | A loader may have copied values out of the dependency |
| Packs mounted at `res://` (`docs/03-architecture.md:134`) | Step 90 remounts `res://` as an `AssetPackFileSystem` over the packs, with the application directory as its fallback | The VFS mounts one file system per scheme, and loose files beside the packs stay readable |

Every ADR-0005 rule holds: the cooker writes versioned packs, development builds import in-process through the same importers, identity is a GUID in `.meta` sidecars, cook-to-load round trips and pack fuzzing are tested (section 12). Nothing here deviates from an ADR.

**Layer edges this note needs:** none for Assets itself (Core, Platform, Graphics and Audio are lower layers). Three listed same-layer edges come with their modules, each added to `EngineLayers` and to the table in [architecture tests](architecture-tests.md#the-layer-map) by the first issue that needs it (Rendering2D → Assets is there already, because a sprite region names its member image by `AssetId`):

| Edge | Reason |
|------|--------|
| Rendering2D → Assets | Rendering2D provides its atlas loader (kind `ATLS`, section 1); the host or game registers it |
| Text → Assets | Text provides its font loader (kind `FONT`); the host or game registers it |
| Input → Assets | Input provides its input-map loader (the input note, section 9); the host or game registers it |

## Not verified

- The note is design only; nothing in it has run. The worked pack example was produced and checked by a scratch reference writer and reader written from section 6, outside the repository.
- Platform's `DirectoryFileSystem` and the `GraphicsDevice` front end are merged; this note relies on their documented contracts and hasn't run against them.
- That the BCL's Deflate and Brotli encoders give identical bytes on Windows and Linux for the same runtime version: the reader doesn't depend on it, the cooker's determinism does (#283).
- `FileSystemWatcher` behaviour (inotify watch limits on Linux, buffer overflows on Windows) is taken from its documentation; the rescan fallback doesn't depend on it, and A28 tests a real watcher on both CI OSes.
- Audio's creation APIs don't exist yet (#281); section 9 states what Assets requires of them.
- The Runtime requirements in section 3 (Default wiring) aren't in the runtime note yet; its revision names the members. The generated constants read #283's `.meta` schema, which that note defines.
