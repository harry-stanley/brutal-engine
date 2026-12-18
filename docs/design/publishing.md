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

