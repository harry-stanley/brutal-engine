# Design: architecture tests (`tests/BrutalEngine.Architecture.Tests`)

## Purpose

Turns the structural rules of the plan into failing tests, so they hold without relying on review:

- the layering in [Architecture 3.1](../03-architecture.md#31-layering),
- "no backend type leaks upward" (3.1),
- hot-reload readiness: no static mutable state in engine assemblies ([Architecture 3.21](../03-architecture.md#321-hot-reload-readiness)).

These are the rules listed under [Testing strategy: architecture tests](../05-testing-strategy.md#architecture-tests). The fourth rule listed there, that every public type and member is in `PublicAPI.*.txt` and has XML docs, is already enforced by the build on every engine library: RS0016/RS0017 (PublicApiAnalyzers) and CS1591 (`GenerateDocumentationFile`) are errors under `TreatWarningsAsErrors`. The architecture tests don't duplicate it.

## Key types

| Type | Role |
|------|------|
| `EngineLayers` | The single, declarative layer map: every module's layer and kind, plus the same-layer edges that are allowed explicitly |
| `LayerMap` | Lookup over the map, and `Validate()`, which checks the map itself (layers in range, backends in L2 with exactly one abstraction, tools in L6, same-layer edges within one layer and acyclic) |
| `Repository` | Finds the repository by walking up from `AppContext.BaseDirectory` to the folder holding `BrutalEngine.slnx`, and lists the engine projects |
| `EngineModules` | Loads every engine library (each non-Roslyn `src/*/*.csproj`) with its layer map entry |
| `LayeringRule`, `BindingSurfaceRule`, `StaticStateRule` | The rules, as pure functions over names or `Type`s that return every violation as a readable line |

The tests use reflection over the assemblies the test project references. Reflection is fine here: the test project is never AOT-compiled. No third-party architecture-testing package is used.

## The layer map

Every module planned in [Repository layout](../04-repo-layout.md) has an entry, so a new project only has to match its planned entry. A test parses the `src/` and `tools/` folders of the layout tree in docs/04 and fails if the map and the doc disagree in either direction.

| Layer | Modules | Kind |
|-------|---------|------|
| L1 | Core | library |
| L2 | Platform, Graphics, Audio | library (abstractions) |
| L2 | Platform.Sdl3, Graphics.Vulkan, Audio.Sdl3 | backend |
| L3 | World, Rendering2D, Text, Input, Assets | library |
| L4 | Tilemaps, Physics2D, Animation, UI, Particles, Networking | library |
| L4 | DebugOverlay | host |
| L5 | Runtime, `BrutalEngine` (meta-package) | host |
| L6 | Cook, Importers, Editor (`tools/`) | tool |

Kinds: a **backend** may expose binding types. A **host** may reference backends, because backends are chosen in the runtime host (3.1). A **tool** may use any layer, and runtime modules never reference tools.

Allowed same-layer edges, each with the doc that justifies it:

| Edge | Reason |
|------|--------|
| Platform.Sdl3 → Platform, Graphics.Vulkan → Graphics, Audio.Sdl3 → Audio | a backend implements its abstraction |
| Graphics → Platform | the render interface creates swapchains for Platform windows through `IVulkanSurfaceSource` ([platform](platform.md#4-vulkan-surface-source)) |
| Rendering2D → Text | Rendering2D draws text (3.1 diagram, 3.9) |
| Rendering2D → Assets | a sprite region names its member image by `AssetId` ([2D renderer](rendering2d.md#5-atlases-and-sprite-regions)); Assets never references Rendering2D |
| Tilemaps → Physics2D | tilemaps generate collision shapes into Physics2D (3.14) |
| Particles → Physics2D | particles collide against Physics2D (3.18) |
| `BrutalEngine` → Runtime | the meta-package references the host (docs/04) |
| Cook → Importers | the cooker is built on the shared importer library (docs/04) |

Judgement calls:

- **Audio is L2.** The 3.1 diagram shows an audio device at L2 and the mixer at L3, but docs/04 and 3.11 plan one `BrutalEngine.Audio` package (device abstraction plus our mixer) with the `Audio.Sdl3` backend, and 3.1 names it as an abstraction L3 sees. A backend can't depend upwards on its abstraction, so the package is L2.
- **Text is L3**, beside Rendering2D, which the 3.1 diagram describes as "sprites, cameras, text".
- **DebugOverlay is an L4 host.** It reads L3 services and L2 diagnostics (3.20) and is installed by the L5 runtime in development builds. docs/04 gives it the SDL3 platform backend for ImGui, so it may reference backends. It may not expose ImGui types publicly: it isn't a backend. If it ever needs runtime types, it moves to L5 with a listed DebugOverlay → Runtime edge.
- **The meta-package is an L5 host** with a listed edge to Runtime, rather than a seventh layer.
- Same-layer edges the docs don't state yet (for example Rendering2D → World) are not pre-allowed. The PR that adds such a dependency lists the edge in `EngineLayers`, with the doc section that justifies it, or moves the shared code down a layer.

## Rules

**Coverage (`ModuleCoverageTests`, `LayerMapTests`).** Every `src/*/*.csproj` except Roslyn components (`*.Analyzers`, `*.Generators`, recognised by name exactly as `src/Directory.Build.props` does) must be referenced by the test project and be in the layer map, so a new module can't silently escape the rules. A `BrutalEngine` or `BrutalEngine.*` name that isn't in the map fails these tests and the layering rule.

**Layering (`LayeringRule`).** For every engine library, each referenced `BrutalEngine.*` assembly must be in a strictly lower layer, or in the same layer through a listed edge. Backends may be referenced only by hosts and tools, and tools only by tools. The rule checks both the compiled assembly references and the `ProjectReference`s in the project file, because the compiler drops a reference that no code uses but the NuGet package dependency remains. Roslyn components are build-time only and are ignored.

**No binding types in public surfaces (`BindingSurfaceRule`).** In every engine library that isn't a backend (so including Core and the L2 abstractions), no public surface exposes a type from a binding namespace. The public surface is every public type, and every protected nested type of an unsealed public type, with:

- its base type, interfaces and generic constraints,
- the types in its public and protected fields, properties, indexers, events, constructors, methods and operators,
- including types reached through arrays, pointers, by-ref parameters, function pointers and generic arguments.

Protected members of sealed types and `private protected` members don't count. Binding namespaces are `Brutal.<Name>Api` and its sub-namespaces. A search for `namespace Brutal.` across the BRUTAL sources found Box2DApi, FmodApi, GlfwApi, GliApi, GltfApi, ImGuiApi, ImPlotApi, JoltApi, KtxApi, NativeFileDialogApi, NotCursesApi, OpenAlApi, OpenGlApi, RakNetApi, RenderDocApi, SdlApi, ShaderCApi, SlangApi, StbApi, TextureApi and VulkanApi, with sub-namespaces such as `Brutal.VulkanApi.Vma`. The one native binding without the suffix, `Brutal.MeshOptimizer`, is listed explicitly.

**No static mutable state (`StaticStateRule`).** No static field in an engine library may be mutable (neither `const` nor `readonly`) unless its type is a primitive, an enum, or an unmanaged or function pointer, none of which can reference a managed game type. Static auto-properties and field-like events are caught through their backing fields, and named after the property. Compiler-generated types (lambda caches, closures, `<PrivateImplementationDetails>`) are skipped: they hold no engine state. So are types injected by tooling (`InjectedTypes`): today only Microsoft.CodeCoverage's static instrumentation, which `--coverage` uses on Linux and macOS and which adds a `Microsoft.CodeCoverage.Instrumentation.Static.Tracker.StaticManagedTrackerTemplate_<guid>` type with static mutable fields. The list names exact namespaces, and engine types live in `BrutalEngine.*`, so it can't excuse engine code. The binding-surface rule skips the same types. To reproduce locally on Windows, run the tests with `--coverage --coverage-settings` and a settings file that sets `EnableStaticManagedInstrumentation` to true and `EnableDynamicManagedInstrumentation` to false. `static readonly` fields of mutable types (for example a `static readonly Dictionary`) are not flagged. The documented rule is about mutable fields, and such registries are caught in review against 3.21.

**No ObjectPool closure in Core, Platform, Graphics and World (`PackageClosureRule`).** [ADR-0011](../adr/0011-brutal-objectpool-dependency.md) keeps `BrutalEngine.Core`, `BrutalEngine.Platform`, `BrutalEngine.Graphics` and `BrutalEngine.World` free of BRUTAL's `Microsoft.Extensions.ObjectPool` dependency. Every package that brings it (`Ahwoo.Brutal.Logging`, `Localization` and the binding packages) does so through `Ahwoo.Brutal.Strings`, so the rule reads each guarded module's committed `packages.lock.json` and fails if any target framework or RID section resolves `Ahwoo.Brutal.Strings` or `Microsoft.Extensions.ObjectPool` (package IDs compared case-insensitively). Checking the resolved closure catches project references and future BRUTAL dependency changes without a list of allowed packages; BRUTAL's `Core`, `Memory`, `Collections` and `Concurrency` stay allowed. The guarded projects are found among the engine projects (`src/*/*.csproj`), so a module such as Graphics is checked as soon as its project exists; until then the test reports it as not created yet. A guarded project without a lock file fails, because the rule couldn't see its packages.

**No reference to a later milestone's library (`MilestoneReferenceRule`).** [ADR-0016](../adr/0016-trunk-based-milestones.md) packs a library only when its `BrutalEngineMilestone` is at most the release milestone, and a `ProjectReference` between libraries becomes a package dependency. So an engine library may reference only engine libraries of its own or an earlier milestone: otherwise its package would depend on one the release doesn't pack. The rule reads every engine library's project file as text, reads each milestone with the ship-gate rule's own reader, and reports each reference to a library of a greater milestone, naming both projects and both milestones. A library without a readable milestone is skipped on both sides of a reference, because the ship-gate rule already reports it, and Roslyn components are skipped on both sides because they are build-time only. A reference is matched to a library by the file name in its `Include`. As MSBuild does, the rule matches the item name in any case, splits `Include` on semicolons and accepts either path separator. It is stricter than MSBuild in one way: every `Include` counts, whatever its condition, and `Remove` and `Update` aren't evaluated. An `Include` whose file name holds a property, item list or metadata reference or a wildcard can't be matched, so it is reported instead of passing unchecked.

**Release milestone and version match (`ShipGateRule.CheckReleaseVersion`).** `src/Directory.Build.props` sets the milestone the next release ships (`BrutalEngineReleaseMilestone`) and that release's version (`MinVerMinimumMajorMinor`), and one PR after each release tag bumps both ([Versioning](../06-ci-cd-and-release.md#versioning)). Milestone M*n* is released as `0.(n+1)`, so the rule reports any other pair, naming both values and the pair it expects. It reads both properties with the ship-gate rule's own reader: a value that is missing, repeated, conditional, misspelled, malformed or outside a `PropertyGroup` directly under `Project` fails the test instead of being compared. It covers versions `0.x` only, so the PR that prepares 1.0 has to extend it first. It reads only the text of `src/Directory.Build.props`, so it doesn't see a version set anywhere else: a project file, `src/Directory.Build.targets`, a later import or a `-p:` switch can still override `MinVerMinimumMajorMinor`, and no rule reports that. The release milestone is guarded a little further: the ship-gate rule reports a project file that sets it.

## Failure modes

Each rule collects every violation before failing, and the message lists one per line: the member or edge, what it exposes or references, the rule, and how to fix it. For example:

```
2 violation(s) of "no static mutable fields of non-primitive types in engine assemblies":
  - BrutalEngine.Core.StateProbe.Current (auto-property backing field): static mutable field of type System.Object. Engine assemblies keep mutable state in instances owned by the host, so a game assembly can be reloaded (docs/03-architecture.md 3.21). Move it into an instance, or make it readonly if it never changes.
  - BrutalEngine.Core.StateProbe.Cache: static mutable field of type System.Collections.Generic.List<System.Int32>. ...
```

If the repository can't be found (tests run outside a checkout), the tests fail with that reason instead of passing vacuously. A sanity check also fails if discovery or the docs/04 parser stops finding `BrutalEngine.Core`.

## Testing

- The real engine assemblies are checked by one test per rule.
- Each rule is also unit-tested in isolation, so its negative cases are covered permanently:
  - layering against a small map,
  - binding leaks against fake binding types in `Brutal.FakeApi` (one fake type per leak path: field, property, indexer, return, parameter, by-ref, array, pointer, function pointer, generic argument, event, constructor, operator, base type, interface, type and method constraint, protected member, nested type, delegate) plus types that keep bindings internal,
  - static state against fakes for each kind of mutable field, plus allowed fields and a compiler-generated lambda cache,
  - the map's own validation against broken maps,
  - the package-closure rule against lock-file fixtures in `Fakes/LockFileFixtures.cs`: `Ahwoo.Brutal.Strings` in a target framework section, `Microsoft.Extensions.ObjectPool` only in a RID section, both in several sections, only `Ahwoo.Brutal.Memory` (allowed), and malformed files; plus fake project lists for a guarded project without a lock file, guarded modules not created yet and an unguarded backend that may resolve the packages,
  - the milestone-reference rule against project fixtures in `Fakes/MilestoneReferenceFixtures.cs`: a reference to a later, the same and an earlier milestone, Roslyn components on either side of a reference, libraries without a readable milestone on either side, milestones with leading zeros, each way MSBuild lets a reference be written, references whose project name isn't written out, and a reference to a project outside the engine libraries,
  - the release-version rule against props files with matching and mismatched pairs, another major version, and at least one row for each reason it gives for not reading a file: text that isn't XML, or a value that is missing, repeated, conditional, misspelled, malformed or outside a `PropertyGroup` directly under `Project`.
- When the rules were written, each one was also shown to fail against real code by temporarily adding a violation to Core (not committed): a `ProjectReference` and type use from Core to a temporary L3 project, a public Core method taking and returning a `Brutal.ProbeApi` type, and static mutable `List<int>` and auto-property fields.
