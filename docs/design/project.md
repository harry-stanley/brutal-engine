# Design: game projects (`brutal.project.json`, `GameProject`)

## Purpose

A BrutalEngine game project is a folder that the editor opens and that .NET builds, runs, tests and publishes on its own ([ADR-0020](../adr/0020-editor-before-1-0.md), decision 1). This note defines that folder: its layout and who owns each part, the project file `brutal.project.json`, the kinds of file a project holds and which are committed, and `GameProject`, the entry point that reads the project file and runs the game the same way under `dotnet run`, inside the editor and as a published NativeAOT build. The roadmap puts the project file and its entry point in M2 ([Roadmap, M2](../09-roadmap.md#m2-2d-essentials-03)); the editor that opens projects is M4.

Today a game starts by building `EngineOptions` in code and calling `GameHost.Execute(game, options)` (`samples/HelloWindow/Program.cs:23`, `samples/SpriteStress/Program.cs:38`); the runtime note defines that host, its options and the player's `user://engine.json` ([runtime note, section 1](runtime.md#1-entry-points)). Nothing in `src`, `tests`, `samples` or `tools` mentions `brutal.project.json` or `GameProject` yet, and there is no `templates/` folder. `GameProject` is a layer over `GameHost`, not a replacement: everything it does, a game can do in code ([ADR-0019](../adr/0019-levels-of-control.md), decision 1, and the [Levels of control](#levels-of-control) section).

Related notes own the formats this note only places: the asset database and asset ids ([asset database note](assets.md)), `.meta` sidecars, importers and the cooker (#283, open), publishing and the `dotnet new brutalgame` template (#292, open), input maps (#280, open), and the text scene format (M3, [ADR-0022](../adr/0022-text-scenes.md)). Where this note depends on one of them, it names the dependency; it never redefines their formats.

Merging this note approves the project layout, the version 1 schema of `brutal.project.json` and the `GameProject` API; the code issues are drafted from the [Issue split](#issue-split).

## 1. Layout

```
MyGame/
  MyGame.csproj            the game: a plain .NET project referencing the BrutalEngine package
  Program.cs               one line: return GameProject.Run<MyGame>(args);
  brutal.project.json      project settings (section 2)
  Scripts/                 game C#, in any folder structure (the csproj compiles every .cs outside the folders below)
  Editor/                  optional: editor extensions, Editor/MyGame.Editor.csproj (section 5)
  Tests/                   optional: Tests/MyGame.Tests.csproj (section 5); the template writes it from M3
  Assets/                  source assets with their .meta sidecars; scenes, prefabs, input maps and other authored data
  .brutal/                 editor and cooker state, never committed
  .gitignore               written by the template (section 3)
  .gitattributes           written by the template (section 3)
  README.md                written by the template: how to run, test and publish the game
```

`Assets/` is capitalised like the other folders a .NET project shows in an IDE (`Scripts/`, `Editor/`, `Tests/`; [Architecture 3.24](../03-architecture.md#324-the-editor) already names the `Editor/` folder). Names are case-sensitive on Linux, so the engine and its tools use exactly these spellings; Architecture 3.13, the platform note's mount table and the asset database note use them too.

### Who owns what

| Path | Required | Created by | Written by | Committed |
|------|----------|------------|------------|-----------|
| `<Name>.csproj` | yes: exactly one `.csproj` beside `brutal.project.json` | template, or the user | the user (IDE) | yes |
| `Program.cs` | yes (any file holding `Main`) | template | the user, rarely | yes |
| `brutal.project.json` | for `GameProject` and the editor; not for a game that calls `GameHost` itself | template, or the editor's New project | the editor's Project Settings and Build windows, or the user by hand | yes |
| `Scripts/` | no: any folder outside the reserved ones holds game code | template | the user (IDE) | yes |
| `Editor/` | no | the user, or the editor when the first extension is added | the user (IDE) | yes |
| `Tests/` | no | the user; the template from M3, with the testing package | the user (IDE) | yes |
| `Assets/` | no: a project without assets is valid | template | the user and external tools (sources); the editor (scenes, prefabs, authored data); the editor, `brutal-cook` (per #283, open) and the development runtime (`.meta`, [asset database note, section 7](assets.md#7-development-mode)) | yes |
| `.brutal/` | no | its first writer | the editor and `brutal-cook`, each in its own subfolder | never |
| `.gitignore`, `.gitattributes`, `README.md` | no | template | the user | yes |

- **Reserved names.** `Editor/`, `Tests/`, `.brutal/`, `bin/` and `obj/` at the project root are never part of the game assembly. Runtime's MSBuild props (the file that already carries the development-build switch, `src/BrutalEngine.Runtime/build/BrutalEngine.Runtime.props:19-21`) add `Editor/**`, `Tests/**` and `.brutal/**` to `DefaultItemExcludes` for a project that has `brutal.project.json` beside it, so the template's csproj stays two lines long and `Scripts/` isn't special: game code can live in any other folder, `Assets/` included.
- **Input maps as additional files.** For the same projects, the props list every `*.inputmap.json` under the assets folder as an `AdditionalFiles` item, so the source generator can emit typed action ids from them (per #280, open: the generator reads each `*.inputmap.json` the game project lists as an additional file). The assets folder is one MSBuild setting, `$(BrutalEngineAssetsDirectory)`, which the Assets package's props already use to add the `.meta` files as `AdditionalFiles` ([asset database note, references from scenes and code](assets.md#references-from-scenes-and-code)); its default is `Assets/`, and every props item and tool that needs the folder reads that property, so they can't diverge. A project that keeps input maps elsewhere lists them itself.
- **`.brutal/` subfolders.** `.brutal/editor/` (window layout, selection, thumbnails), `.brutal/autosave/` (the editor's crash recovery, [Architecture 3.24](../03-architecture.md#324-the-editor)), `.brutal/cook/` (the cooker's incremental cache when the editor runs it; #283's `--cache` option), `.brutal/logs/` (the editor's logs). Everything in `.brutal/` can be deleted with the editor closed: it is rebuilt, and only unrecovered autosaves are lost. A tool that needs a new subfolder adds it to this list in its own note.
- **No solution file at the root.** For a folder holding a solution file and a single project file with the same name, the solution is built by a plain `dotnet build`; MSB1011 is raised when the one project and the one solution have different names, or when there are several project files and no solution ([MSB1011](https://learn.microsoft.com/visualstudio/msbuild/errors/msb1011), from Microsoft's documentation; not run for this note). So a same-named `MyGame.slnx` listing the three projects would make a plain `dotnet build` build the `Editor/` and `Tests/` projects too, slowing the inner loop and failing the game's build on a broken test, and a project renamed without its solution would hit MSB1011. The template therefore writes none: `dotnet run`, `dotnet build` and `dotnet publish` from the root act on the game alone, and tests run with `dotnet test Tests`. IDEs open the csproj, or the folder; a user who wants a solution adds one with a different name in a folder of its own.

### Finding the project root

The project root is the folder holding `brutal.project.json`. `GameProject` never searches upward from the working directory: `dotnet run` keeps the caller's working directory, and IDEs and the editor each choose their own, so it doesn't identify the project. The first rule that applies wins:

| Order | Source | Development build | Release build |
|-------|--------|-------------------|---------------|
| 1 | `--project <dir>` on the command line, fully qualified | yes | no: rejected as a usage error (exit 64) before the file is read ([section 4](#4-gameprojectrun), step 1) |
| 2 | `GameProjectOptions.ProjectDirectory` (code, fully qualified) | yes | yes |
| 3 | The build's project directory: Runtime's props add `[assembly: AssemblyMetadata("BrutalEngine.ProjectDirectory", "$(MSBuildProjectDirectory)")]` to a project that has `brutal.project.json` beside it, in every configuration but `Release`. `GameProject` reads it from the game type's assembly, and uses it only when that directory exists | yes | no: never compiled in, so no developer path ships in a release build |
| 4 | `AppContext.BaseDirectory`, the folder holding the executable | yes | yes |

"Development build" is `RuntimeFeatures.IsDevelopmentBuild` (`src/BrutalEngine.Runtime/RuntimeFeatures.cs:38-39`; [runtime note, section 9](runtime.md#9-the-debug-overlay)). "Fully qualified" has the runtime note's meaning (`Path.IsPathFullyQualified`), and breaking it is a usage error, as for `--user-data`. The three ways a project runs:

- **`dotnet run`** (a Debug build): rule 3 finds the folder the csproj is in, wherever the command was started; `--project` overrides it, for a build run from elsewhere.
- **Inside the editor:** the editor opened the folder, so it knows the root and calls `ProjectFile.Load` itself; `Main` doesn't run ([section 4](#inside-the-editor)).
- **Published:** rule 4. The publish targets (#292, open) copy `brutal.project.json` next to the executable; the cooked content is there too.

## 2. The project file

`brutal.project.json` holds what a project decides once and the editor edits: identity, the engine version, window, graphics and loop defaults, the default input map, the build targets. It is the developer's file, so it is strict, unlike `engine.json`, which is the player's and never stops a game ([runtime note, section 1](runtime.md#1-entry-points), "Config file"). It is JSON as [ADR-0022](../adr/0022-text-scenes.md) decision 7 requires for project settings, with the same fixed-layout rules as scenes.

### Schema

Version 1, the M2 format. Keys are camelCase; groups are nested objects. A key that is absent takes its default; `null` is only valid where the table says so.

| Key | Type | Default | Valid values | Sets |
|-----|------|---------|--------------|------|
| `formatVersion` | integer | required | 1 to this engine's `ProjectFile.CurrentFormatVersion` (versions below) | |
| `name` | string | required | `[A-Za-z0-9 ._-]{1,64}`, the rule of `EngineOptions.Application` (`src/BrutalEngine.Runtime/EngineOptions.cs:48`) | `Application`; the default window title; with `organization`, the player's user data folder |
| `organization` | string | required | the same rule (`src/BrutalEngine.Runtime/EngineOptions.cs:42`) | `Organization` |
| `version` | string or null | null | 1 to 64 characters, none a control character | `ApplicationVersion`; null: `CreateEngineOptions` leaves it null and `GameProject` (or the editor) fills it with the informational version of the game type's assembly, because the runtime's default, the entry assembly's (`src/BrutalEngine.Runtime/EngineOptions.cs:50-54`), is the editor inside the editor |
| `engineVersion` | string | required | a SemVer 2.0 version, e.g. `"0.3.0"` | the engine-version check below |
| `window.title` | string or null | null | 1 to 256 characters, none a control character | `Window.Title`; null: `name` |
| `window.size` | string | `"1280x720"` | `"<w>x<h>"`, each side 1 to 16384: the token `engine.json` and `--size` take | `Window.ContentSize` |
| `window.mode` | string | `"windowed"` | `"windowed"` or `"borderless"`, the `engine.json` tokens (`src/BrutalEngine.Runtime/Internal/Config/ConfigKeys.cs:62`) | `Window.Mode` |
| `window.resizable` | boolean | `true` | | `Window.Resizable` |
| `graphics.presentMode` | string | `"fifo"` | `"fifo"`, `"fifo-relaxed"`, `"mailbox"`, `"immediate"`, the `engine.json` tokens (`src/BrutalEngine.Runtime/Internal/Config/ConfigKeys.cs:73-76`) | `Graphics.PresentMode` |
| `graphics.framesInFlight` | integer | 2 | 1 to 3 | `Graphics.FramesInFlight` |
| `loop.fixedUpdateRate` | integer | 60 | 1 to 1000 (`src/BrutalEngine.Runtime/FrameLoopOptions.cs:12-13`) | `Loop.FixedUpdateRate` |
| `input.defaultMap` | string or null | null | a `res://` path (`VfsPath.TryParse` succeeds and the scheme is `res`) | `Input.MapPath`: the input map the default Input module loads (below) |
| `build.targets` | array of strings | `["win-x64", "linux-x64"]` | 1 to 3 unique RIDs from `win-x64`, `linux-x64`, `osx-arm64` | the editor's Build window; nothing at run time |

The defaults are `EngineOptions`' own (`src/BrutalEngine.Platform/WindowOptions.cs:39`, `:49`, `:52`; `src/BrutalEngine.Runtime/GraphicsSettings.cs:31`, `:34`), so an absent key changes nothing. Offering `osx-arm64` as a build target claims nothing about it: macOS is best-effort and unverified ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)), and the Build window says so.

A complete file, as the canonical writer lays it out (defaults omitted):

```json
{
  "formatVersion": 1,
  "name": "Rocket",
  "organization": "Acme",
  "engineVersion": "0.3.0",
  "window": {
    "size": "640x360"
  },
  "input": {
    "defaultMap": "res://Input/game.inputmap.json"
  }
}
```

Version 1 has no start scene: scenes arrive in M3 ([Roadmap, M3](../09-roadmap.md#m3-editor-foundations-04)). Version 2 adds `startScene` (string or null, default null; a `res://` path to a scene asset) with them, as the first migration (below).

**Decision (recorded with #704): two more keys wait for version 2.** `renderLayers`, the [2D renderer note's](rendering2d.md#1-public-types) layer names (an array of 1 to 64 unique names, default `["Default"]`), and `audio.mixerSetup` (string or null, default null; a `res://` path to a `*.audiomixer.json` file, which sets `Audio.MixerSetup`, [runtime note, options](runtime.md#options)) arrive in M3 with `startScene`, in the same format version and the same migration, so the file changes format once. M2 games name their render layers in code and set the mixer setup from their game type's `Configure` hook ([publishing note, section 9](publishing.md#9-the-template)). Physics layers, listed for the project file in early plans, have no owning note yet; their owner adds them as a new format version, never as an unversioned key.

```csharp
namespace BrutalEngine.Runtime;

public sealed record ProjectSettings                      // the file's content, in memory; immutable, thread-safe
{
    public required string Name { get; init; }
    public required string Organization { get; init; }
    public string? Version { get; init; }
    public required string EngineVersion { get; init; }   // SemVer 2.0 text, kept as written
    public WindowOptions Window { get; init; } = new();   // only Title, ContentSize, Mode and Resizable are in the file
    public GraphicsSettings Graphics { get; init; } = new();   // only PresentMode and FramesInFlight are in the file
    public FrameLoopOptions Loop { get; init; } = new();  // only FixedUpdateRate is in the file
    public VfsPath? DefaultInputMap { get; init; }
    public IReadOnlyList<string> BuildTargets { get; init; } = ["win-x64", "linux-x64"];
    public EngineOptions CreateEngineOptions(IReadOnlyList<string> commandLine, string? contentDirectory);
}

public static class ProjectFile
{
    public const string FileName = "brutal.project.json";
    public const int CurrentFormatVersion = 1;            // 2 once startScene lands (M3)
    public static Result<ProjectSettings> Load(string projectDirectory);  // fully qualified; reads <dir>/brutal.project.json
    public static Result<ProjectSettings> Parse(ReadOnlySpan<byte> utf8);
    public static byte[] Write(ProjectSettings settings);  // the canonical UTF-8 bytes of the current format version
}
```

`ProjectSettings` reuses the options records it fills (`WindowOptions`, `GraphicsSettings`, `FrameLoopOptions`), so it has no parallel types to keep in step. `CreateEngineOptions` returns `EngineOptions` with `Organization`, `Application`, `ApplicationVersion`, `Window` (its `Title` left at the record's default when the file has none, so the host uses `Application`), `Graphics`, `Loop`, `CommandLine` and `ContentDirectory` set, and every other option at its default, except one: when the file names a map, it also sets `Input = new InputModuleOptions { MapPath = DefaultInputMap }`, so the default Input module loads it ([runtime note, options](runtime.md#options); [section 4](#what-it-needs-from-the-runtime)).

### Reading and writing

- **Reading.** `Load` throws `ArgumentException` for a directory that isn't fully qualified (misuse) and otherwise returns a `Result` ([errors](errors.md)): `NotFound` when the file is missing, `Io` when it can't be read, `InvalidData` for everything below. It reads the file with `System.IO`, because it runs before the platform and its virtual file system exist. `Parse` reads with `Utf8JsonReader`, as `engine.json` is read (`src/BrutalEngine.Runtime/Internal/Config/EngineConfigFile.cs:111`): no reflection, NativeAOT-safe, the same code in every build.
- **Rules.** At most 1 MiB. UTF-8; one leading byte-order mark is skipped (Windows editors add one), and invalid UTF-8 is an error. One top-level object. No comments and no trailing commas: the editor rewrites the file, and would drop comments. Every key in the schema at most once; a duplicate, an unknown key, a value of the wrong JSON type, a value outside its rule, and a missing required key are each an error. `formatVersion` is read first, wherever it appears, so a file from a newer engine fails with the version message below, not with an unknown-key error.
- **Error messages** name the file, the line and column (counted from the failing token's byte offset), the dotted key and the rule, in MSBuild's canonical form so IDEs and CI annotate them: `brutal.project.json(4,11): error: "window.size" must be "<w>x<h>" with each side from 1 to 16384, found "1280"`. The first error ends the read.
- **Writing.** `Write` produces the canonical form: `Utf8JsonWriter` with two-space indentation and `\n` line endings, keys in the schema's order (`formatVersion` first, groups in table order), keys at their default omitted, a group with no keys left omitted, a trailing newline, no byte-order mark, and `formatVersion` set to `CurrentFormatVersion`. Reading a canonical file and writing it again gives the same bytes ([ADR-0022](../adr/0022-text-scenes.md), decision 2). `Write` throws `ArgumentException` for settings that break a rule above, or that set a member the file has no key for (for example `Window.HighPixelDensity`) to anything but its default, so nothing is dropped silently.

### Versions and migration

- **Format version.** `formatVersion` grows by one whenever the schema changes: a key added, removed, renamed or given a new rule. Unknown keys are errors, so a file written by a newer engine always fails with the version message, never with a confusing key error.
- **Older files** are migrated in memory on every read, one version step at a time (version 1 to 2 adds `startScene`, `renderLayers` and `audio.mixerSetup` at their defaults). `GameProject` and the development runtime never write the file; the editor shows "this project was saved by an older engine" and writes the migrated form on the next save. A migrated read is logged at `Information` once per run.
- **Newer files** (`formatVersion` above `CurrentFormatVersion`) fail with `InvalidData`: "brutal.project.json has format version 3; this engine (0.4.0) reads up to version 2. Open the project with a newer editor, or update the BrutalEngine package." A `formatVersion` below 1 or not an integer is an ordinary bad value.
- **Engine version.** `engineVersion` is the version of the engine that last saved the project; the launcher uses it to open the project with that editor version ([ADR-0020](../adr/0020-editor-before-1-0.md), decision 4). At run time it is compared with the running engine's version, the informational version of `BrutalEngine.Runtime` (from MinVer, `src/Directory.Build.props:56-57`), by SemVer precedence on major and minor only. **Rule set here:** no patch release changes a project, scene or asset format; a release that changes one raises at least the minor version. [Versioning](../06-ci-cd-and-release.md#versioning) doesn't say this yet (it allows breaking changes between minors during 0.y), so recording the rule there is a [follow-up](#follow-ups). On that basis the check ignores the patch number:
  - **newer** than the running engine: the run fails before anything starts ([section 6](#6-failure-modes)), because the project's scenes, assets and settings may use formats this engine can't read;
  - **older:** the run continues and logs at `Information`; the editor offers its upgrade step, which rewrites `engineVersion`;
  - **equal**, or differing only in patch or pre-release: nothing.

### Precedence: `EngineOptions` and `engine.json`

The project file stands where code stands in the runtime's order (code, then `engine.json`, then the command line; [runtime note, section 1](runtime.md#1-entry-points), "Config file"), and the game's own code comes after it:

1. `EngineOptions` defaults;
2. `brutal.project.json` (through `CreateEngineOptions`);
3. the game type's `IConfigureEngine.Configure` hook (`Run<TGame>` only, [section 4](#4-gameprojectrun));
4. the `configure` callback a game passes to `GameProject.Run` ([section 4](#4-gameprojectrun));
5. `user://engine.json`, the player's file;
6. the command line.

Steps 5 and 6 are the host's, unchanged. `engine.json` stays: it belongs to the player, lives in the user data folder (`src/BrutalEngine.Runtime/Internal/Config/EngineConfigFile.cs:29`) and survives game updates, while the project file belongs to the developer and ships with the game. Neither file ever writes the other. Two keys overlap (`window.size` and `graphics.presentMode`, both also in `engine.json`), and the player's value wins, as it already wins over code.

### What the editor edits

The editor's Project Settings window edits every key except `formatVersion` (the writer's) and `engineVersion` (the launcher's upgrade step); the Build window edits `build.targets`. It writes through `ProjectFile.Write`, so saving unchanged settings changes no bytes, and it reloads the file when it changes on disk (a hand edit, or a `git pull`), reporting a file it can't read in the Console without overwriting it. Renaming `name` or `organization` moves the player's user data folder (saves, `engine.json`); the window warns before applying it.

## 3. File kinds

| Kind | Where | Format | Written by | Committed |
|------|-------|--------|------------|-----------|
| Game code | anywhere outside the reserved folders | C# | the user (IDE) | yes |
| Editor extensions and tests | `Editor/`, `Tests/` | C# projects | the user (IDE) | yes |
| Project settings | `brutal.project.json` | JSON, this note | the editor, or by hand | yes |
| Source assets: images, Aseprite files, audio, fonts, Tiled and LDtk maps | `Assets/` | their tools' own formats | external tools | yes (Git LFS optional, below) |
| `.meta` sidecars | next to each source, `<file>.meta` | JSON: the asset's id and importer settings (#283, open) | the editor on import; `brutal-cook` (#283, open) and the development runtime ([asset database note, section 7](assets.md#7-development-mode)) create missing ones with default settings | yes |
| Scenes and prefabs | `Assets/` | JSON with a fixed layout ([ADR-0022](../adr/0022-text-scenes.md)); the format is M3's | the editor; code or by hand | yes |
| Input maps and other authored data (materials, UI layouts, animation, localisation tables) | `Assets/` | JSON, each its own note's (input maps: `*.inputmap.json`, listed as `AdditionalFiles` for the generator, per #280, open) | the editor's windows; by hand | yes |
| Caches: cook, thumbnails, layout, autosave, logs | `.brutal/` | binary or JSON | the editor, `brutal-cook` | never |
| Build output | `bin/`, `obj/` | .NET | `dotnet build` | never |
| Published game | the publish folder (#292, open) | a NativeAOT executable, natives, cooked packs, licence files, `brutal.project.json` | `dotnet publish`, or the editor's Build and Run | never |

Assets reference each other by id, and a moved file keeps its id ([asset database note, section 1](assets.md#1-identity)), so moving a file with its sidecar breaks nothing. The project file references assets by `res://` path instead, because it isn't an asset and is meant to be read and edited by hand; the database finds an id by source path in development and release builds alike ([asset database note, references from scenes and code](assets.md#references-from-scenes-and-code)), and the editor rewrites those paths when it moves the asset they name.

### `.gitignore` and `.gitattributes`

The template (#292, open) writes these two files; they're part of this note's contract, so a test compares the template's output with them.

```
# .gitignore
bin/
obj/
.brutal/
.vs/
*.user
```

```
# .gitattributes
* text=auto
*.cs text eol=lf
*.csproj text eol=lf
*.json text eol=lf
*.meta text eol=lf
*.png binary
*.ase binary
*.aseprite binary
*.wav binary
*.ogg binary
*.flac binary
*.ttf binary
*.otf binary
# Large binary sources can move to Git LFS, for example:
# *.psd filter=lfs diff=lfs merge=lfs -text
```

- **Text files the engine writes are `eol=lf` on every OS,** so a file the editor saves has the same bytes as its checkout on Windows too, and an unchanged save never shows as a change ([ADR-0022](../adr/0022-text-scenes.md), decision 2). Input maps (`*.inputmap.json`, per #280, open) are covered by `*.json`. Each later note that adds a text format with its own extension (scenes, prefabs) adds its pattern to this list; each binary source format an importer claims (#283, open) adds a `binary` line.
- **LFS** stays the user's choice: the template only shows the pattern, because LFS needs a server that supports it.

## 4. `GameProject.Run`

```csharp
namespace BrutalEngine.Runtime;

public static class GameProject
{
    public static int Run<TGame>(string[] args) where TGame : IGame, IConfigureEngine, new();
    public static int Run<TGame>(string[] args, Func<EngineOptions, EngineOptions> configure) where TGame : IGame, IConfigureEngine, new();
    public static HostRunResult Execute(IGame game, GameProjectOptions options);
}

public interface IConfigureEngine                         // implemented by a game type; stateless
{
    static abstract EngineOptions Configure(EngineOptions options);   // returns the options to run with; never null
}

public abstract class Game : IGame, IConfigureEngine     // the existing base class gains the default
{
    static EngineOptions IConfigureEngine.Configure(EngineOptions options) => options;
}

public sealed record GameProjectOptions
{
    public IReadOnlyList<string> Arguments { get; init; } = [];           // the process arguments, --project included
    public string? ProjectDirectory { get; init; }                         // fully qualified; null: section 1's rules
    public Func<EngineOptions, EngineOptions>? Configure { get; init; }    // step 3 of the precedence list
    public Func<string, string, bool>? ShowFatalError { get; init; }       // null: SdlPlatform.TryShowFatalError
}
```

A project's `Program.cs` is one line: `return GameProject.Run<MyGame>(args);`, where `MyGame` derives from `Game` (an empty class is enough; the template writes one). `Run<TGame>` creates the game with its parameterless constructor and returns `(int)Execute(game, new GameProjectOptions { Arguments = args, Configure = ... }).ExitCode`, as `GameHost.Run` does (`src/BrutalEngine.Runtime/GameHost.cs:120`), where its `Configure` applies `TGame.Configure` and then the `configure` argument (step 3 below).

**The options hook.** `IConfigureEngine` is the [publishing note's](publishing.md#9-the-template) hook: a game type sets options in code with no line in `Program.cs`, for example the Debug-only importer ([under `dotnet run`](#under-dotnet-run)). `Game` implements it explicitly as the identity, so a game deriving from `Game` that does nothing gets the options unchanged; a game that wants the hook lists `IConfigureEngine` again in its base list and implements the member explicitly (C#'s interface re-implementation), and a game that implements `IGame` without `Game` implements it itself (`=> options`). `TGame.Configure` is a static abstract call through the type argument, bound at compile time, so it needs no reflection under NativeAOT (the publishing note gives the sources; P6's smoke scenario is the first to run it). `Execute` takes an instance, not a type, so it doesn't call the hook: its callers (the editor, a level-4 host) put it into `GameProjectOptions.Configure` themselves.

**Why a type argument.** The planned call was `GameProject.Run(args)`. The game's code has to reach the host without reflection (Architecture [3.22](../03-architecture.md#322-nativeaot-and-trimming-rules)), and the game type named in `Main` is the one static link a project has: today's `IGame` hooks go through it, and M3's generated registration code (components, systems, scripts, [ADR-0021](../adr/0021-reload-game-code.md) decision 3) can reach the host through the same type, so `Program.cs` never changes when scenes and scripts arrive. How the generator attaches that code to the game type is the M3 serialisation and script notes' design; this note requires only that it needs no change to `Program.cs`.

**What `Execute` does,** in order, before the host starts:

1. Checks its arguments (`ArgumentNullException`, and `ArgumentException` for a `ProjectDirectory` that isn't fully qualified or an `Arguments` entry that is null), then, in a development build, takes `--project <dir>` out of `Arguments`. It may appear once, its value is the next argument, and the value must be fully qualified; a break is a usage error: one line naming the argument and the host's usage text with `--project` added, on standard error, and `HostExitCode.Usage` (64). In a release build, step 1 rejects any `--project` argument the same way ("--project: not available in release builds"), before the project file is read, so the exit code is 64 whether or not the file is there. The `--project` usage errors show no message box, as the host's own usage errors don't (`src/BrutalEngine.Runtime/GameHost.cs:208-217`). The rest of `Arguments` becomes `EngineOptions.CommandLine` unchanged.
2. Finds the project root ([section 1](#finding-the-project-root)) and calls `ProjectFile.Load`, then checks `engineVersion`. A failure ends the run here ([section 6](#6-failure-modes)).
3. Builds the options: `CreateEngineOptions(rest, contentDirectory)`, where `contentDirectory` is the assets folder in a development build when that folder exists, and null otherwise (`res://` is then the executable's folder, `src/BrutalEngine.Runtime/EngineOptions.cs:86`, where a published build's cooked content is). The assets folder comes from a second development-only item the props add beside the project directory, `[assembly: AssemblyMetadata("BrutalEngine.AssetsDirectory", "$(BrutalEngineAssetsDirectory)")]`, read from the game type's assembly like rule 3's; without it, `Assets`. A fully qualified value is used as it is, and a relative value resolves against the chosen project root, so when `--project` or `ProjectDirectory` picks another root the assets folder moves with it. Then `Configure`, if set: it receives those options and returns the ones to run with; a null return throws `InvalidOperationException`, and its own exceptions propagate unchanged, because nothing has started. Under `Run<TGame>` that is `TGame.Configure`, then the `configure` argument, each null return checked on its own.
4. Runs `GameHost.Execute` with a wrapper game around `game` that forwards `ConfigureModules`, `Initialize` and `Shutdown`. Its `Initialize` first logs the messages kept from step 2 (a migrated file, an older `engineVersion`), then calls the game's, then, once scenes exist (format version 2, M3), loads `startScene` and waits for it before the first `Running` frame, so the game's `Initialize` can register what the scene needs (systems, loaders) first. A start scene that fails to load fails the `GameInitialize` step (exit 3).

Thread and ownership rules are `GameHost`'s: the calling thread is the run's main thread ([runtime note, section 10](runtime.md#10-threading)), `game` isn't owned, and `GameProject` keeps no state between runs (no static fields).

### Under `dotnet run`

A Debug build is a development build: the root comes from the build's project directory, `res://` is `Assets/`, the debug overlay and graphics validation follow their development defaults ([runtime note, section 9](runtime.md#9-the-debug-overlay)), and the asset database runs in development mode, importing sources in-process and reloading changed files ([asset database note, section 7](assets.md#7-development-mode)). The development importer can't come from Runtime, which never references tool assemblies ([Architecture 3.1](../03-architecture.md#31-layering)): it comes from the game's Debug-only importer reference, which the template adds ([publishing note, section 9](publishing.md#9-the-template)), as an `AssetImporterFactory` the game type's `IConfigureEngine.Configure` hook sets from Debug-only code ([asset pipeline note, handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host); [asset database note, default wiring](assets.md#default-wiring)), with no line in `Program.cs`.

### Inside the editor

The editor doesn't call `Main` or `GameProject.Run`. It reads the project with `ProjectFile.Load`, builds options with `ProjectSettings.CreateEngineOptions`, loads the game assembly into a collectible load context ([ADR-0021](../adr/0021-reload-game-code.md)) and runs the game through the hostable engine, in a window and on a device it owns ([ADR-0020](../adr/0020-editor-before-1-0.md), decision 6). It finds the game type by loading the assembly and looking for the one non-abstract type that implements `IGame` and has a parameterless constructor (reflection in the editor only, which runs JIT); none means an empty game (an internal `IGame` whose hooks do nothing), more than one is an error in the Console naming them. The editor gets the assets folder the same way: it evaluates the game project's `$(BrutalEngineAssetsDirectory)` when it builds (MSBuild's `-getProperty`, alongside `TargetPath`), resolves a relative value against the folder it opened, and passes the result to `CreateEngineOptions` as `contentDirectory`. Settings apply as in a run, except the window: `window.size` is the Game view's default resolution, and `window.mode` and `window.resizable` don't apply. Whether play inside the editor shows the splash is the hostable engine's design (M3), which keeps the runtime note's licence duties ([runtime note, section 5](runtime.md#5-the-splash)).

### Published builds

A Release build has `IsDevelopmentBuild` false, so it ignores rules 1 and 3 of [section 1](#finding-the-project-root) and reads `brutal.project.json` from the executable's folder with the same `Utf8JsonReader` code as everywhere else, which NativeAOT supports without reflection. `ContentDirectory` stays null, so `res://` is the executable's folder, where the publish targets put the cooked packs (#292, open); the host mounts them under `res://` as the asset database note's default wiring describes ([packs under `res://`](assets.md#packs-under-res), [default wiring](assets.md#default-wiring)). No source asset, sidecar or importer is read. The publish targets (#292) copy the project file unchanged; its editor-only keys (`build.targets`) are read and validated, and ignored.

### Replacing it with `GameHost`

- **Level 2: keep the project, override in code.** `GameProject.Run<MyGame>(args, options => options with { FrameLimit = 600 })`. The callback runs after the project file and before `engine.json` and the command line, so a player's choice still wins.
- **Level 4: no project file at run time.** Replace the line in `Program.cs` with `GameHost.Run<MyGame>(new EngineOptions { ... })`, as games do today; nothing in this note is needed to run a game ([ADR-0019](../adr/0019-levels-of-control.md)). The editor still needs `brutal.project.json` to open the folder, and code that wants the file's values without `GameProject` calls `ProjectFile.Load(dir)` and `CreateEngineOptions` itself. Dropping `GameHost` too (driving the engine frame by frame) is the hostable engine's level 4 (M3), not this note's.

### What it needs from the Runtime

The runtime revision (a separate issue, which owns the Runtime's internals) provides:

- `HostStep.Project = 5`, before `Configure` (`src/BrutalEngine.Runtime/HostStep.cs:18`, `:21`; the values are spaced for insertions), naming failures of steps 1 and 2 above in `HostRunResult.Failure`.
- A fatal-error report for a failure before any `EngineOptions` or logger exists. The host already reports fatal failures with no live platform (`src/BrutalEngine.Runtime/Internal/FatalErrorReporter.cs:15-20`; the runtime note's message-box rule, [section 2](runtime.md#2-lifecycle)), but its reporter takes the run's `EngineOptions` and titles the box "<Application> failed to start", and a project file that couldn't be read gives neither. `GameProject` needs that path without options: the message on standard error, then a box through `GameProjectOptions.ShowFatalError` (null: `SdlPlatform.TryShowFatalError`), titled "<name> failed to start" when the file was read (an engine-version failure) and "<assembly> failed to start" otherwise, where `<assembly>` is the simple name of the game type's assembly. No box when the `CI` environment variable is set or the arguments hold `--headless` or `--no-graphics`, as the reporter's rule has it.
- The usage text with `--project` added when the run comes through `GameProject` in a development build.
- The default modules (Input, Audio, Assets) and the reserved steps 80 and 90 ([runtime note, section 2](runtime.md#2-lifecycle); for Assets, the [asset database note's default wiring](assets.md#default-wiring)), with the default Input module taking its map from `ProjectSettings.DefaultInputMap`.

## 5. Assemblies

| Assembly | Project | Loaded by | Shipped | Reloaded |
|----------|---------|-----------|---------|----------|
| The game | `<Name>.csproj` at the root | its own `Main`; the editor | yes: linked statically by NativeAOT | in the editor and development hosts, on every Play |
| Editor extensions | `Editor/<Name>.Editor.csproj`, referencing the game project and the editor libraries | the editor, and `brutal-cook` through `--importers` ([asset pipeline note, user importers](asset-pipeline.md#user-importers)) | never | with the game, in the same load context |
| Tests | `Tests/<Name>.Tests.csproj`, referencing the game project and the testing package (M3) | `dotnet test` | never | no |

- **Found by convention.** The editor builds the one `.csproj` beside `brutal.project.json` and, if it exists, `Editor/*.csproj` (exactly one); the build reports each output path (MSBuild's `TargetPath`). Two project files at the root, or two in `Editor/`, are an error the editor reports by name.
- **Never shipped.** The game project never references `Editor/` or `Tests/` (the reserved-name excludes keep their sources out of it too), so publishing the game can't include them; #292's publish-output test checks that no `*.Editor` assembly is in the output.
- **Reload** ([ADR-0021](../adr/0021-reload-game-code.md)): engine assemblies load once into the default context and are shared; the game assembly and the editor-extensions assembly load together into one collectible context per Play and unload together. The editor never loads either into the default context, which could never unload them. Tests run in their own process and don't take part.

## 6. Failure modes

A failure in steps 1 and 2 of [section 4](#4-gameprojectrun) ends the run before the host starts, with `HostRunResult.Failure` naming `HostStep.Project`; it writes its message to standard error and, except for the usage errors (exit 64), which show no box, shows it in a message box by the rule in [What it needs from the Runtime](#what-it-needs-from-the-runtime). A start scene that fails is the host's `GameInitialize` step, reported as the host reports it. The exit codes are the host's (`src/BrutalEngine.Runtime/HostExitCode.cs:22`, `:30`).

| Failure | Result | Message (example) |
|---------|--------|-------------------|
| `--project` missing its value, repeated, or not fully qualified (development builds) | exit 64, usage on standard error, no box | `--project: "game" is not a fully qualified directory` |
| `--project` in a release build | exit 64 in step 1, before the file is read, no box | `--project: not available in release builds` |
| No `brutal.project.json` at the chosen root | exit 3 | `brutal.project.json not found in /home/me/MyGame (the build's project directory). Pass --project <dir>, or call GameHost for a game without a project file.` |
| The file can't be read | exit 3 | `brutal.project.json can't be read: <the I/O error>` |
| Invalid JSON, a bad key or value, a missing required key, a file over 1 MiB | exit 3 | `brutal.project.json(4,11): error: "window.size" must be ...` |
| A newer `formatVersion` | exit 3 | `brutal.project.json has format version 3; this engine (0.4.0) reads up to version 2. ...` |
| An older `formatVersion` | runs; `Information` log | `brutal.project.json was migrated in memory from format version 1 to 2; save it in the editor to update it.` |
| `engineVersion` newer than the engine (major or minor) | exit 3 | `This project was saved with BrutalEngine 0.5.0; this game runs 0.4.2. Update the BrutalEngine package to 0.5 or later.` |
| `engineVersion` older | runs; `Information` log | `This project was saved with BrutalEngine 0.3.1; running 0.4.0.` |
| The start scene is missing or fails to load (format version 2, M3) | exit 3, step `GameInitialize` | `Start scene res://Scenes/Main.scene: <the asset database's error>` |
| `ProjectDirectory` not fully qualified; a null argument | `ArgumentException`, `ArgumentNullException` from `Run`, before anything starts | |
| `configure` returns null | `InvalidOperationException` from `Run` | |
| Anything after `GameHost.Execute` starts | the host's ([runtime note, failure modes](runtime.md#failure-modes)) | |

## Levels of control

| Level | What it offers here | Through |
|-------|---------------------|---------|
| 1. Use | A project created by the editor or `dotnet new brutalgame`, run with one line; settings edited in the editor | `GameProject.Run<TGame>(args)`, the editor's Project Settings window |
| 2. Configure | Settings in `brutal.project.json` by hand; options overridden in code after the file | the schema of section 2; `IConfigureEngine` on the game type; `Run<TGame>(args, configure)`; `GameProjectOptions` |
| 3. Extend | The game's own modules and options, added in code on top of the project's settings | `IGame.ConfigureModules` ([runtime note, section 3](runtime.md#3-module-registry)); `configure` |
| 4. Replace | No project file at run time: `GameHost` configured in code, or the file read by the game's own code; own platform or graphics backends, a level-4 extension point ([ADR-0019](../adr/0019-levels-of-control.md), decision 5) | `GameHost.Run`/`Execute`; `ProjectFile.Load`, `ProjectSettings.CreateEngineOptions`; `EngineOptions.Backends`, set in `configure` or in code ([runtime note, section 1](runtime.md#1-entry-points)) |

The extension points are the public members of the sketches above, under the usual API rules ([ADR-0019](../adr/0019-levels-of-control.md), decision 3). `configure` runs once, before the host starts, so the hot-path rules don't apply to it. Everything else (root finding, the wrapper game, migrations) is internal.

## Editor needs

- **Saved data:** `brutal.project.json`, written only through `ProjectFile.Write` so the bytes are canonical; the layout of section 1 for New project; `.gitignore` and `.gitattributes` as section 3 gives them.
- **Edited live:** the settings are read once per run, at start. An edit in the Project Settings window applies to the next Play; the window says so. The editor's own view of the file reloads when it changes on disk.
- **Inside a host it doesn't own:** in the editor, `GameProject.Run` isn't used: the editor reads the file, owns the window and device, and hosts the game itself (section 4). Nothing in `GameProject` is static or process-wide, so several runs in one editor process don't interfere.
- **Errors in plain language:** every failure in section 6 has a message that says what to do; the editor shows them in the Console with the file position, and opens the file at that line.
- **Launcher:** reads `engineVersion` (and only that) to pick the editor version, so the key's place and form never change between format versions.

## Testing

| Area | Tests (`tests/BrutalEngine.Runtime.Tests` unless noted) |
|------|------|
| Reading | Every key: a valid value and each invalid kind (wrong JSON type, out of range, bad token, null where not allowed), checked by table, each error naming the key, line and column; missing required keys; unknown and duplicate keys; comments and trailing commas rejected; a leading byte-order mark skipped and invalid UTF-8 rejected; a file of 1 MiB read and one byte over rejected; `formatVersion` read first when it comes last in the file; a newer format version giving the version message even when the file also has unknown keys |
| Writing | The canonical bytes of the example in section 2 (exact); defaults and empty groups omitted; key order; `\n` and the trailing newline; `ArgumentException` for a member with no key set away from its default. CsCheck: any valid `ProjectSettings` survives `Parse(Write(s))` unchanged, and `Write(Parse(Write(s)))` equals `Write(s)` byte for byte |
| Versions | SemVer parsing and precedence (pre-release ordering, build metadata ignored) by table; engine newer by minor fails, newer by patch or pre-release passes, older passes and logs; once version 2 exists, a version 1 file migrates and a version 3 file fails |
| Options | `CreateEngineOptions` sets each mapped option from a non-default value of its key (one row per key, so a dropped mapping fails); `Title` left at its default when `window.title` is absent; the precedence order of section 2: file < `TGame.Configure` < `configure` < `engine.json` < command line, one row per step |
| Root and arguments | Each rule of section 1 in order, with the ones before it absent; rule 3 skipped when its directory doesn't exist; `--project` errors (missing value, repeated, relative) giving exit 64; `--project` in a release build giving exit 64 before the file is read (a test with no project file still gets 64, not 3); the assets folder from its item, relative to the chosen root and absolute as given; `--project` removed from `CommandLine` and every other argument passed in order; a release build ignoring rules 1 and 3 (the switch set off in a test project) |
| Runs | `GameProject.Execute` with `Configure` installing the headless host's fake platform ([runtime note, section 8](runtime.md#8-the-headless-host)): each row of section 6 gives its exit code, step and message, with `ShowFatalError` recording the box; a good project reaches `Running` with its settings applied; the wrapper calls the game's hooks once each, in order; the migrated and older-engine messages are logged once |
| MSBuild (with the publish target tests, #292) | A scratch project with `brutal.project.json`: `.cs` files under `Editor/`, `Tests/` and `.brutal/` aren't compiled, an `Assets/` input map is an `AdditionalFiles` item, the project-directory attribute is in a Debug build and absent from a Release build; a project without the file gets neither |

Mutation self-checks, for example: drop one key's mapping in `CreateEngineOptions`; accept an unknown key; compare engine versions including the patch; let the command line lose to `configure`; read rule 3 in a release build.

## Issue split

Sizes are counted from measured files on `main`:

- **A key** is counted like one key of the `engine.json` reader, which reads 6 keys in 193 logic lines and 298 source lines including documentation (`src/BrutalEngine.Runtime/Internal/Config/ConfigKeys.cs` and `EngineConfigFile.cs`), tested by 387 lines (`tests/BrutalEngine.Runtime.Tests/Config/EngineConfigFileTests.cs` and `ConfigFixture.cs`): per key about 32 logic lines, 50 source lines and 65 test lines. The file-level rules (size, encoding, comments, duplicates, unknown keys, version order) count as two keys.
- **A rule** of other internal code (one write rule, one mapping, one root-finding step, one failure path, one MSBuild item) is counted like one check of the options validator, which makes 16 throwing checks in 146 logic lines and 216 source lines (`src/BrutalEngine.Runtime/Internal/OptionsValidator.cs`), tested by 291 lines (`tests/BrutalEngine.Runtime.Tests/Options/OptionsValidatorTests.cs`): per rule about 9.1 logic lines, 13.5 source lines and 18.2 test lines.
- **A record** in `PublicAPI.Unshipped.txt` is 9 lines plus 2 per property: `FrameLoopOptions`, with 2 properties, has 13 (`src/BrutalEngine.Runtime/PublicAPI.Unshipped.txt`). Other members are one line each.

| Issue | Scope | Blocked by | Logic | Source | API | Tests | Est. total |
|-------|-------|------------|------:|-------:|----:|------:|-----------:|
| P1 feat(runtime): read the project file's identity and version | `ProjectSettings`, `ProjectFile.Load` and `Parse`, the file-level rules, `formatVersion`, `name`, `organization`, `version`, `engineVersion` with SemVer precedence: 7 keys | this note | 224 | 350 | 27 + 5 | 455 | ~840 |
| P2 feat(runtime): read the project file's settings | `window.*`, `graphics.*`, `loop.fixedUpdateRate`: 7 keys | P1 | 224 | 350 | 0 | 455 | ~805 |
| P3 feat(runtime): write the project file canonically | `input.defaultMap` and `build.targets` (2 keys) and `ProjectFile.Write`: 14 key rules and 4 layout rules (indentation and line ends, omitted defaults, omitted empty groups, the no-key check), 18 rules | P2 | 228 | 343 | 1 | 458 | ~800 |
| P4 feat(runtime): run a project with GameProject | `GameProject`, `GameProjectOptions`, `CreateEngineOptions`, 4 root rules, 4 `--project` rules (missing value, repeated, not fully qualified, rejected in release builds), the missing-file message, 2 engine-version rules, the null `configure`, the content directory, 2 wrapper rules, 3 failure-reporting rules, 9 option mappings, 4 props items (excludes, input-map `AdditionalFiles`, project directory, assets directory): 32 rules | P3; the runtime revision for the default modules and the fatal-error path (its RM1 adds `HostStep.Project`) | 291 | 432 | 4 + 17 + 1 | 582 | ~1034 |
| P5 feat(runtime): load the start scene and read the version 2 keys (M3) | Format version 2: `startScene`, `renderLayers` and `audio.mixerSetup` (3 keys), the 1-to-2 migration and loading after `Initialize` (counted as 1 key and 3 rules): 4 keys and 3 rules in all | P4; the scene format (M3) | 155 | 241 | 6 | 315 | ~562 |
| P6 feat(runtime): add the game type's options hook | `IConfigureEngine`, `Game`'s explicit identity implementation, `Run<TGame>`'s constraint: 3 rules (the hook before `configure`, its null return, the identity default); the NativeAOT smoke scenario `generic-static-configure` in `tests/BrutalEngine.Aot.Smoke` (a game type whose hook sets `FrameLimit` runs through `GameProject.Run<T>` and exits after that frame), counted like the 112-line `GeneratedSystemFirstRunScenario.cs` | P4 | 27 | 41 | 3 | 55 + 112 = 167 | ~211 |

P6 is the publishing note's options hook. It is a row of its own, not part of P4 as that note first asked, because P4 with it would exceed both PR gates (291 + 27 = 318 logic lines over 300, and about 1,250 lines over 1,200 in total). P1 to P4 and P6 share Runtime's `PublicAPI.Unshipped.txt` and run one at a time. The template's files (the publishing note's PB8) follow P6.

## Consistency with the ADRs and the runtime note

| Source | This note |
|--------|-----------|
| [ADR-0019](../adr/0019-levels-of-control.md), decision 1: every level is a supported way to use the engine | `GameHost` alone runs a game; `GameProject` is a layer over it, and each level keeps working (see Levels of control) |
| [ADR-0020](../adr/0020-editor-before-1-0.md): the editor opens a project folder; every project builds, runs, tests and publishes without it | The layout is a plain .NET project; `dotnet run`, `dotnet test Tests` and `dotnet publish` need no editor |
| [ADR-0021](../adr/0021-reload-game-code.md): game code in a collectible context, engine assemblies shared | Section 5 |
| [ADR-0022](../adr/0022-text-scenes.md): project settings are JSON; fixed layout; versions and migrations; newer versions refused | Section 2 |
| [ADR-0023](../adr/0023-script-layer.md), [ADR-0024](../adr/0024-ui-core.md) | Scripts and systems live in the game assembly; nothing here touches the UI |
| [Runtime note, section 1](runtime.md#1-entry-points): code, then `engine.json`, then the command line | The project file and `configure` are both on the code side; `engine.json` and its rules are unchanged |
| Runtime note: `HostStep` values spaced for later steps | `Project = 5` uses that space; nothing is renumbered |

## Follow-ups

Edits to other documents this note needs, each for its owner (this note's PR changed no other file). Each is marked done where #704 or the note it names applied it:

- **Done** (#704): Architecture 3.13, the platform note's `res://` row and the [asset database note](assets.md#references-from-scenes-and-code): "the game's `assets/` folder" becomes `Assets/`, and `$(BrutalEngineAssetsDirectory)`, which the asset database note introduces with the default `assets/`, defaults to `Assets/` and is named as the one setting for the assets folder: the Assets package's `.meta` items, Runtime's input-map items and development `res://` root, and the cooker all read it. The asset pipeline note (#283) and the publishing note (#292) use it too.
- docs/06 "Versioning": record the patch-release rule this note sets (no patch release changes a project, scene or asset format), which the `engineVersion` check relies on. Owner: the publishing CI issues of M2, which own docs/06's edits.
- **Done** (the runtime revision, [section 16](runtime.md#16-requirements-from-the-m2-notes), rows PJ-1 to PJ-4): `HostStep.Project`, a fatal-error report that needs no `EngineOptions` or logger, `--project` in the usage text, the default Input module reading `DefaultInputMap` (section 4).
- **Done** (the publishing note, sections 5 and 9): copy `brutal.project.json` into the publish output; the template's `Program.cs`, game class, csproj, `.gitignore` and `.gitattributes` as this note gives them; no solution file at the root (section 1 gives the reason).
- **Done** (the asset pipeline note, [user importers](asset-pipeline.md#user-importers)): `brutal-cook` loads a project's `Editor/` assembly for custom importers with `--importers`, and the publish targets pass it.
- The M3 serialisation and script notes: attach the generated registration code to the game type passed to `GameProject.Run<TGame>`, without a change to `Program.cs`. Owner: those M3 notes.

## Not verified

- The note was written before any code; no project, template or `GameProject` exists, and nothing here ran.
- MSBuild behaviour it relies on is cited from Microsoft's documentation, not observed: `DefaultItemExcludes`, `AdditionalFiles` and `AssemblyMetadata` items added from a props file, and when MSB1011 is raised for a folder with project and solution files. P4's MSBuild tests are the first to observe them.
- .NET API behaviour it relies on is from .NET's documentation, not checked here: `Utf8JsonReader`'s token byte offsets for error positions, and its rejection of invalid UTF-8.
- Windows and Linux are the tested targets ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)); nothing here claims anything about macOS.
