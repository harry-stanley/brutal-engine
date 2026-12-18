# Design: publishing (`dotnet publish`, the `BrutalEngine` meta-package, `dotnet new brutalgame`)

## Purpose

This note defines what a game gets from `dotnet publish -c Release -r <rid>` on Windows and Linux, the `BrutalEngine` meta-package a game references, the `dotnet new brutalgame` template package, how the ship gate covers them, and the CI jobs that prove them. The roadmap puts "Publishing targets for Windows and Linux ... and `dotnet new brutalgame` template" in M2 ([Roadmap, M2](../09-roadmap.md#m2-2d-essentials-03)); [CI/CD and release, Game publishing pipeline](../06-ci-cd-and-release.md#game-publishing-pipeline-what-game-developers-get) gives the outline this note fills in. Merging this note approves the design; the code issues are drafted from the [Issue split](#13-issue-split).

**Where main is.** 0.2.0 is released and `BrutalEngineReleaseMilestone` is 2 (`src/Directory.Build.props:30`), so milestone 2 work ships in 0.3.0 and the ADR-0016 freeze no longer holds anything back. Today:

- Each sample collects BRUTAL's licence files with its own target, `SampleCollectBrutalLicenceFiles` (`samples/Directory.Build.targets:32-106`): `NOTICE.txt`, `LICENSE.txt` and `LICENSES/<PackageId>/` from every `Ahwoo.Brutal.*` package that contributes a runtime asset, a check that every package's copies are identical, and a generated `CREDITS.txt`. Samples keep XML docs out of publish output with one property (`samples/Directory.Build.props:18`).
- Runtime ships the development-build switch in a props file (`src/BrutalEngine.Runtime/build/BrutalEngine.Runtime.props:19-21`), packed under `buildTransitive/` (`src/BrutalEngine.Runtime/BrutalEngine.Runtime.csproj:44`). The [runtime note](runtime.md#licence-duties) leaves copying the licence files and generating `CREDITS.txt` to "the M2 publish step", and also leaving the native ImGui library out of release output ([runtime note, section 9](runtime.md#9-the-debug-overlay)).
- `release.yml` publishes HelloWindow and SpriteStress with NativeAOT and zips them ([`release.yml`](../06-ci-cd-and-release.md#releaseyml-on-a-v-tag), item 4). The v0.2.0 release assets, read back for this note, show what a Release publish holds today: `HelloWindow-v0.2.0-linux-x64.zip` has 29 files, among them `HelloWindow.dbg` (7.8 MB), the `.pdb` files of eight engine assemblies, `libimgui.so` and the ImGui notices, the files copied from NuGet packages (natives and licence files) with Unix mode `0744`, and no copy of BrutalEngine's own MIT licence text (only its copyright line, in `CREDITS.txt`). The win-x64 zip is the same with `HelloWindow.pdb` (19.5 MB) and `imgui.dll`.
- There is no `src/BrutalEngine` project and no `templates/` folder. The meta-package is already in the layer map as an L5 host (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:44`) with its edge to Runtime (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:69`).

**Related notes.** The [project note](project.md) defines the folder the template writes and asks this note to copy `brutal.project.json` into the output ([its follow-ups](project.md#follow-ups)). The [asset pipeline note](asset-pipeline.md) defines `brutal-cook assets`, its packaging and the Debug-only importer reference, and leaves four questions to this note ([Answers to the asset pipeline note](#answers-to-the-asset-pipeline-note)). The [asset database note](assets.md#default-wiring) mounts the packs this step writes. The [audio note](audio.md) (its [Audio.Sdl3 section](audio.md#6-audiosdl3)) and [ADR-0017](../adr/0017-audio-decoding.md) bring SDL_mixer; the [text note](text.md) brings FreeType and the Unicode line-break data ([its licence duties](text.md#11-licence-duties)); the 2D renderer note (#688, open) defines the cameras the template's `--style` option picks. Where this note relies on that open note, it names what it relied on.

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
| `BrutalEngineExcludedPackage` | none; the item is a NuGet package id | Removes every runtime file of that package from the output and from the licence set (section 4); the targets add the ImGui packages to it in release builds |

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
| The ImGui natives (`imgui.dll`, `libimgui.so`) and the managed ImGui binding | In a release build the targets add `Ahwoo.Brutal.ImGui` and `Ahwoo.Brutal.ImGui.Native` to `BrutalEngineExcludedPackage`, which removes their files from `ReferenceCopyLocalPaths` (build) and `ResolvedFileToPublish` (publish), matched by the items' `NuGetPackageId` metadata, and drops their `LICENSES/` folders. The overlay can't run: its code is removed by the switch ([runtime note, section 9](runtime.md#9-the-debug-overlay)) | LT-EXC-1 (removed in Release, kept in Debug and with the switch on); PO-EXC (no ImGui file and no ImGui licence folder in the list; the NativeAOT map file holds no symbol of the `Brutal.ImGui` assembly) |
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
    MyGame.csproj  Program.cs  brutal.project.json  README.md  .gitignore  .gitattributes
    Scripts/MyGame.cs
    Assets/Sprites/player.png  Assets/Sprites/player.png.meta
```

**`template.json`:** `identity` `BrutalEngine.Game`, `shortName` `brutalgame`, `name` "BrutalEngine game", `classifications` `["Game", "BrutalEngine"]`, `tags` `{ "language": "C#", "type": "project" }`, `sourceName` `MyGame`, `preferNameDirectory` true, `guids` listing the template sidecar's id (so every instantiation gets new asset ids), and a `restore` post action. Options:

| Option | Type | Default | Effect |
|--------|------|---------|--------|
| `-n, --name` | text | the output folder's name | The project, assembly and game type name. The type name uses the template engine's `safe_name` form (characters not valid in an identifier become `_`); `brutal.project.json`'s `name` uses a `replace` form that turns characters outside `[A-Za-z0-9 ._-]` into `-` |
| `--organization` | text | `MyStudio` | `brutal.project.json`'s `organization`, with the same `replace` form |
| `--style` | choice: `pixel`, `hd` | `pixel` | `pixel`: `window.size` `640x360` and the game's camera `CameraScaling.PixelPerfect` with a 640 x 360 reference size; `hd`: the default window size (the key omitted) and `CameraScaling.HdLetterbox` at 1280 x 720 (2D renderer note, #688, open: its `CameraScaling` values) |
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

**`Program.cs`**, one line, with the hook the asset pipeline note needs to hand the host its importer:

```csharp
return GameProject.Run<MyGame>(args, MyGame.Configure);
```

**`Scripts/MyGame.cs`:**

```csharp
#if DEBUG
using BrutalEngine.Importers;
#endif

/// <summary>The game. Add systems, scripts and assets; see README.md.</summary>
public sealed class MyGame : Game
{
    /// <summary>Engine options on top of brutal.project.json. Debug builds import assets from Assets/ as they change.</summary>
    public static EngineOptions Configure(EngineOptions options) =>
#if DEBUG
        options with { AssetImporterFactory = static (logger, assetsDirectory) => DevelopmentImporter.Create(logger, assetsDirectory) };
#else
        options;
#endif
}
```

The game type is in the global namespace, so the one line in `Program.cs` names it without a `using`. The project note writes `Program.cs` as `return GameProject.Run<MyGame>(args);` and says the importer reaches the host "with no line in `Program.cs`"; the asset pipeline note, merged later, has the game set `AssetImporterFactory` in an `EngineOptions` `with` expression from Debug-only code ([Handing the importer to the host](asset-pipeline.md#handing-the-importer-to-the-host)), and the only place a `GameProject` game changes its options is the `configure` argument. So `Program.cs` keeps one line and passes `MyGame.Configure`; the `#if DEBUG` code lives in the game's file, where a beginner can leave it alone. `DevelopmentImporter.Create(logger, assetsDirectory)` is the asset pipeline note's signature with its optional third argument left out. Which members the game file draws with (a sprite from `res://Sprites/player.png` through the default Assets and Rendering2D modules, in the camera `--style` picks) is written by the template issue against the merged 2D renderer and runtime revision APIs; this note fixes what the game does: show the sprite centred, and nothing else.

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

- **One gate, shared.** The `IsPackable` comparison and the `BrutalEngineCheckMilestone` target (`src/Directory.Build.targets:19-23`, `src/Directory.Build.targets:29`) move unchanged into `src/BrutalEngine.ShipGate.targets`, which `src/Directory.Build.targets` imports for every non-Roslyn project as now, `templates/Directory.Build.targets` (new) imports for every project, and `tools/Directory.Build.targets` (new) imports only for a project that declares `BrutalEngineMilestone`. A tool without a milestone stays unpackable (the build-time-only tools, the editor until its milestone); declaring one is how a tool opts into packing.
- **Where tools and templates read the release milestone** (the asset pipeline note's open question): from `src/Directory.Build.props`, which stays its only place, as ADR-0016 decision 3 says. `tools/Directory.Build.props` and `templates/Directory.Build.props` (new) set `BrutalEngineReleaseMilestone` with one property function over that file's text, the same single `<BrutalEngineReleaseMilestone>` element `check-packages.sh` reads, and the shared target's validation fails a malformed value as it does for `src/`. Moving the value to the root props would be simpler but changes ADR-0016's decision text, which needs a new ADR; it isn't proposed here.
- **`ShipGateRule`** reads `Repository.ShippedProjects()`: the engine projects, every `tools/*/*.csproj` that mentions `BrutalEngineMilestone`, and every `templates/*/*.csproj`, each held to the same rule (one integer milestone, set once and unconditionally; never `IsPackable` or `BrutalEngineReleaseMilestone`). A template project without a milestone is a violation; a tool without one is skipped (it doesn't pack).
- **`check-packages.sh`** expects, besides the `src/` set: each tool project with a milestone at most the release, by package id, plus `<id>.<rid>` for each runtime identifier in its `ToolPackageRuntimeIdentifiers` when it sets `PackAsTool` (RID-specific tool packages, [Answers](#answers-to-the-asset-pipeline-note)); and each template project likewise. Its self-test gains cases for each (a tool with and without a milestone, RID-specific ids, a template, a template of a later milestone).
- **Packing.** The Linux build job packs `BrutalEngine.slnx`, which gains the template project and the meta-package, as now (`.github/workflows/ci.yml:209`); the `cook` job, the only one that restores the tools ([CI/CD, item 6](../06-ci-cd-and-release.md#ciyml-every-pr-and-every-push-to-main-plus-nightly)), packs `BrutalEngine.Tools.slnx` and uploads `tool-packages`; the packed-set check moves to a step that downloads both artifacts and checks their union. `release.yml` does the same.
- **Forcing the exclusion branch.** The step "Check the ship gate excludes a later milestone" (`.github/workflows/ci.yml:217`) evaluates `IsPackable` on Core with both properties pinned; it gains the same four probes on `tools/BrutalEngine.Cook/BrutalEngine.Cook.csproj` and on the template project, so the branch is exercised for each folder before any project there has a later milestone. A global `-p:` property wins over the value read from the file, so the probes pin it the same way.

