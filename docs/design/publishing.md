# Design: publishing (`dotnet publish`, the `BrutalEngine` meta-package, `dotnet new brutalgame`)

## Purpose

This note defines what a game gets from `dotnet publish -c Release -r <rid>` on Windows and Linux, the `BrutalEngine` meta-package a game references, the `dotnet new brutalgame` template package, how the ship gate covers them, and the CI jobs that prove them. The roadmap puts "Publishing targets for Windows and Linux ... and `dotnet new brutalgame` template" in M2 ([Roadmap, M2](../09-roadmap.md#m2-2d-essentials-03)); [CI/CD and release, Game publishing pipeline](../06-ci-cd-and-release.md#game-publishing-pipeline-what-game-developers-get) gives the outline this note fills in. Merging this note approves the design; the code issues are drafted from the [Issue split](#13-issue-split).

**Where main is.** 0.2.0 is released and `BrutalEngineReleaseMilestone` is 2 (`src/Directory.Build.props:30`), so milestone 2 work ships in 0.3.0 and the ADR-0016 freeze no longer holds anything back. Today:

- Each sample collects BRUTAL's licence files with its own target, `SampleCollectBrutalLicenceFiles` (`samples/Directory.Build.targets:32-106`): `NOTICE.txt`, `LICENSE.txt` and `LICENSES/<PackageId>/` from every `Ahwoo.Brutal.*` package that contributes a runtime asset, a check that every package's copies are identical, and a generated `CREDITS.txt`. Samples keep XML docs out of publish output with one property (`samples/Directory.Build.props:18`).
- Runtime ships the development-build switch in a props file (`src/BrutalEngine.Runtime/build/BrutalEngine.Runtime.props:19-21`), packed under `buildTransitive/` (`src/BrutalEngine.Runtime/BrutalEngine.Runtime.csproj:44`). The [runtime note](runtime.md#licence-duties) leaves copying the licence files and generating `CREDITS.txt` to "the M2 publish step", and also leaving the native ImGui library out of release output ([runtime note, section 9](runtime.md#9-the-debug-overlay)).
- `release.yml` publishes HelloWindow and SpriteStress with NativeAOT and zips them ([`release.yml`](../06-ci-cd-and-release.md#releaseyml-on-a-v-tag), item 4). The v0.2.0 release assets, read back for this note, show what a Release publish holds today: `HelloWindow-v0.2.0-linux-x64.zip` has 29 files, among them `HelloWindow.dbg` (7.8 MB), the `.pdb` files of eight engine assemblies, `libimgui.so` and the ImGui notices, the files copied from NuGet packages (natives and licence files) with Unix mode `0744`, and no copy of BrutalEngine's own MIT licence text (only its copyright line, in `CREDITS.txt`). The win-x64 zip is the same with `HelloWindow.pdb` (19.5 MB) and `imgui.dll`.
- There is no `src/BrutalEngine` project and no `templates/` folder. The meta-package is already in the layer map as an L5 host (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:44`) with its edge to Runtime (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:69`).

**Related notes.** The [project note](project.md) defines the folder the template writes and asks this note to copy `brutal.project.json` into the output ([its follow-ups](project.md#follow-ups)). The [asset pipeline note](asset-pipeline.md) defines `brutal-cook assets`, its packaging and the Debug-only importer reference, and leaves four questions to this note ([Answers to the asset pipeline note](#answers-to-the-asset-pipeline-note)). The [asset database note](assets.md#default-wiring) mounts the packs this step writes. The [audio note](audio.md) (its [Audio.Sdl3 section](audio.md#6-audiosdl3)) and [ADR-0017](../adr/0017-audio-decoding.md) bring SDL_mixer; the [text note](text.md) brings FreeType and the Unicode line-break data ([its licence duties](text.md#11-licence-duties)); the [2D renderer note](rendering2d.md) defines the cameras the template's `--style` option picks ([its cameras](rendering2d.md#2-cameras)).

## 1. Delivery

Runtime owns the publish targets ([Repository layout](../04-repo-layout.md), "publish targets"). They live beside the development-build switch:

| File in the repo | In the package | Holds |
|------------------|----------------|-------|
| `src/BrutalEngine.Runtime/build/BrutalEngine.Runtime.props` (exists) | `buildTransitive/BrutalEngine.Runtime.props` | The switch (unchanged); the project note's items; the defaults that must be set before the SDK's own (`PublishDocumentationFiles`, section 4); an import of the version file below |
| `src/BrutalEngine.Runtime/build/BrutalEngine.Runtime.targets` (new) | `buildTransitive/BrutalEngine.Runtime.targets` | Every target of this note, the defaults of the properties below, and their validation |
| generated at pack time | `buildTransitive/BrutalEngine.Runtime.Version.props` | `BrutalEngineVersion`, the package's own version, written by a target in Runtime's csproj before `GenerateNuspec` |

NuGet imports a package's `build/` or `buildTransitive/` `<id>.props` and `<id>.targets` into every project that references it, `buildTransitive/` also through other packages ([NuGet: MSBuild .props and .targets in a package](https://learn.microsoft.com/nuget/concepts/msbuild-props-and-targets)), so a game that references only the `BrutalEngine` meta-package (section 8) gets them. The in-repo samples reference Runtime as a project, so `samples/Directory.Build.targets` imports the targets file as it already imports the props file, and the samples' own licence target is deleted. A project built from this repository has no version file, so `BrutalEngineVersion` is empty there and in-repo projects that cook or archive set `BrutalEngineCookCommand` (below).

**When they run.** Licence files and the release exclusions apply to `dotnet build` too, so a Release `bin/` folder already looks like the publish output; everything that writes files outside `obj/` and `bin/`, or runs a tool, runs only in `dotnet publish`:

| Target (public name) | Runs in | Hooked | Does |
|----------------------|---------|--------|------|
| `BrutalEngineValidatePublishProperties` | build, publish | `BeforeTargets="BeforeBuild"` | Checks every property below; the first bad one fails the build |
| `BrutalEngineCollectLicenceFiles` | build, publish | `BeforeTargets="AssignTargetPaths"`, as the samples' target is today | Section 3 |
| `BrutalEngineExcludeFromOutput` | build, publish | after `ResolvePackageAssets` (build) and `ComputeFilesToPublish` (publish) | Section 4: removes excluded packages' files and the symbol files, and fails on tool-only files |
| `BrutalEngineCook` | publish | `AfterTargets="CopyFilesToPublishDirectory"` | Section 2 |
| `BrutalEngineSign` | publish | after `BrutalEngineCook` | Section 6 |
| `BrutalEngineArchive` | publish | after `BrutalEngineSign`, last | Section 5 |

The target names `Publish`, `CopyFilesToPublishDirectory`, `ComputeFilesToPublish` and `ComputeResolvedFilesToPublishList` are the .NET SDK's (`Microsoft.NET.Publish.targets` in SDK 11.0.100), and `ResolvedFileToPublish` is the item the SDK documents for adding and removing publish files ([Microsoft: Visual Studio publish profiles, "Selective file inclusion"](https://learn.microsoft.com/aspnet/core/host-and-deploy/visual-studio-publish-profiles#selective-file-inclusion)). Hooking on them, not on the SDK's private underscore targets, keeps the targets working across SDK patch versions.

### The public MSBuild contract

A game sets these in its csproj or on the command line (`-p:`). Every property is read once, after the project body, so a value set anywhere in the project counts. Booleans accept exactly `true` and `false` (MSBuild compares case-insensitively).

| Property | Default | Valid values | Failure (BEP code and message) |
|----------|---------|--------------|-------------------------------|
| `BrutalEnginePublishSteps` | `true` | `true`, `false` | BEP0001 `BrutalEnginePublishSteps must be true or false, found '<v>'.` With `false` nothing below runs and the targets log BEP2010 (section 3) |
| `BrutalEngineAssetsDirectory` | `Assets/` (the [project note](project.md#who-owns-what) sets the default; the Assets package's props declare it) | a directory, relative to the project or fully qualified | none: a missing folder means nothing to cook |
| `BrutalEngineCook` | `true` when `$(BrutalEngineAssetsDirectory)` exists, otherwise `false` | `true`, `false` | BEP0002 for another value; BEP1001 `BrutalEngineCook is true, but the assets folder '<dir>' doesn't exist.` |
| `BrutalEngineCookCommand` | empty: `dotnet tool exec BrutalEngine.Cook@$(BrutalEngineVersion) --yes --` (section 2) | a command line the targets append verb arguments to | BEP1002 when cooking or archiving runs and it is empty and `BrutalEngineVersion` is too: `Cooking and archiving need BrutalEngineCookCommand in a project that doesn't reference the BrutalEngine.Runtime package.` |
| `BrutalEngineCookLocked` | `false` (CI sets `true`) | `true`, `false` | BEP0003; `true` adds `--locked` |
| `BrutalEngineCookWarningsAsErrors` | `false` | `true`, `false` | BEP0004; `true` adds `--warnings-as-errors` |
| `BrutalEngineCookJobs` | empty (the cooker's default) | 1 to 64 | BEP0005 `BrutalEngineCookJobs must be a whole number from 1 to 64, found '<v>'.` |
| `BrutalEngineCookCompression` | `auto` | `auto`, `none`, `deflate`, `brotli` | BEP0006 |
| `BrutalEngineLicenceFiles` | `true` | `true`, `false` | BEP0007; `false` skips section 3 and logs BEP2010 |
| `BrutalEngineCreditsTitle` | `$(Product)`, which the SDK defaults to the assembly name | 1 to 256 characters, no line break | BEP0008 |
| `BrutalEngineSymbols` | `separate` | `separate`, `keep`, `delete` | BEP0009 |
| `BrutalEngineSymbolsDirectory` | `$(PublishDir)../symbols/` | a directory outside `$(PublishDir)` | BEP0010 `BrutalEngineSymbolsDirectory must be outside the publish folder.` |
| `BrutalEngineArchive` | `none` | `none`, `auto` (zip for `win-*`, tar.gz for `linux-*`, none otherwise), `zip`, `tar.gz` | BEP0011 |
| `BrutalEngineArchiveName` | `$(AssemblyName)-$(Version)-$(RuntimeIdentifier)` | 1 to 128 characters from `[A-Za-z0-9._+-]` | BEP0012 |
| `BrutalEngineArchiveDirectory` | `$(PublishDir)../` | a directory outside `$(PublishDir)` | BEP0013 |
| `BrutalEngineSigning` | `auto` | `auto` (sign when `BrutalEngineSignCommand` is set, otherwise say so), `off`, `required` (fail without a command) | BEP0014; BEP4002 for `required` with no command |
| `BrutalEngineSignCommand` | empty | a command line; the targets append the file to sign, quoted | none: the command's exit code is checked (BEP4003) |

| Item (public) | Metadata | Does |
|---------------|----------|------|
| `BrutalEngineCreditLine` | none; the item's text is the line | The game's own lines at the top of `CREDITS.txt`, in item order (section 3) |
| `BrutalEngineThirdPartyNotice` | `Component` (required, `[A-Za-z0-9._-]{1,64}`) | A licence file the game itself redistributes, copied to `LICENSES/<Component>/<file name>`; BEP0015 for a missing file or a bad `Component` |
| `BrutalEngineExcludedPackage` | none; the item is a NuGet package id | Removes every runtime file of that package from the output and from the licence set (section 4); the targets add the ImGui native package to it in release builds |

`BrutalEngineVersion` (the Runtime package's version, from the version file) and `BrutalEngineDevelopmentBuild` (`false` exactly when a `RuntimeHostConfigurationOption` item `BrutalEngine.Runtime.DevelopmentBuild` has the value `false`, which the props file adds for `Release`) are computed, not set; a game reads them. Every other property and item the targets use starts with `_BrutalEngine` and is private.

### Diagnostics

Every failure is an MSBuild error with a `BEP` code (BrutalEngine publish) and four digits, logged through `<Error Code="..." File="$(MSBuildProjectFullPath)">`, so IDEs and CI annotate it like a compiler error: `BEP0xxx` property validation, `BEP1xxx` cooking, `BEP2xxx` licence files, `BEP3xxx` exclusions and the output, `BEP4xxx` signing, archives and macOS. Codes are stable and never reused. The cooker's own diagnostics keep their `BEC` codes (section 2). Steps that take time log one high-importance message each, starting `BrutalEngine publish: ` and naming the step (`cook`, `licences`, `symbols`, `sign`, `archive`), which is what the editor shows as progress ([Editor needs](#editor-needs)).

## 2. Cooking on publish

`BrutalEngineCook` runs the asset pipeline note's `assets` command unchanged ([its section 4](asset-pipeline.md#4-the-assets-command), [Packs the publish step writes](asset-pipeline.md#packs-the-publish-step-writes)):

```text
<BrutalEngineCookCommand> assets <BrutalEngineAssetsDirectory>
    -o <PublishDir>game.bepack
    --cache <BaseIntermediateOutputPath><Configuration>/brutal-cook/
    --manifest <BaseIntermediateOutputPath><Configuration>/brutal-cook/game.manifest.json
    [--importers <the Editor/ project's TargetPath>] [--locked] [--warnings-as-errors]
    [--jobs <n>] [--compression <mode>]
```

- **Finding the tool.** The default command is `dotnet tool exec BrutalEngine.Cook@<BrutalEngineVersion> --yes --`, which downloads that exact version of the tool package to the NuGet cache once and runs it, with no install step and no manifest file in the project ([Microsoft: `dotnet tool exec`](https://learn.microsoft.com/dotnet/core/tools/dotnet-tool-exec), .NET 10 SDK and later; `--yes` accepts the download prompt and is available from the .NET 11 SDK, which a game needs anyway because the engine targets `net11.0`). The same page says a local tool manifest that lists the tool decides the version instead; the template writes none, and a developer who adds one pinning another version has chosen to (level 4). The version comes from the Runtime package (section 1), so the cooker is always the one released with the Runtime that reads its packs: lockstep ([ADR-0010](../adr/0010-monorepo-lockstep-packages.md)) with nothing to keep in step by hand. `dotnet` is `$(DOTNET_HOST_PATH)` when MSBuild runs under the .NET CLI, and `dotnet` on the path otherwise. A local tool manifest, which the asset pipeline note expected, was rejected: it is a second file pinning a version the Runtime package already pins, and it drifts when one is updated without the other.
- **The working directory** is the project directory, and the assets folder is passed relative to it when it is inside it, so the cooker's text diagnostics (`assets/sprites/hero.png.meta(4,13): error BEC1002: ...`, MSBuild's canonical form, [asset pipeline section 4](asset-pipeline.md#4-the-assets-command)) name files relative to the project.
- **Diagnostics become MSBuild errors** through the `Exec` task, which recognises the canonical `file(line,col): error CODE: text` form in a tool's output and logs each line as an error or warning with its file, position and code ([Microsoft: Exec task](https://learn.microsoft.com/visualstudio/msbuild/exec-task), `IgnoreStandardErrorWarningFormat`, left at `false`; [MSBuild diagnostic format](https://learn.microsoft.com/visualstudio/msbuild/msbuild-diagnostic-format-for-tasks)). Publishing uses the text form, not `--diagnostics json`: the JSON lines are for the editor, which parses them itself ([Editor needs](#editor-needs)). Info lines are logged as normal-importance messages, the `BEC0001` summary as high importance.
- **Exit codes.** `Exec` runs with `IgnoreExitCode="true"` and the target maps the code to one error after the cooker's own lines: 3 is BEP1003 (an input is missing), 4 BEP1004 (the pack, a sidecar or the cache can't be written), 5 BEP1005 (internal error or importer clash, "see the cooker's output above"), 6 BEP1006 (`--locked` found sidecars to change: "run a publish without BrutalEngineCookLocked, or open the project in the editor, and commit the .meta files"), 7 BEP1007 (asset errors, each listed above), 8 BEP1008 (the cache is in use: "another publish of this project is running; publishes of one project share obj/<Configuration>/brutal-cook/ and run one at a time"), 9 BEP1009 (cancelled), 64 BEP1064 (usage: a bug in these targets or a bad `BrutalEngineCookCommand`), and any other code BEP1099 naming it. **Any non-zero code fails the publish**, and the cooker leaves the previous pack untouched on every failure.
- **Importers.** When the project has exactly one `Editor/*.csproj`, the target builds it first (the `MSBuild` task, the same configuration, no runtime identifier, `PublishAot` false) and passes its `TargetPath` as `--importers`, as the asset pipeline note says ([User importers](asset-pipeline.md#user-importers)); two or more is BEP1010 naming them, the project note's rule ([section 5](project.md#5-assemblies)). The editor assembly is passed to the cooker only: it is never in the game's references, so never in the output (section 4).
- **The cache** is `obj/<Configuration>/brutal-cook/`, the asset pipeline note's place, shared by every runtime identifier because the pack doesn't depend on it, so publishing win-x64 then linux-x64 cooks once. The manifest is written there too, for CI's comparisons; it is never shipped.
- **Where the pack lands and how it is read.** `game.bepack` is written straight into the publish folder, next to the executable, which is `res://` in a release build ([platform note, section 5](platform.md#5-virtual-file-system)); the host opens `res://game.bepack` and mounts it ([asset database note, default wiring](assets.md#default-wiring), point 4; [packs under `res://`](assets.md#packs-under-res)). The pack goes in after the SDK has copied the publish files, so it is never in `ResolvedFileToPublish` and a cook failure can't leave a half-copied output. A publish with cooking off deletes a `game.bepack` an earlier publish left in the same folder, so the output never holds a stale pack.
- **One pack in M2.** The pack's name is fixed: the asset database's default wiring opens `res://game.bepack`. Several packs (per level, downloadable content) need two things that don't exist: a cook of part of the assets folder that keeps paths relative to the whole folder (a pack cooked from `Assets/Level2` would otherwise give `res://` paths that differ from development), and a host that mounts more than one pack by default. Both are deferred to the milestone that needs them, with a [follow-up](#follow-ups); until then a game that wants more packs runs its own cook target after `BrutalEngineCook` and mounts them itself (level 3, [Levels of control](#levels-of-control)).
- **Nothing else is cooked here.** Shaders the engine ships are committed SPIR-V embedded in its assemblies ([ADR-0012](../adr/0012-m1-shader-cooking.md)); a game's own shaders are assets in the same pack.

## 3. Licence and credit files

`BrutalEngineCollectLicenceFiles` generalises the samples' target (`samples/Directory.Build.targets:32-106`). Its package set is every package that contributes a runtime asset (`RuntimeCopyLocalItems`, `NativeCopyLocalItems` and `RuntimeTargetsCopyLocalItems` after `ResolvePackageAssets`, as today), minus `BrutalEngineExcludedPackage` items. Managed packages count although NativeAOT compiles their code into the executable: their code still ships.

- **BRUTAL's packages** (id starting `Ahwoo.Brutal.`, ignoring case): every package's `NOTICE.txt` and `LICENSE.txt` must exist (BEP2001 `BRUTAL package without NOTICE.txt: <path>`) and be byte-identical to the others' (BEP2002 listing every copy with its SHA-256, as today); one copy of each goes to the output root. Each package's `LICENSES/` folder is copied to `LICENSES/<package id>/`, keeping its subfolders. The id is spelled as the package's nuspec spells it (the v0.2.0 output has `LICENSES/Ahwoo.BRUTAL.Sdl/`), so two packages can't collide on a case-insensitive file system. No package at all is BEP2003.
- **BrutalEngine's packages** (id starting `BrutalEngine.`): a package's `LICENSES/` folder, when it has one, is copied to `LICENSES/<package id>/` the same way. That is the slot for third-party data an engine package redistributes; the first is the Unicode data in `BrutalEngine.Text` (below). BrutalEngine's own MIT licence goes to `LICENSES/BrutalEngine/LICENSE.txt`: MIT requires its copyright and permission notice in "all copies or substantial portions of the Software" (`LICENSE:12-13`), and a game's executable holds the engine's code. Engine packages carry it as `BRUTALENGINE-LICENSE.txt` at the package root, packed from the repository's `LICENSE` by `src/Directory.Build.props` next to `NOTICE.txt` (`src/Directory.Build.props:76`); the package keeps its `MIT` licence expression (`src/Directory.Build.props:44`). Every engine package's copy must be identical (BEP2004). In-repo projects read the repository's `LICENSE` instead, as the samples' target does.
- **The game's own notices:** each `BrutalEngineThirdPartyNotice` item, copied to `LICENSES/<Component>/`.
- **Output layout:** `NOTICE.txt`, `LICENSE.txt` and `CREDITS.txt` next to the executable; `LICENSES/` beside them. The folder is `LICENSES/`, upper case, not docs/06's `licenses/`: BRUTAL's packages name the folder `LICENSES/` (BRUTAL `LICENSE.txt` clause 4.0), the samples' output and both workflows' checks already use it, and Linux file names are case-sensitive, so one spelling everywhere avoids a folder that a check can't find. Changing docs/06 is a [follow-up](#follow-ups).
- **`THIRD-PARTY-NOTICES.md`** ([Repository layout](../04-repo-layout.md), the root file for "everything else we redistribute") is a repository document and isn't copied into games: what a game redistributes is exactly the per-package `LICENSES/` folders above, so a notice that lives only in a root file would be missed by the build. The file is still the place to list, for readers of the repository, what each engine package redistributes.
- **Turning it off.** `BrutalEngineLicenceFiles=false` (or `BrutalEnginePublishSteps=false`) skips all of this and logs BEP2010 as a warning: `Licence files are off: the game must meet BRUTAL LICENSE 1.0, 2.1, 2.3 and 4.0, FreeType's and BrutalEngine's licence terms itself (docs/01, Licensing obligations).` As with the splash, it is the developer's choice and responsibility ([Vision, licensing obligations](../01-vision-and-scope.md#licensing-obligations)).

### The licence-duty table

Each duty maps to a file in the output and to the test that checks it (the tests are section 12's; "PO" rows run on the published sample game, "LT" rows are MSBuild target tests).

| Duty | Source | Output | Test |
|------|--------|--------|------|
| BRUTAL LICENSE 1.0: the copyright and permission notice in all copies | BRUTAL `LICENSE.txt:12-13` | `LICENSE.txt`, byte-identical to the packages' | LT-LIC-1 (copied, identical-copy check, missing file), PO-LIC (bytes equal the package's) |
| BRUTAL LICENSE 2.1: the copyright notice in the credits | BRUTAL `LICENSE.txt:20-21` | `CREDITS.txt`, the line read from `LICENSE.txt` (the line holding `is Copyright (c)`), plus the Credits API in M5 ([runtime note](runtime.md#licence-duties)) | LT-CRED-1 (exact text), PO-LIC |
| BRUTAL LICENSE 2.2: the logo before gameplay | BRUTAL `LICENSE.txt:23-28` | no file: the splash ([runtime note, section 5](runtime.md#5-the-splash)) | the runtime note's splash tests and CI runs |
| BRUTAL LICENSE 2.3: `NOTICE.txt` alongside the product | BRUTAL `LICENSE.txt:30-31` | `NOTICE.txt` | LT-LIC-1, PO-LIC |
| BRUTAL LICENSE 4.0: third-party components listed with their licences in `LICENSES/` | BRUTAL `LICENSE.txt:41-43` | `LICENSES/<package id>/...` for every shipped BRUTAL package, and none for an excluded one | LT-LIC-2 (set equals the shipped packages), PO-LIC (exact list) |
| SDL_mixer 3.2.4 and its decoders (stb_vorbis, dr_flac, dr_mp3), shipped with `Audio.Sdl3` ([ADR-0017](../adr/0017-audio-decoding.md), Consequences, "Licence notices") | `Brutal.Sdl.Mixer/LICENSES/BRUTAL-SDL-MIXER-THIRD-PARTY-NOTICES.txt:12`, `:41` | `LICENSES/Ahwoo.BRUTAL.Sdl.Mixer/` and `LICENSES/Ahwoo.BRUTAL.Sdl.Mixer.Native/` (the two packages ship different files under one name); a courtesy line in `CREDITS.txt` (the zlib licence asks for none) | LT-LIC-2 with an audio scratch project, PO-LIC |
| FreeType, FTL: the disclaimer in the distribution documentation, and the credit | `Brutal.FreeType/LICENSES/FTL.txt:116-118`, `Brutal.FreeType/LICENSES/FTL.txt:35-38` | `CREDITS.txt`'s FreeType lines (below), and `LICENSES/Ahwoo.BRUTAL.FreeType/` with `FTL.txt` and the package's notices; zlib and libpng in their packages' folders ([text note, licence duties](text.md#11-licence-duties)) | LT-CRED-2 (lines present exactly when the package ships), LT-CRED-4 (the text is still in the package's notices), PO-LIC |
| The Unicode data in `BrutalEngine.Text` (Unicode License V3: the notice with all copies of the data or in associated documentation; [text note, the UAX #14 subset](text.md#the-uax-14-subset), "Licence") | the text note, which leaves this licence reading to the maintainer; the licence text itself is the Text issue's | `LICENSES/BrutalEngine.Text/` (the slot above) and a `CREDITS.txt` line. **The wording and whether the notice also goes elsewhere (the text note proposes the engine's `NOTICE.txt`) are the maintainer's decision, pending** | LT-LIC-3 (the folder is copied when Text ships), PO-LIC; the line's text is added to LT-CRED-1 when decided |
| BrutalEngine, MIT: the copyright and permission notice in all copies | `LICENSE:12-13` | `LICENSES/BrutalEngine/LICENSE.txt`, byte-identical to the repository's `LICENSE`, and the copyright lines in `CREDITS.txt` | LT-LIC-4, PO-LIC |

The engine's `NOTICE.txt` is BRUTAL's notice, byte-identical to the one in BRUTAL's packages, and every engine package carries it (`src/Directory.Build.props:76`). If the maintainer puts the Unicode notice into it, the engine packages' copy would differ from BRUTAL's, so it could no longer stand for BRUTAL's `NOTICE.txt` in a game's output; that is why the slot above is a separate file. Section 3's identical-copy check reads only BRUTAL's packages and isn't affected either way.

### `CREDITS.txt`

Generated in `obj/` and copied like the other files. The copyright and licence lines are read from the files that hold them, never retyped, except the FreeType lines, which are constants checked against the package's notices on every BRUTAL update (LT-CRED-4), because they are wrapped across lines there (`Brutal.FreeType/LICENSES/BRUTAL-FREETYPE-THIRD-PARTY-NOTICES.txt:35-38`). Line ends follow the **target**: CRLF for `win-*`, LF otherwise, so the same publish on either host gives the same bytes. Sections appear in this order, each followed by one blank line; a section whose package isn't shipped is left out:

```text
<BrutalEngineCreditsTitle>
<each BrutalEngineCreditLine, in item order>

Built with BrutalEngine:
<every line of the engine LICENSE that starts "Copyright (c)">
BrutalEngine is under the MIT License; its licence is in LICENSES/BrutalEngine/LICENSE.txt.

Built with BRUTAL:
<the line of BRUTAL's LICENSE.txt holding "is Copyright (c)">
BRUTAL's licence is in LICENSE.txt, its notice in NOTICE.txt, and the licences of the third-party components it redistributes in LICENSES/.

FreeType:
Portions of this software are copyright © 2026 The FreeType Project (https://freetype.org). All rights reserved.
This software is based in part of the work of the FreeType Team.

Audio decoding:
This product uses SDL_mixer with stb_vorbis, dr_flac and dr_mp3; their licences are in LICENSES/Ahwoo.BRUTAL.Sdl.Mixer.Native/.

Unicode data:
<pending the maintainer's decision (the table above)>
```

The file is UTF-8 without a byte-order mark (the FreeType line has a `©`). The engine's copyright lines are every `Copyright (c)` line of its `LICENSE`, as the samples' target reads them (`samples/Directory.Build.targets:95`), so adding a holder needs no change here. Errors: BEP2005 when BRUTAL's `LICENSE.txt` doesn't have exactly one copyright line, BEP2006 when the engine's has none, as the samples' target fails today.

## 4. What Release output excludes

A **release build** here is one with `BrutalEngineDevelopmentBuild` false: by default every `Release` build (the props file's switch), and never one whose game turned the switch back on. Each exclusion and its proof:

| Excluded | How | Proof |
|----------|-----|-------|
| The ImGui natives (`imgui.dll`, `libimgui.so`) | In a release build `BrutalEngineExcludedPackage` gets `Ahwoo.BRUTAL.ImGui.Native` (the native package only, as the debug overlay note asks: `docs/design/debug-overlay.md:271`), which removes its files from `ReferenceCopyLocalPaths` (build) and `ResolvedFileToPublish` (publish), matched by the items' `NuGetPackageId` metadata, and drops its `LICENSES/Ahwoo.BRUTAL.ImGui.Native/` folder. The managed binding `Ahwoo.BRUTAL.ImGui` is not excluded: `BrutalEngine.DebugOverlay.dll` references it (`src/BrutalEngine.DebugOverlay/Overlay.cs:5`), so a JIT release build or publish, where no trimmer runs, keeps `Brutal.ImGui.dll` and its licence folder; with the switch off the overlay never starts, so the missing native is never loaded ([runtime note, section 9](runtime.md#9-the-debug-overlay)). Under NativeAOT no managed assembly is in the output and the trimmer removes the overlay's code | LT-EXC-1 (the native removed in Release, kept in Debug and with the switch on; `Brutal.ImGui.dll` kept in a JIT Release build); PO-EXC (no `imgui` native and no `Ahwoo.BRUTAL.ImGui.Native` licence folder in the list; the NativeAOT map file holds no symbol of the `Brutal.ImGui` assembly) |
| Importer, cooker and Slang code and natives (`BrutalEngine.Importers*`, `BrutalEngine.Cook`, `Ahwoo.Brutal.Slang*`, `Ahwoo.Brutal.Stb*`; [Tech stack](../02-tech-stack.md#brutal-packages-used): Slang and stb are cook-time only) | Not referenced: the game references Importers only in its Debug configuration ([asset pipeline section 7](asset-pipeline.md#7-packaging)). A guard turns a mistake into an error: a release publish whose package set holds any of these ids, or whose output holds an assembly named `*.Editor`, fails with BEP3001 naming the package and the reference that brought it | LT-EXC-2 (a Release scratch project referencing Importers unconditionally fails with BEP3001); the asset database note's check on the sample game ([section 7](assets.md#7-development-mode)); PO-EXC |
| XML documentation | `PublishDocumentationFiles` defaults to `false` in the props file, before the SDK's default, which sets it only when it is empty and from it `PublishDocumentationFile` and `PublishReferencesDocumentationFiles` (`Microsoft.NET.Sdk.BeforeCommon.targets`, SDK 11.0.100, lines 319 to 321) | LT-EXC-3; PO-EXC (no `*.xml`) |
| Symbol files | Below | LT-SYM rows; PO-EXC (no `*.pdb`, `*.dbg`) |

**Symbols.** NativeAOT writes the executable's debug information to a separate file, `.dbg` on Linux and `.pdb` on Windows ([Microsoft: Native AOT deployment, "Native debug information"](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#native-debug-information)), and the ILCompiler's `NativeCompile` target adds it to `ResolvedFileToPublish` (`Microsoft.NETCore.Native.Publish.targets` in the `Microsoft.DotNet.ILCompiler` 11.0.1 package); the engine assemblies' `.pdb` files are added too, although their code is compiled into the executable (the v0.2.0 outputs above). Players need none of them, and crash reports are only useful with the executable's. So:

- `separate` (default): every `.pdb` and `.dbg` is removed from `ResolvedFileToPublish`; the executable's symbol file is copied to `BrutalEngineSymbolsDirectory` instead, and with an archive it is also archived as `<BrutalEngineArchiveName>-symbols.zip` or `.tar.gz` next to the game's. The engine assemblies' PDBs are dropped under NativeAOT (their code is in the executable, so the executable's file covers it) and kept in the symbols folder under JIT.
- `keep`: the SDK's behaviour, every symbol file in the output.
- `delete`: removed and not copied.

Keep the symbols of every build you ship: a crash report's native stack can only be read with the matching file ([runtime note, section 6](runtime.md#6-crash-reports)). macOS `.dSYM` folders are treated as symbol files too, unverified.

## 5. Output and archives

**Folder.** The publish folder (`bin/Release/net11.0/<rid>/publish/` by default, or `-o`) holds, flat:

| File | win-x64 | linux-x64 |
|------|---------|-----------|
| The executable | `<AssemblyName>.exe` | `<AssemblyName>`, mode `0755` |
| BRUTAL natives of the shipped packages, exactly as their packages name them | `SDL3.dll`, `VulkanEx.dll`, `vma.dll`, then with M2's modules `SDL3_mixer.dll` and the FreeType, zlib and libpng libraries | `libSDL3.so`, `libSDL3.so.0`, `libSDL3.so.0.4.12`, `libVulkanEx.so`, `libvma.so`, then `libSDL3_mixer.so*` and the FreeType family |
| The cooked pack | `game.bepack` when cooked | same |
| The project file | `brutal.project.json`, byte-identical to the project's, when the project has one ([project note, published builds](project.md#published-builds)) | same |
| Licence files | `LICENSE.txt`, `NOTICE.txt`, `CREDITS.txt`, `LICENSES/...` (section 3) | same |
| Anything the game adds | its own `None`/`Content` items with `CopyToPublishDirectory`, or `ResolvedFileToPublish` items | same |

Natives stay next to the executable, never in a subfolder: BRUTAL's Linux natives find each other through `RUNPATH $ORIGIN` (`libSDL3_mixer.so.0.2.4` needs `libSDL3.so.0` and has `RUNPATH [$ORIGIN]`, read with `readelf -d` from `Ahwoo.Brutal.Sdl.Mixer.Native` 2026.10.3; the issue for this note records the same for `libfreetype.so.6.20.6` in `Ahwoo.Brutal.FreeType` 2026.10.2), and the published executable loads them from its own folder, as HelloWindow's NativeAOT build does in CI on Windows and Linux. The executable itself needs no rpath. NuGet copies the three `libSDL3.so*` names as three files, not links (the v0.2.0 zip holds three 4.2 MB copies); the output keeps them, because each name is the one some loader asks for, and a game can drop one through its own `ResolvedFileToPublish` edit at its own risk.

**Runtime requirements**, which the template's README and the manual state: 64-bit Windows with a Vulkan 1.3 driver (the loader comes with the driver; CI runs Windows Server 2025, and the oldest supported Windows version isn't recorded yet); Linux x64 with glibc 2.34 or newer (recorded on the reference machine, [Roadmap, M0](../09-roadmap.md#m0-foundations-and-proof-of-platform-01)), a Vulkan 1.3 loader (`libvulkan.so.1`, Debian and Ubuntu's `libvulkan1` package) and driver, and an X11 or Wayland session.

### Archives

With `BrutalEngineArchive` set, `BrutalEngineArchive` (the target) writes `<BrutalEngineArchiveDirectory><BrutalEngineArchiveName>.zip` or `.tar.gz` from the finished folder, every file under one top-level folder named `<BrutalEngineArchiveName>/`, as `release.yml` lays out its zips today. It runs a new cook-tool verb, because the BCL has the writers (`ZipArchive`, `System.Formats.Tar`) and MSBuild has no deterministic archive task; the tool is found as for cooking (section 2), so a game without assets downloads it too when it archives, and BEP1002 applies the same way:

```text
brutal-cook archive --format <zip|tar.gz> --root <name> -o <file> [--executable <relative path>]... [--mtime <unix seconds>] <dir>
```

- **Entries** are every file and directory under `<dir>`, sorted by their `/`-separated relative path in ordinal order, directories before their contents. A symbolic link is an error (exit 3: NuGet and the SDK create none, so one means something else wrote into the folder).
- **Times:** every entry gets `--mtime`, by default `SOURCE_DATE_EPOCH` when that environment variable is set ([reproducible-builds.org: SOURCE_DATE_EPOCH](https://reproducible-builds.org/specs/source-date-epoch/)) and otherwise 1980-01-01T00:00:00Z, the earliest time a zip entry can hold.
- **Modes:** `0755` for directories and for each `--executable` (the targets pass the game's executable for `linux-*`), `0644` for every other file, whatever the folder held (NuGet leaves natives at `0744`); owner and group 0 with empty names. Zip entries record the mode in the external attributes with "version made by" Unix, so `unzip` restores the executable bit, as `release.yml`'s zips do now.
- **Formats:** zip with Deflate at `CompressionLevel.SmallestSize`; tar in ustar format (a path that doesn't fit ustar's 155-byte prefix and 100-byte name is exit 4 naming it), gzip-compressed with no file name and a header time of 0. These follow the reproducible-builds archive rules ([reproducible-builds.org: archive metadata](https://reproducible-builds.org/docs/archives/)) without needing GNU tar's options on every host.
- **Determinism:** for one tool build and one .NET runtime version, the same folder gives byte-identical archives whatever the file system's order, times, owner or umask. Archives of different RIDs are made on their own OS and aren't compared across OSes (the gzip header's OS byte is zlib's build constant, from zlib's documentation, not checked).
- **Exit codes:** 0, 3 (the folder is missing, or holds a link), 4 (the archive can't be written, or a path doesn't fit), 64 (usage). The archive is written to `<file>.tmp` and renamed, so a failure leaves no partial archive. The target turns any non-zero exit into BEP4201, naming the archive and the code, after the verb's own message, and the publish fails.
- **AppImage** is deferred, not in M2: it needs `appimagetool` and the AppImage runtime, a new third-party dependency to pin and redistribute, which is the maintainer's decision; the folder and `.tar.gz` meet docs/06's Linux row without it. It is a [follow-up](#follow-ups).

## 6. Signing

Windows Authenticode is designed in and skipped until a certificate exists ([CI/CD and release, Code signing](../06-ci-cd-and-release.md#code-signing)):

- `BrutalEngineSign` runs for `win-*` publishes after cooking and before archiving. With `BrutalEngineSignCommand` set, it runs the command once per file to sign, the executable and every `.dll` in the output, with the file's full path appended in quotes; a non-zero exit is BEP4003 naming the file. Signing natives BRUTAL built is allowed by their licences and keeps SmartScreen and enterprise policies from flagging them; it is the game's choice through the same command.
- With no command and `BrutalEngineSigning=auto`, the target logs a high-importance message: `BrutalEngine publish: sign skipped: <exe> is not signed. Players may see a SmartScreen warning. Set BrutalEngineSignCommand to sign (docs: Code signing).` It is a message, not an MSBuild warning, so projects that treat warnings as errors (this repository's samples do) still publish. In CI the publish jobs turn the same condition into a visible `::warning::` annotation ([docs/06](../06-ci-cd-and-release.md#code-signing): "skipped with a visible warning"). `required` makes it BEP4002, for a release pipeline that must not ship unsigned.
- **Where the secrets would live** (named, not configured): a protected GitHub environment `release` with required reviewers, holding `AZURE_TENANT_ID`, `AZURE_CLIENT_ID` and the Trusted Signing account and profile names for OIDC sign-in (no long-lived secret), or `WINDOWS_SIGNING_CERTIFICATE` and `WINDOWS_SIGNING_CERTIFICATE_PASSWORD` for an OV or EV certificate. The signing command reads them from the environment; nothing secret is ever an MSBuild property, because property values appear in logs and binary logs.
- Linux has no platform signing step; the archive's SHA-256 is published with the release instead (a `release.yml` follow-up).

## 7. macOS in M2

The `BrutalEngine.Natives.MoltenVK` package, `natives.yml` and the `.app` bundle target are deferred until a Mac or macOS CI exists ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md), "Revisit when"); the `osx-arm64` RID stays in the build. So `dotnet publish -c Release -r osx-arm64` does what the SDK does plus sections 2 to 4, and the targets add one MSBuild warning, BEP4101:

> `osx-arm64 output is unverified and incomplete: it has no .app bundle, no Vulkan loader and no MoltenVK, so it won't start on a Mac. macOS is best-effort and untested (ADR-0015).`

No archive is made for it with `BrutalEngineArchive=auto`, signing doesn't run, and no CI job publishes it. The manual and the template's README say: "macOS: not supported in 0.3. `dotnet publish -r osx-arm64` produces a folder that can't run yet; nothing on macOS is tested." The editor's Build window shows the same sentence next to the `osx-arm64` target ([project note, schema](project.md#schema)). Nothing here claims anything about macOS.

## 8. The `BrutalEngine` meta-package

M2 creates it: the template needs one package to reference, and docs/03 already says games reference it ([Architecture 3.1](../03-architecture.md#31-layering), "Backends are chosen in the runtime host").

- **The project:** `src/BrutalEngine/BrutalEngine.csproj`, package id `BrutalEngine`, `<BrutalEngineMilestone>2</BrutalEngineMilestone>` (ADR-0016's rule for M2 projects; it never sets `IsPackable` or `BrutalEngineReleaseMilestone`). It has no source files. It still builds an empty `BrutalEngine.dll`, because the architecture tests load every `src/` project's assembly by name (`tests/BrutalEngine.Architecture.Tests/EngineModules.cs:22`), but packs without it (`IncludeBuildOutput` false), so the package is dependencies only. It is an L5 host: its edge to Runtime, in the same layer, is the listed one (the layer map rows above), and its references to lower layers are ordinary downward references the layering rule allows.
- **What it references:** `BrutalEngine.Runtime`, which brings the default backends (Platform.Sdl3 and Graphics.Vulkan today, `src/BrutalEngine.Runtime/BrutalEngine.Runtime.csproj:12`, `:15`; Audio.Sdl3, Input and Assets once the runtime revision adds the default modules), World and the debug overlay (`:18`); and the M2 libraries a game uses directly: `BrutalEngine.Rendering2D`, `BrutalEngine.Text` and `BrutalEngine.Tilemaps`, each added by the issue that creates it or by the meta-package issue if it lands later. **Never** `BrutalEngine.Importers`, `BrutalEngine.Importers.Shaders` or the cooker: a game adds Importers in Debug only (section 9), and the meta-package's own test asserts its dependency list (LT-META). The csproj lists them as `ProjectReference`s, which `dotnet pack` turns into package dependencies.
- **Swapping a backend** (docs/03 3.1): backends are created by the host from `EngineOptions.Backends` ([runtime note, section 1](runtime.md#1-entry-points)); a game that wants another platform or graphics backend references its package and sets the backend in code. The default backend's natives are still in the output, because Runtime references them; a game that never creates the default adds its native packages to `BrutalEngineExcludedPackage` (level 4). A game that wants none of the defaults references the modules it needs instead of the meta-package ([Repository layout](../04-repo-layout.md), "Advanced users can reference individual modules").

## 9. The template

**The package:** `BrutalEngine.Templates`, from `templates/BrutalEngine.Templates/BrutalEngine.Templates.csproj`, a packaging project with `PackageType` `Template`, `IncludeContentInPack` true, `IncludeBuildOutput` false and `ContentTargetFolders` `content` ([Microsoft: .NET templates for authors, "Template packages"](https://learn.microsoft.com/dotnet/core/tools/custom-templates#template-packages)), `<BrutalEngineMilestone>2</BrutalEngineMilestone>`, and no compiled sources (`content/**` is excluded from `Compile`). It is versioned in lockstep with the engine (MinVer, [ADR-0010](../adr/0010-monorepo-lockstep-packages.md)). The template's files say `0.0.0-template` wherever the engine version goes; the package's csproj copies `content/` to `obj/` and replaces that token with `$(PackageVersion)` before packing, so an installed template always references the engine version it shipped with.

```text
templates/BrutalEngine.Templates/
  BrutalEngine.Templates.csproj
  README.md                                    the package's readme
  content/brutalgame/
    .template.config/template.json
    MyGame.csproj  brutal.project.json  README.md  .gitignore  .gitattributes
    Program.cs                                 one line: return GameProject.Run<MyGame>(args);
    Scripts/MyGame.cs                          the game; implements IConfigureEngine for the Debug-only importer
    Assets/Sprites/player.png  Assets/Sprites/player.png.meta
```

**`template.json`:** `identity` `BrutalEngine.Game`, `shortName` `brutalgame`, `name` "BrutalEngine game", `classifications` `["Game", "BrutalEngine"]`, `tags` `{ "language": "C#", "type": "project" }`, `sourceName` `MyGame`, `preferNameDirectory` true, `guids` listing the template sidecar's id (so every instantiation gets new asset ids), and a `restore` post action. Options:

| Option | Type | Default | Effect |
|--------|------|---------|--------|
| `-n, --name` | text | the output folder's name | The project, assembly and game type name. The type name uses the template engine's `safe_name` form (characters not valid in an identifier become `_`); `brutal.project.json`'s `name` uses a `replace` form that turns characters outside `[A-Za-z0-9 ._-]` into `-` |
| `--organization` | text | `MyStudio` | `brutal.project.json`'s `organization`, with the same `replace` form |
| `--style` | choice: `pixel`, `hd` | `pixel` | `pixel`: `window.size` `640x360` and the game's camera `CameraScaling.PixelPerfect` with a 640 x 360 reference size and `PixelsPerUnit` 16, so the template's 16 x 16 sprite is one world unit (`PixelPerfect` needs `PixelsPerUnit > 0`: `docs/design/rendering2d.md:126`, checked by `ComputeView` at `docs/design/rendering2d.md:155`); `hd`: the default window size (the key omitted) and `CameraScaling.HdLetterbox` at 1280 x 720 ([2D renderer note, cameras](rendering2d.md#2-cameras)) |
| `--skip-restore` | bool | `false` | The standard switch for the restore post action |

A name or organization longer than 64 characters after the form still fails at run time with the project file's own message ([project note, failure modes](project.md#6-failure-modes)); the template engine has no length check.

### Generated files

The project note's layout ([section 1](project.md#1-layout)), with these files. **`MyGame.csproj`** (the project note asks for a short csproj: no item lists for folders, which Runtime's props handle; the Debug-only importer reference is the asset pipeline note's, [section 7](asset-pipeline.md#7-packaging)):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <PublishAot>true</PublishAot>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <Using Include="BrutalEngine.Runtime" />
    <PackageReference Include="BrutalEngine" Version="0.0.0-template" />
  </ItemGroup>
  <ItemGroup Condition="'$(Configuration)' == 'Debug'">
    <PackageReference Include="BrutalEngine.Importers" Version="0.0.0-template" />
  </ItemGroup>
</Project>
```

**`Program.cs`**, one line, exactly as the project note gives it ([section 4](project.md#4-gameprojectrun)):

```csharp
return GameProject.Run<MyGame>(args);
```

**`Scripts/MyGame.cs`:**

```csharp
#if DEBUG
using BrutalEngine.Importers;
#endif

/// <summary>The game. Add systems, scripts and assets; see README.md.</summary>
public sealed class MyGame : Game, IConfigureEngine
{
    /// <summary>Engine options on top of brutal.project.json. Debug builds import assets from Assets/ as they change.</summary>
    static EngineOptions IConfigureEngine.Configure(EngineOptions options) =>
#if DEBUG
        options with { AssetImporterFactory = static (logger, assetsDirectory) => DevelopmentImporter.Create(logger, assetsDirectory) };
#else
        options;
#endif
}
```

**The options hook.** The asset pipeline note has the game set `AssetImporterFactory` in an `EngineOptions` `with` expression from Debug-only code ([Handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host)), and the project note promises that `Program.cs` stays one line and that the importer reaches the host "with no line in `Program.cs`" ([under `dotnet run`](project.md#under-dotnet-run)). The game type named in `Main` is the one static link a project has (the project note's reason for `Run<TGame>`), so the hook goes on that type, as a static abstract interface member that `GameProject.Run<TGame>` calls through its type argument: no reflection, no instance, no line in `Program.cs`. The sketch below is what the project note's P4 implements (a [follow-up](#follow-ups)).

```csharp
namespace BrutalEngine.Runtime;

public interface IConfigureEngine                         // implemented by a game type; stateless
{
    static abstract EngineOptions Configure(EngineOptions options);   // returns the options to run with; never null
}

public abstract class Game : IGame, IConfigureEngine     // the existing base class gains the default
{
    static EngineOptions IConfigureEngine.Configure(EngineOptions options) => options;
}

public static class GameProject
{
    public static int Run<TGame>(string[] args) where TGame : IGame, IConfigureEngine, new();
    public static int Run<TGame>(string[] args, Func<EngineOptions, EngineOptions> configure) where TGame : IGame, IConfigureEngine, new();
}
```

- **Optional for a game.** `Game` implements the member explicitly as the identity, so a type deriving from `Game` that does nothing gets the options unchanged. A game that wants the hook lists `IConfigureEngine` again in its own base list and implements the member explicitly, as the template's `MyGame` does; listing the interface again is C#'s interface re-implementation, which maps the member to the derived type's implementation for that type ([C# specification, interface re-implementation](https://learn.microsoft.com/dotnet/csharp/language-reference/language-specification/interfaces#1967-interface-re-implementation)); a static member implements a static abstract interface member by the same rules as an instance member does ([C# 11 feature specification: static abstract members in interfaces](https://learn.microsoft.com/dotnet/csharp/language-reference/proposals/csharp-11.0/static-abstracts-in-interfaces)). A game that implements `IGame` without deriving from `Game` implements `Configure` itself to use `GameProject` (one line, `=> options`); `GameHost` doesn't need it.
- **Why `static abstract` works under NativeAOT.** A call to a static abstract interface member through a constrained type parameter (`TGame.Configure(options)`) is bound to the type argument's implementation, with no runtime lookup by name ([C# reference: static abstract and virtual members](https://learn.microsoft.com/dotnet/csharp/language-reference/keywords/interface#static-abstract-and-virtual-members)); NativeAOT compiles everything ahead of time ([Native AOT deployment overview](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)); for a reference-type argument such as `MyGame` it compiles one shared canonical body (`Run<__Canon>`, where `__Canon` stands for every reference type) and, for the `Run<MyGame>` instantiation it finds in the program, a generic dictionary built at compile time, through which the shared code reaches `MyGame`'s `Configure` ([ILC compiler architecture: shared generics and canonicalization](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/ilc-architecture.md#shared-generics-and-canonicalization)), so nothing is looked up by name at run time; and Microsoft's NativeAOT guidance for game engines names static abstract interface members as a pattern to prefer ([Microsoft GDK: NativeAOT for gaming](https://learn.microsoft.com/gaming/gdk/docs/gdk-dev/pc-dev/tutorials/get-started-with-custom-engine/native-aot-for-gaming)). `static abstract`, not a `static virtual` member with a default body in the interface: the default lives in `Game`, so every call site resolves to a concrete method, and a .NET 9 NativeAOT miscompilation of `static virtual` calls through a type parameter ([dotnet/runtime#110932](https://github.com/dotnet/runtime/issues/110932), closed as fixed) stays irrelevant. Cited, not observed: P4's NativeAOT smoke scenario `generic-static-configure` (section 12) is the first to run it.
- **Order.** `Execute`'s step 3 ([project note, section 4](project.md#4-gameprojectrun)) applies `TGame.Configure`, then the `configure` argument, to the options built from the project file; so the precedence list becomes: `EngineOptions` defaults, `brutal.project.json`, `TGame.Configure`, then the `configure` argument, then `user://engine.json`, then the command line. A null return throws `InvalidOperationException` before anything starts, as a null from `configure` does. `GameProject.Execute(IGame, GameProjectOptions)` takes an instance, not a type argument, so it doesn't call the hook; its caller (the editor, or a level-4 host) sets `Configure` in `GameProjectOptions` instead, and the editor calls the game type's hook itself, as it finds the game type ([project note, inside the editor](project.md#inside-the-editor)).

The game type is in the global namespace, so the one line in `Program.cs` names it without a `using`. `DevelopmentImporter.Create(logger, assetsDirectory)` is the asset pipeline note's signature with its optional third argument left out. Which members the game file draws with (a sprite from `res://Sprites/player.png` through the default Assets and Rendering2D modules, in the camera `--style` picks) is written by the template issue against the merged 2D renderer and runtime revision APIs; this note fixes what the game does: show the sprite centred, and nothing else.

**`brutal.project.json`** (`--style pixel`; with `hd` the `window` group is left out, as the canonical writer omits defaults, [project note, schema](project.md#schema)):

```json
{
  "formatVersion": 1,
  "name": "MyGame",
  "organization": "MyStudio",
  "engineVersion": "0.0.0-template",
  "window": {
    "size": "640x360"
  }
}
```

The other files:

- **`Assets/Sprites/player.png`**: a 16 x 16 sprite drawn for the template and committed under the engine's MIT licence, and **`player.png.meta`**, the `image` importer's sidecar with one `TXTR` asset, written by `brutal-cook meta` and committed byte for byte ([asset pipeline section 1](asset-pipeline.md#1-meta-files)), its id listed in `guids`.
- **`.gitignore` and `.gitattributes`** exactly as the project note gives them ([`.gitignore` and `.gitattributes`](project.md#gitignore-and-gitattributes)); a test compares the bytes.
- **`README.md`**: how to run (`dotnet run`), publish (`dotnet publish -c Release -r win-x64` or `linux-x64`) and test; the runtime requirements (section 5); the macOS sentence (section 7); and the licence duties: "Your published game includes BRUTAL's licence, its NOTICE.txt and the credits file the build generates. BRUTAL's licence requires its logo before gameplay (the engine's splash shows it) and its copyright notice in your credits. Keep these unless you have Ahwoo's written permission; see BrutalEngine's docs/01, Licensing obligations." This file is an addition to the project note's layout (a [follow-up](#follow-ups) records it there).
- **No `Tests/` folder in M2.** The project note has the template create `Tests/` with a project that references the testing package, which is M3's ([its section 5](project.md#5-assemblies)); the template adds it when that package exists. **No solution file** at the root (the project note's rule) and **no `Editor/` folder** (the editor or the user adds one).

**Wiring the M2 services.** The template targets the Runtime's built-in default modules (Input, Audio, Assets) and `AssetImporterFactory`, which the runtime revision adds ([project note, what it needs from the Runtime](project.md#what-it-needs-from-the-runtime); [asset database note, default wiring](assets.md#default-wiring)). Its issue is blocked by them and waits; it never generates game-side wrapper modules for missing defaults, because every generated project would then need migrating when the defaults land.

## 10. The ship gate for `tools/` and `templates/`

The gate selects packages from `src/*/*.csproj` only today: the architecture tests list `src/` projects (`tests/BrutalEngine.Architecture.Tests/Repository.cs:48-58`), `check-packages.sh` reads the release milestone from `src/Directory.Build.props` (`.github/scripts/check-packages.sh:36`) and expects only `src/*/*.csproj` (`.github/scripts/check-packages.sh:70`), and nothing outside `src/` can pack, because the root props make every project unpackable (`Directory.Build.props:33`) and tools say so again (`tools/Directory.Build.props:11`). The meta-package is under `src/` and needs nothing new. For the three tool projects (the asset pipeline note's rule, [section 7](asset-pipeline.md#7-packaging), adopted unchanged) and the template package:

- **One gate, shared.** The `IsPackable` comparison and the `BrutalEngineCheckMilestone` target (`src/Directory.Build.targets:19-23`, `src/Directory.Build.targets:29`) move unchanged into `src/BrutalEngine.ShipGate.targets`, which `src/Directory.Build.targets` imports for every non-Roslyn project as now. The comparison only ever sets `IsPackable` to `false` (a milestone above the release), so each folder first needs a place where `IsPackable` becomes `true`, evaluated after the folder's `false` and before the gate. MSBuild evaluates properties and imports in the order they appear and the last assignment wins ([property and item evaluation order](https://learn.microsoft.com/visualstudio/msbuild/comparing-properties-and-items#property-and-item-evaluation-order)); `Directory.Build.props` is imported before the project file's body and `Directory.Build.targets` after it ([import order](https://learn.microsoft.com/visualstudio/msbuild/customize-by-directory#import-order)). The order per folder:
  - **`src/` (unchanged):** the root props set `false` (`Directory.Build.props:33`), `src/Directory.Build.props:35` sets `true` for every non-Roslyn project, the csproj declares its milestone, and the gate in `src/Directory.Build.targets` may set `false`.
  - **`tools/`:** the root props set `false`, `tools/Directory.Build.props:11` sets it again (kept, so a tool without a milestone stays unpackable: the build-time-only tools, the editor until its milestone), the csproj may declare `BrutalEngineMilestone`, and `tools/Directory.Build.targets` (new) then sets `true` for a project that declared one **before** it imports the shared gate, which may set it back to `false`. Only a targets file can do this: the milestone is in the csproj, which is evaluated after every props file. Declaring a milestone is how a tool opts into packing.
  - **`templates/`:** `templates/Directory.Build.props` (new) imports the root props and then sets `IsPackable` to `true` for every template project, as `src/Directory.Build.props:35` does for libraries; `templates/Directory.Build.targets` (new) imports the shared gate for every project, so a template project without a milestone fails `BrutalEngineCheckMilestone` and one of a later milestone doesn't pack.

  ```xml
  <!-- tools/Directory.Build.targets -->
  <Project>
    <!-- chain to a parent Directory.Build.targets first, as src/Directory.Build.targets:3-9 does -->
    <PropertyGroup>
      <IsPackable Condition="'$(BrutalEngineMilestone)' != ''">true</IsPackable>
    </PropertyGroup>
    <Import Project="$(MSBuildThisFileDirectory)../src/BrutalEngine.ShipGate.targets" Condition="'$(BrutalEngineMilestone)' != ''" />
  </Project>
  ```

  No csproj sets `IsPackable` itself (the `ShipGateRule` bullet below). The test for the order is `check-packages.sh`'s expected set (the cook tool's packages and the template package are present at the release milestone; a tool without a milestone is absent) together with the probe cases of `.github/workflows/ci.yml:220` run on `tools/BrutalEngine.Cook/BrutalEngine.Cook.csproj` and `templates/BrutalEngine.Templates/BrutalEngine.Templates.csproj` (the "Forcing the exclusion branch" bullet): `1:1:true` and `2:2:true` fail if nothing sets `true`, and `1:2:false` and `2:3:false` fail if `true` is set after the gate instead of before it.
- **Where tools and templates read the release milestone** (the asset pipeline note's open question): from `src/Directory.Build.props`, which stays its only place, as ADR-0016 decision 3 says. `tools/Directory.Build.props` and `templates/Directory.Build.props` (new) set `BrutalEngineReleaseMilestone` with one property function over that file's text, the same single `<BrutalEngineReleaseMilestone>` element `check-packages.sh` reads, and the shared target's validation fails a malformed value as it does for `src/`. Moving the value to the root props would be simpler but changes ADR-0016's decision text, which needs a new ADR; it isn't proposed here.
- **`ShipGateRule`** reads `Repository.ShippedProjects()`: the engine projects, every `tools/*/*.csproj` that mentions `BrutalEngineMilestone`, and every `templates/*/*.csproj`, each held to the same rule (one integer milestone, set once and unconditionally; never `IsPackable` or `BrutalEngineReleaseMilestone`). A template project without a milestone is a violation; a tool without one is skipped (it doesn't pack).
- **`check-packages.sh`** expects, besides the `src/` set: each tool project with a milestone at most the release, by package id, plus `<id>.<rid>` for each runtime identifier in its `ToolPackageRuntimeIdentifiers` when it sets `PackAsTool` (RID-specific tool packages, [Answers](#answers-to-the-asset-pipeline-note)); and each template project likewise. Its self-test gains cases for each (a tool with and without a milestone, RID-specific ids, a template, a template of a later milestone).
- **Packing.** The Linux build job packs `BrutalEngine.slnx`, which gains the template project and the meta-package, as now (`.github/workflows/ci.yml:209`); the `cook` job, the only one that restores the tools ([CI/CD, item 6](../06-ci-cd-and-release.md#ciyml-every-pr-and-every-push-to-main-plus-nightly)), packs `BrutalEngine.Tools.slnx` and uploads `tool-packages`; the packed-set check moves to a step that downloads both artifacts and checks their union. `release.yml` does the same.
- **Forcing the exclusion branch.** The step "Check the ship gate excludes a later milestone" (`.github/workflows/ci.yml:217`) evaluates `IsPackable` on Core with both properties pinned; it gains the same four probes (`.github/workflows/ci.yml:220`) on `tools/BrutalEngine.Cook/BrutalEngine.Cook.csproj` and on `templates/BrutalEngine.Templates/BrutalEngine.Templates.csproj`, so both branches are exercised for each folder before any project there has a later milestone. A global `-p:` property wins over the value read from the file, so the probes pin it the same way; a pinned `BrutalEngineMilestone` also meets `tools/Directory.Build.targets`' condition, so the cook's probes run the folder's real order (`true`, then the gate).

## 11. CI

| Job | Runs | Does |
|-----|------|------|
| `cook` (exists) | as now | Also packs the tools and uploads `tool-packages` (14 days) |
| `publish-<os>` (new), win-x64 on `windows-2025` and linux-x64 on `ubuntu-24.04` | full tier; and on any PR that changes `templates/`, `src/BrutalEngine/`, `src/BrutalEngine.Runtime/build/` or `tools/` (a path set added to `.github/scripts/ci-tier.sh` with its self-test cases) | Restores `tool-packages` into a local feed; publishes the M2 sample game and HelloWindow with NativeAOT (`-p:BrutalEngineCookLocked=true -p:BrutalEngineArchive=auto`, the cook command pointing at the feed); compares the folder with the committed exact file list per sample and RID; the licence, exclusion and project-file checks (PO rows); reads the archive back (every file byte-equal, the executable `0755` on Linux, no other mode); archives the folder a second time and compares SHA-256; runs the published game as HelloWindow's smoke run does (headless on Linux, windowed on Windows, on lavapipe); uploads `game-<sample>-<rid>` (14 days) |
| `template` (new), on both OSes | the same as `publish-<os>` | Downloads `packages` and `tool-packages` into a local feed in `$RUNNER_TEMP` (outside the repository, so its `Directory.Build.props` and `Directory.Packages.props` don't apply); writes a `nuget.config` with that feed and nuget.org mapped by package source mapping; `dotnet new install` the template package; `dotnet new brutalgame -n Rocket` with each `--style`; compares `.gitignore`, `.gitattributes` and `brutal.project.json` with the expected bytes; builds Debug and Release (0 warnings); runs the Debug build with `--no-graphics --frames 3`; publishes Release with NativeAOT and `BrutalEngineCookLocked`; runs the published game (`--headless --frames 240` on Linux, windowed with `--frames` on Windows, as HelloWindow); checks the output has no importer or ImGui file |

- **Until the first nuget.org release** the generated project restores engine packages only from that local feed, which is exactly the PR's own packed packages (the Pack step, [CI/CD, item 5](../06-ci-cd-and-release.md#ciyml-every-pr-and-every-push-to-main-plus-nightly)), so a template change is tested against the engine it ships with. Nothing is published to nuget.org before Ahwoo's agreement on the name and ids ([Vision, licensing obligations](../01-vision-and-scope.md#licensing-obligations)).
- **Time.** Neither job runs in the fast tier, so the fast tier's 3-minute budget holds ([CI tiers](../06-ci-cd-and-release.md#ci-tiers), "Time budget"). The same rule's 2-minute step limit on a warm cache applies: the NativeAOT compiler package and NuGet packages are cached as the smoke job caches them, and a step that grows past the limit is split or moved to the nightly run.
- **`release.yml`** takes its sample archives from these targets (`BrutalEngineArchive=auto`) instead of its own zip step, so the release ships what CI tested; Linux assets become `.tar.gz`, which docs/06 already plans. That change is the CI issue's, with a [follow-up](#follow-ups) for docs/06's text.

## Levels of control

| Level | What it offers here | Through |
|-------|---------------------|---------|
| 1. Use | `dotnet publish -c Release -r <rid>`, or the editor's Build, gives a complete, licence-compliant game; `dotnet new brutalgame` gives a project that runs | the defaults of section 1; the template |
| 2. Configure | Archives, symbols, cooking options, credits title, signing | the properties of [the public MSBuild contract](#the-public-msbuild-contract) |
| 3. Extend | The game's own credit lines and licence files; extra files in the output; more steps before or after any of ours; more packs cooked by the game's own target | `BrutalEngineCreditLine`, `BrutalEngineThirdPartyNotice`; `None`/`Content` items with `CopyToPublishDirectory` or `ResolvedFileToPublish`; `BeforeTargets`/`AfterTargets` on the public target names of section 1 |
| 4. Replace | The game's own packaging; its own cooker; leaving out packages it doesn't use; no meta-package | `BrutalEnginePublishSteps=false` (with BEP2010); `BrutalEngineCookCommand`; `BrutalEngineExcludedPackage`; referencing individual modules |

The extension points are the public properties, items and target names above. They are API under the same promise as code ([ADR-0019](../adr/0019-levels-of-control.md), decision 3): documented in the manual, listed here, changed only with a changelog entry, and each covered by a target test (section 12). Nothing here runs per frame, so the hot-path rules don't apply.

## Editor needs

- **Build from a host process.** The editor's Build and Run (M4, [ADR-0020](../adr/0020-editor-before-1-0.md), decision 3) runs `dotnet publish <project> -c Release -r <rid> -p:BrutalEngineArchive=...` as a child process for each target in `build.targets`. No step needs a terminal: no prompts (`dotnet tool exec --yes`, no `--interactive`), no standard input, and every value comes from properties.
- **Progress and diagnostics it can show.** Progress is the `BrutalEngine publish: <step>` messages (section 1); errors are canonical MSBuild lines with `BEP` codes and the cooker's `BEC` codes with file and position, which the Console shows and opens at the line. For richer cook diagnostics, the editor runs the cooker itself with `--diagnostics json` first ([asset pipeline, Editor needs](asset-pipeline.md#editor-needs)), then publishes. A binary log (`-bl`) is kept for the Console's "details".
- **Cancelling** kills the process tree. The cooker and the archive verb replace their outputs atomically, so a cancelled build leaves the previous pack and archive intact; the publish folder itself can be partly written and is rewritten by the next build.
- **Saved data:** nothing new. `build.targets` is in `brutal.project.json` ([project note](project.md#schema)); everything else is the project's csproj, which the editor doesn't edit.
- **Inside a host it doesn't own:** not applicable; publishing runs in its own process.

## 12. Testing

| Area | Where | Rows |
|------|-------|------|
| MSBuild targets (LT rows) | `tests/BrutalEngine.Publish.Tests` (new), trait `Category=Publish`: each row writes a scratch project in a temporary folder that references `src/BrutalEngine.Runtime` and runs `dotnet msbuild` (evaluation, `-getItem`, `-getProperty`) or `dotnet build`; never NativeAOT. It runs in the `publish-<os>` jobs, and the build-and-test job excludes the trait as it excludes `Gpu`, because each row starts its own `dotnet` process | Validation: one row per property and invalid value, each error code and message; each default (LT-DEF). Licences: LT-LIC-1 (copied; a fake package without `LICENSE.txt` gives BEP2001; differing `NOTICE.txt` copies give BEP2002 listing both); LT-LIC-2 (the `LICENSES/` set equals the shipped packages, an excluded package's folder absent); LT-LIC-3 (an engine package's `LICENSES/` copied); LT-LIC-4 (the MIT text, and BEP2004 for differing copies); LT-CRED-1 (exact bytes for a game with two credit lines, CRLF for win-x64 and LF for linux-x64 from one host); LT-CRED-2 (FreeType and audio sections present exactly when their packages ship); LT-CRED-3 (BEP2005, BEP2006); LT-CRED-4 (the FreeType constants appear in the package's notices, whitespace normalised). Exclusions: LT-EXC-1 (the `Ahwoo.BRUTAL.ImGui.Native` files and licence folder removed for Release, kept for Debug and for Release with the switch turned on; `Brutal.ImGui.dll` kept); LT-EXC-2 (BEP3001 for Importers in Release; an `*.Editor` assembly); LT-EXC-3 (no XML, and the game can turn it back on). Symbols: LT-SYM (each of the three modes; the directory inside the publish folder fails). Cooking: LT-COOK, with `BrutalEngineCookCommand` pointing at a fake cooker script that records its arguments and exits with a chosen code: the arguments for defaults and for a non-default value of each property, one row each; `--importers` with one `Editor/` project and BEP1010 with two; every exit code's BEP error; no cook without an assets folder and the stale pack deleted; BEP1002. Archives and signing: the verb's arguments; signing with a fake command (every file once, BEP4003 on failure, the skip message, BEP4002); BEP4101 for osx-arm64 and no archive. `brutal.project.json` copied byte for byte, and not when absent. The project note's MSBuild rows join this project ([project note, testing](project.md#testing)) |
| The archive verb | `tests/BrutalEngine.Cook.Tests` | Entry order with files created in reverse order; directories before contents; modes (an executable, a native at `0744` written as `0644`); every time equal to `--mtime`, to `SOURCE_DATE_EPOCH`, and to the 1980 default; owner and group 0; zip external attributes and "version made by"; gzip header time 0 and no name; ustar's prefix split and exit 4 for a path that doesn't fit; exit 3 for a link and for a missing folder; two runs over copies of the folder with different times and creation order give identical bytes; extracting gives the same files; usage errors exit 64 |
| Published output (PO rows) | the `publish-<os>` jobs | PO-LIST: the exact sorted file list per sample and RID, committed as `tests/publish/<sample>-<rid>.txt` and regenerated by a script on purpose (a new native is a reviewed change); PO-LIC: `LICENSE.txt` and `NOTICE.txt` byte-equal to a BRUTAL package's, `LICENSES/BrutalEngine/LICENSE.txt` equal to the repository's `LICENSE`, `CREDITS.txt` holding BRUTAL's copyright line and, for the sample game, the FreeType lines; PO-EXC: no `*.xml`, `*.pdb`, `*.dbg`, ImGui native library (`imgui.dll`, `libimgui.so`) or `LICENSES/Ahwoo.BRUTAL.ImGui.Native/` folder, importer, Slang, stb or `*.Editor` file; the NativeAOT map has no `Brutal.ImGui` symbol; PO-ARC: archive read-back and the second-archive SHA-256; the published game runs |
| The options hook (the project note's P4) | `tests/BrutalEngine.Runtime.Tests`, `tests/BrutalEngine.Aot.Smoke` | A `Game` subclass without `IConfigureEngine` runs with the project file's options unchanged; one that re-implements it gets its options, applied before `configure` (one row per order step); a null return throws `InvalidOperationException`; the smoke harness's NativeAOT scenario `generic-static-configure` runs `GameProject.Run<T>` with a game type whose hook sets `FrameLimit` and exits after that frame, so a hook bound to the wrong implementation under NativeAOT fails the run |
| Ship gate | `tests/BrutalEngine.Architecture.Tests`, `.github/scripts/check-packages-test.sh`, the CI probe | `ShipGateTests` rows over fixture trees with a tool and a template project (each rule, as for `src/`); the self-test cases of section 10; `check-packages.sh`'s expected set with the cook tool and the template package; the four probes per folder, whose `true` cases test where `IsPackable` becomes `true` and whose `false` cases test that it happens before the gate (section 10) |
| Meta-package | `tests/BrutalEngine.Publish.Tests` | LT-META: the packed `BrutalEngine` nupkg has no `lib/` and exactly the listed dependencies, none of them Importers or the cooker |
| Template | `tests/BrutalEngine.Publish.Tests` and the `template` job | Content rows with no process: `.gitignore` and `.gitattributes` equal the project note's blocks (read from `docs/design/project.md` as `Repository.ReadDoc` reads docs), `template.json`'s options and `guids`, the version token in every file that needs it, `Program.cs` exactly `return GameProject.Run<MyGame>(args);`; the `template` job's instantiation, build, publish and run |

Mutation self-checks, for example: drop the identical-copy comparison; key the line ends on the host, not the RID; forget to remove the ImGui native from `ResolvedFileToPublish`; keep a file's own mode in the archive; sort entries by creation order.

**What stays unverified:** macOS entirely (section 7); published games on real hardware outside CI, except where an issue records a run on the reference machine; Windows on real hardware until the deferred Windows checks return; signing (no certificate); publishing from Visual Studio's own MSBuild rather than the .NET CLI (the targets use only intrinsic tasks and `Exec`, and `dotnet tool exec` needs the .NET SDK on the path, so it is expected to work, not shown).

## 13. Issue split

Sized from measured files on `main`:

- **A rule** of internal code (one check with its error, one computed item group, one mapping from a property to an argument) is counted like one check of the options validator: `src/BrutalEngine.Runtime/Internal/OptionsValidator.cs` makes 16 throwing checks in 216 lines, tested by 291 lines (`tests/BrutalEngine.Runtime.Tests/Options/OptionsValidatorTests.cs`), so 13.5 source lines and 18.2 test lines per rule. C# rules in the cook tool and in `ShipGateRule` and shell rules in `check-packages.sh` use it as it is.
- **An MSBuild rule** is shorter: the samples' licence target, `samples/Directory.Build.targets:32-106`, is 75 lines for 10 rules (5 `<Error>` checks, the credits text and 4 output item groups), so 7.5 lines per rule, tested at the C# rate (18.2 lines per rule, since its tests are C# tests over scratch projects).
- **A CI step with its check** is counted from HelloWindow's licence and XML steps, `.github/workflows/ci.yml:566-592`: 27 lines for 2 steps, 13.5 per step.
- **Template content** is counted by its lines as section 9 gives them; a fixed part (a writer, the test harness) is named with its own estimate.

| Issue | Scope | Blocked by | Arithmetic | Est. |
|-------|-------|------------|------------|-----:|
| PB1 build(runtime): add the publish targets file and validate its properties | The targets file and its packing, the version file at pack time, `PublishDocumentationFiles` in the props, the 17 properties' validation and the 2 computed properties; `tests/BrutalEngine.Publish.Tests` (project, solution line, the scratch-project harness); the build-and-test job's trait filter | this note | MSBuild 20 rules x 7.5 (150); tests 20 x 18.2 (364); harness 80; project and solution 20 | ~614 |
| PB2 feat(runtime): copy licence files and generate credits | Section 3: BRUTAL's and BrutalEngine's packages, the MIT text packed into engine packages, the game's notices and credit lines, every `CREDITS.txt` section, BEP2001 to BEP2010; the samples switch to it and their target is deleted | PB1 | MSBuild 19 rules x 7.5 (143); tests 19 x 18.2 (346); the samples' target deleted (75) | ~564 |
| PB3 feat(runtime): leave development files and symbols out of release output | Section 4: `BrutalEngineExcludedPackage`, the ImGui native, the tool-only guard, symbols in three modes, `brutal.project.json`; section 7's BEP4101 | PB1 | MSBuild 12 rules x 7.5 (90); tests 12 x 18.2 (218) | ~308 |
| PB4 feat(cook): add the archive verb | Section 5's command line, entries, times, modes, both formats and exit codes | this note | C# 14 rules x 13.5 (189) + zip and tar writers 80; tests 14 x 18.2 (255) + writers 80 x 1.35 (108) | ~632 |
| PB5 feat(runtime): cook, sign and archive on publish | Section 2 (the command, 8 arguments, 9 exit codes, `Editor/`, the skip and stale-pack rules), section 6, the archive call | PB1, PB4; the asset pipeline's K1 and K9 | MSBuild 24 rules x 7.5 (180); tests 24 x 18.2 (437) | ~617 |
| PB6 build: extend the ship gate to tools and templates | Section 10: the shared targets file, the `tools/` and `templates/` props and targets, `ShipGateRule` and its tests, `check-packages.sh` and its self-test, the CI probes | this note | MSBuild 6 rules x 7.5 (45); C# 4 x 13.5 (54); shell 5 x 13.5 (68); tests 15 x 18.2 (273); CI 2 steps x 13.5 (27) | ~467 |
| K14 (the asset pipeline's) build(cook): pack the dotnet tool and the importer libraries | `PackAsTool`, `ToolCommandName`, `ToolPackageRuntimeIdentifiers` and `SelfContained` false on Cook; milestones on all three projects; the library rules for Importers and Importers.Shaders; the `cook` job's pack and upload | PB6; K10 | MSBuild 8 rules x 7.5 (60); tests 8 x 18.2 (146); CI 2 x 13.5 (27) | ~233 |
| PB7 feat: add the BrutalEngine meta-package | Section 8: the project, its references, the Architecture.Tests line, LT-META | PB6; the runtime revision's default modules; the Rendering2D, Text and Tilemaps projects (each added later if not there yet) | MSBuild 4 rules x 7.5 (30); C# 1 x 13.5 (14); tests 5 x 18.2 (91) | ~135 |
| PB8 feat(templates): add the brutalgame template | Section 9: the package project with its token step, `template.json`, the content files, the content tests | PB6, PB7; the project note's P4 (with `IConfigureEngine`); the asset pipeline's P49; the runtime revision (`AssetImporterFactory`, the default modules); the 2D renderer's camera issue | package csproj 40 + `template.json` 70 + content (16 + 1 + 15 + 10 + 15 + 6 + 16 + 25) = 214; tests 150 | ~364 |
| PB9 ci: publish and check the sample game and HelloWindow on Windows and Linux | Section 11's `publish-<os>` jobs, the expected lists and their script, the `ci-tier.sh` path set and self-test cases, `release.yml` on the targets | PB2, PB3, PB5, K14; the M2 sample game | CI 14 steps x 13.5 (189); lists 90; script 40; tier cases 30; `release.yml` 40 | ~389 |
| PB10 ci: instantiate, build, publish and run the template | Section 11's `template` job | PB8, PB9 | CI 12 steps x 13.5 (162); `nuget.config` 15 | ~177 |

PB1, PB2, PB3 and PB5 share the targets file and run one at a time (PB3 can follow PB1 directly). Nothing waits for a freeze.

## Answers to the asset pipeline note

The asset pipeline note leaves four questions here ([section 7](asset-pipeline.md#7-packaging)); its command, exit codes, diagnostics, the `tools/` gate and the Debug-only Importers rule are used unchanged.

1. **Where tools read the release milestone:** from `src/Directory.Build.props`, through `tools/Directory.Build.props` (section 10).
2. **The tool package's shape:** RID-specific tool packages for `win-x64` and `linux-x64` (`ToolPackageRuntimeIdentifiers`), framework-dependent (`SelfContained` false), plus the top-level `BrutalEngine.Cook` package the CLI resolves them through ([Microsoft: RID-specific .NET tools](https://learn.microsoft.com/dotnet/core/tools/rid-specific-tools), .NET 10 SDK and later; framework-dependent platform-specific tools are listed in [What's new in the .NET 10 SDK](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/sdk)). The Slang native package is 99,972,457 bytes packed for three RIDs, and unpacks to 101 MB for linux-x64 and 40 MB for win-x64, so one package for every RID would make each user download all of them. Framework-dependent, because the cooker loads user importer assemblies built for the same .NET as the game. No `osx-arm64` package: nothing is released for macOS (ADR-0015). Since .NET 10, `RuntimeIdentifiers`, which `tools/Directory.Build.props` sets for locked restores, already turns on RID-specific tool packaging ([Microsoft: breaking change, RID-specific tool packages](https://learn.microsoft.com/dotnet/core/compatibility/sdk/10.0/dotnet-tool-pack-publish)); K14 sets `ToolPackageRuntimeIdentifiers` so the packed set is deliberate.
3. **How the publish targets find `brutal-cook`:** `dotnet tool exec BrutalEngine.Cook@<the Runtime package's version> --yes` (section 2), not a local tool manifest.
4. **Several packs:** one pack in M2, `game.bepack`, as that note has it; several packs are deferred (section 2).

## Consistency with the docs and ADRs

| Source | This note |
|--------|-----------|
| docs/06, Game publishing pipeline: Windows folder or zip with the exe, natives, packs, `NOTICE.txt`, `licenses/`, optional Authenticode; Linux folder or `.tar.gz`, `$ORIGIN` for natives, optional AppImage, documented dependencies; the cooker runs in publish; output smoke-tested in CI | Sections 2 to 6 and 11. Deviations, each with its reason: the folder is `LICENSES/` (section 3); AppImage is deferred (section 5); `$ORIGIN` is the natives' own (section 5) |
| docs/06, Code signing: designed in, unsigned with a visible warning | Section 6; the warning is a message locally and an annotation in CI |
| docs/03 3.23: the publish step copies `NOTICE.txt` and every `LICENSES/` file of every native package actually used, and a test checks the output | Section 3 copies them for every package with a runtime asset, managed ones too, minus excluded ones; LT-LIC and PO-LIC |
| docs/03 3.1: games reference the meta-package; backends chosen in the host | Section 8 |
| [ADR-0007](../adr/0007-nativeaot-release.md): NativeAOT is the default release output | The template sets `PublishAot`; CI publishes NativeAOT; JIT publishing still works with the same targets |
| [ADR-0010](../adr/0010-monorepo-lockstep-packages.md) and [ADR-0016](../adr/0016-trunk-based-milestones.md): lockstep versions; the gate | The meta-package, template and tools declare milestone 2 and version with the engine; the release milestone stays in `src/Directory.Build.props` |
| [ADR-0012](../adr/0012-m1-shader-cooking.md): dotnet-tool packaging of the cooker is M2's | Answers, item 2 |
| [ADR-0015](../adr/0015-tested-platforms-windows-linux.md): Windows and Linux tested, macOS best-effort | Section 7; no macOS package, job or claim |
| [ADR-0017](../adr/0017-audio-decoding.md): ship both SDL_mixer packages' notices under `LICENSES/<PackageId>/` | Section 3's table |
| [ADR-0019](../adr/0019-levels-of-control.md), [ADR-0020](../adr/0020-editor-before-1-0.md) | Levels of control; Editor needs |
| [Runtime note](runtime.md#licence-duties): the M2 publish step copies `NOTICE.txt`, `LICENSE.txt` and `LICENSES/` and generates `CREDITS.txt`; ImGui out of release output | Sections 3 and 4 |
| [Project note](project.md#follow-ups): copy `brutal.project.json`; write the template's files as it gives them; no root solution; `$(BrutalEngineAssetsDirectory)` | Sections 5 and 9. `Program.cs` is the project note's one line; the importer reaches the host through the game type's `IConfigureEngine` hook (section 9), which the project note doesn't have yet (a follow-up); `Tests/` waits for M3's testing package |

## Follow-ups

Edits to other documents this note needs, each for its owner (this note's PR changed no other file). Each is marked done where #704 applied it:

- docs/06, Game publishing pipeline: `licenses/` becomes `LICENSES/`; the Linux row's AppImage is "deferred" and `$ORIGIN` is the natives'; the macOS row is marked deferred, as decided for M2. docs/06, `release.yml`: Linux sample assets are `.tar.gz` from the publish targets, with SHA-256 files. Owner: the publishing CI issues of M2, which own docs/06's edits.
- **Done** (#704): docs/04: the MoltenVK line is marked deferred; `THIRD-PARTY-NOTICES.md` is described as the repository's list, with each package's `LICENSES/` as what ships; `templates/` gains `BrutalEngine.Templates/`.
- **Done** (#704): the project note: `IConfigureEngine` and its explicit identity implementation on `Game`; `GameProject.Run<TGame>`'s constraint gains `IConfigureEngine` and its step 3 calls `TGame.Configure` before the `configure` argument; the precedence list gains that step; P4's scope and size gain the hook and its tests, including the NativeAOT scenario `generic-static-configure` (section 9). The hook is the project note's own row, P6, because P4 with it would exceed both PR gates. Also: its layout gains the template's `README.md`; `Tests/` is created from M3.
- **Done** (#704): the runtime revision (#689, merged after this note was drafted; its text has no options hook, so this is a follow-up for the runtime note): `Game` implements `IConfigureEngine` as the identity, and the runtime note's entry points name the hook beside `configure` when it describes `GameProject`'s order.
- **Done** (#704): the asset pipeline note: its packaging section points at this note's answers; the expected local tool manifest is replaced by `dotnet tool exec`.
- The text note: the Unicode notice's wording and place, once the maintainer decides; its "engine's `NOTICE.txt`" proposal against section 3's reason.
- Several packs per game (a partial cook that keeps root-relative paths, and the host mounting more than one pack): an issue in the milestone that first needs them.
- AppImage for Linux: an issue once the maintainer accepts the `appimagetool` dependency.

The last two items are deferred, not applied: several packs wait for the milestone that first needs them, and AppImage for the `appimagetool` decision.

## Not verified

- The note was written before any code: no target, verb, package, template or job here exists, and nothing ran.
- MSBuild, NuGet and SDK behaviour is cited from Microsoft's documentation and the SDK 11.0.100 and ILCompiler 11.0.1 target files, not observed: `buildTransitive` imports, `Exec`'s canonical-error parsing, `NuGetPackageId` metadata on `ResolvedFileToPublish` items for package files, `dotnet tool exec` with an exact version and `--yes`, RID-specific framework-dependent tool packages, the template engine's `guids`, `safe_name` and `replace` forms. The first issue to use each is the first to observe it.
- Calling a static abstract interface member through `TGame` under NativeAOT is cited from Microsoft's C# reference and NativeAOT guidance, not run; P4's `generic-static-configure` scenario is the first run.
- The v0.2.0 file lists and modes were read from the release's zips; `RUNPATH` from the 2026.10.3 SDL_mixer native; the FreeType library's `RUNPATH` is quoted from #292, not re-read.
- The gzip header's OS byte and cross-OS archive bytes aren't claimed.
- Windows and Linux are the tested targets ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)); nothing here claims anything about macOS.
