# 9. Roadmap

v1.0 is delivered through nine milestones. Each one ends with a tagged `0.N` release and a **sample game shipped on Windows and Linux**, the tested targets. macOS is best-effort and unverified from M1 on ([ADR-0015](adr/0015-tested-platforms-windows-linux.md)). Order matters: every milestone builds only on what earlier milestones have merged, and each release ships only its own and earlier milestones' packages ([ADR-0016](adr/0016-trunk-based-milestones.md)).

No dates are committed yet. After M0 we'll have real throughput data and can estimate the rest. M0's spikes exist precisely to retire the riskiest unknowns before any large investment.

---

## M0: Foundations and proof of platform (0.1)

**Goal:** the repo, build, CI and test harness are production-ready, and the riskiest platform assumptions are proven or disproven.

Infrastructure:
- Repo scaffold (layout from [Repository layout](04-repo-layout.md)): `global.json`, `Directory.*.props`, `.editorconfig`, central packages, lock files, LICENSE, CONTRIBUTING, SECURITY, CODE_OF_CONDUCT, PR and issue templates, CODEOWNERS, Dependabot.
- `ci.yml` with the 3-OS matrix, branch protection configured.
- Test harness: xUnit v3 setup and coverage reporting. TestUtilities (headless host stub, in-memory VFS, image diff) moved to M1, where each part lands with the module that needs it.
- `BrutalEngine.Analyzers` skeleton with BE1001 (discarded native result) and its tests.
- `BrutalEngine.Core`: diagnostics, `Result`, generational handles, logging facade, tracking allocators (with tests).

Spikes (throwaway code in a `spikes/` branch, each ending in a written result added to [Risks](10-risks.md) or an ADR):

| ID | Question | Pass criteria |
|----|----------|---------------|
| S1 | SDL3 window + Vulkan 1.3 surface + clear-colour swapchain on all 3 OSes, with **bundled** MoltenVK and loader on macOS | Runs on Windows and Arch Linux on real hardware, and on a GitHub macOS runner with no Vulkan SDK installed (real-Mac testing depends on Q6). Minimum glibc and macOS versions recorded |
| S2 | NativeAOT publish of S1 for all 3 RIDs | Zero trim/AOT warnings from BRUTAL packages, runs identically to JIT |
| S3 | Software Vulkan on GitHub runners: lavapipe (Linux), lavapipe or SwiftShader (Windows), Metal availability for MoltenVK (macOS) | Offscreen render + readback + validation layers working in CI per OS, or a documented fallback |
| S4 | Slang: compile a Slang shader to SPIR-V with `Ahwoo.Brutal.Slang` on all 3 OSes, extract reflection | Cooker-usable API confirmed. Otherwise switch to ShaderC (update ADR-0002) |
| S5 | World model prototype benchmark (once ADR-0006 is decided) | Iteration, spawn/despawn and structural-change costs measured against the targets in ADR-0006 |

Results for S1 to S5 are in [docs/spikes](spikes/README.md). Status at the close of M0 (2026-11-26):

- **S2 is done on all 3 OSes.** The `vulkan-smoke` CI job published HelloWindow and the smoke harness with NativeAOT and ran them next to their JIT builds on Linux, Windows and macOS (#41, [CI run 45599521930](https://github.com/harry-stanley/brutal-engine/actions/runs/45599521930)).
- **S1 is done on Windows and macOS:** windowed on Windows on the reference machine, and offscreen on GitHub's macOS runner. In CI, HelloWindow presented headless on Linux (lavapipe) and macOS (bundled MoltenVK), and windowed on Windows (lavapipe), because no Windows driver offers headless surfaces ([HelloWindow in CI](spikes/README.md#hellowindow-in-ci)).
- **S1 windowed on Arch Linux on real hardware was deferred** ([#27](https://github.com/harry-stanley/brutal-engine/issues/27)). Decision (maintainer, 2026-11-26): M0 closes without it, so 0.1 states no minimum OS versions. **Done 2026-11-30, in M1:** it passed on the reference machine (RTX 2070 SUPER, NVIDIA 620.73.04, KWin 6.8.3 under Wayland and XWayland, JIT and NativeAOT), and the minimum glibc is 2.34 (from symbol versions) ([results](spikes/README.md#s1-windowed-on-arch-linux-real-hardware)). The minimum macOS version isn't recorded: macOS is best-effort and unverified ([ADR-0015](adr/0015-tested-platforms-windows-linux.md)).

**Exit criteria**, each with its close-out note:

- CI green on 3 OSes. **Closed 2026-11-26:** one main run had failed on Linux only, in an allocation test that picked up bytes from a background GC ([run 45622765798](https://github.com/harry-stanley/brutal-engine/actions/runs/45622765798)). #66 made the allocation tests deterministic, and every main run since has passed. The last one before this close-out, at #49's merge ([run 45641448107](https://github.com/harry-stanley/brutal-engine/actions/runs/45641448107)), ran the Windows and macOS smoke in the smoke-delta tier ([CI tiers](06-ci-cd-and-release.md#ci-tiers)), because #49's own run had built and tested the same tree on all 3 OSes ([run 45640964521](https://github.com/harry-stanley/brutal-engine/actions/runs/45640964521)). The last main run that ran every job itself passed on all 3 OSes too ([run 45635378428](https://github.com/harry-stanley/brutal-engine/actions/runs/45635378428)).
- Spikes S1 to S4 resolved. **Closed 2026-11-26:** S2, S3 and S4 pass. S1 passed everywhere except the deferred Arch run above, which then passed on 2026-11-30 (#27), so S1 is now resolved in full.
- ADR-0006 accepted. **Closed 2026-11-25** (#2).
- `HelloWindow` sample (window, clear colour, BRUTAL splash) published with NativeAOT for all 3 RIDs. **Closed 2026-11-26:** the splash shows before the clear-colour scene since #26, and the push-to-main run at its merge ([run 45626276683](https://github.com/harry-stanley/brutal-engine/actions/runs/45626276683)) ran it JIT and NativeAOT on all 3 OSes and uploaded `hello-window-win-x64`, `hello-window-linux-x64` and `hello-window-osx-arm64`. On a real GPU it ran only on Windows (RTX 2070 SUPER). It has since run JIT and NativeAOT on Linux on the same GPU ([S1 on Arch Linux](spikes/README.md#s1-windowed-on-arch-linux-real-hardware)).

**Deviations approved for 0.1.** Decision (maintainer, 2026-11-26): M0 closes with a `v0.1.0-alpha` tag (published as a pre-release) and a GitHub Release that carries the CI `hello-window-<rid>` builds, with no NuGet packages. These items of the [milestone definition of done](08-workflow.md#definition-of-done-for-a-milestone) don't exist yet and are accepted as missing for 0.1:

- **`release.yml`:** not written. M0 was tagged `v0.1.0-alpha` and published by hand as a GitHub pre-release. No package is published, because the first package release needs Ahwoo's OK on the name and package IDs ([Licensing obligations](01-vision-and-scope.md#licensing-obligations)). No milestone schedules the workflow yet.
- **Scripted playthrough on self-hosted real GPUs:** no self-hosted runners exist, and HelloWindow's only scripted run is its CI run on software or paravirtual GPUs. M1 adds a nightly workflow on software Vulkan and records real-GPU runs on the reference machine in each graphics PR. A self-hosted runner is revisited at the end of M1.
- **Manual QA checklist on real hardware:** not written, and no milestone schedules it yet. M0's only real-hardware runs are the Windows ones on the reference machine.
- **Docs site:** there's no docfx site or `docs.yml`. The manual and API reference are [M6 [now M8]](#m8-10-hardening-100) work. Until then, `docs/` is the documentation.

M0 sets no benchmark budgets, so that item doesn't apply.

---

## M1: Core runtime and renderer (0.2)

M1's last issue before this close-out closed on 2026-12-14. Each item below ends with its close-out note: the date its last issue closed, the issues, and its evidence. The CI run each note cites is the full-tier run of the final M1 tree ([run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264), PR [#657](https://github.com/harry-stanley/brutal-engine/pull/657)): format, build and test, the cook check, and the Vulkan + NativeAOT smoke with the `Gpu`-trait tests, the conformance suite, HelloWindow and SpriteStress, on `windows-2025` and `ubuntu-24.04`, both on lavapipe. `main`'s push of the same tree at `4399c54` passed on it in the verified tier ([run 49203663259](https://github.com/harry-stanley/brutal-engine/actions/runs/49203663259)). The last nightly run ([run 49073774095](https://github.com/harry-stanley/brutal-engine/actions/runs/49073774095), at `dc3abcb`) ran every job, the SpriteStress benchmark included, on both OSes. Real-GPU runs are the reference machine's (RTX 2070 SUPER), recorded in the PRs and issues named.

- `BrutalEngine.Platform` + `Platform.Sdl3`: window, events, DPI, headless mode, VFS, paths. **Closed 2026-12-14:** the design note (#53), the platform issues up to `SdlPlatform` (#102) and their fixes, and the hand checks on the reference machine: window creation at Windows 150 % and 200 % display scale ([#97](https://github.com/harry-stanley/brutal-engine/issues/97#issuecomment-7257199107)), creation and `SetContentSize` at Linux 150 % and 200 % ([#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651)), and the fatal-error message box on Windows ([#416](https://github.com/harry-stanley/brutal-engine/issues/416#issuecomment-7257199930)). `SetContentSize` at Windows 150 % and 200 % is a deviation (below). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).
- `BrutalEngine.Graphics` + `Graphics.Vulkan`: device selection, swapchain (resize, minimise, out-of-date), frames in flight, VMA, staging uploads, textures, buffers, samplers, pipelines, bind groups, dynamic rendering, a minimal frame graph, timestamp queries, debug names. Device-lost handling with fault-injection tests. **Closed 2026-12-12:** the design notes (#54, #55), the front end (#104 to #119, #332, #333) and the backend (#120 to #124, #304 to #331), each with its splits and fixes; fault injection at every Vulkan call is #330 and recovery end to end #331. Each PR records its real-GPU runs on the reference machine (RTX 2070 SUPER). The local runs moved from Windows 11 to Linux on 2026-11-27: earlier PRs, among them the Vulkan loader, instance and validation counts (#121, #123, #124), ran under Windows 11, and later ones under Linux, with lavapipe too. The device end to end ([#577](https://github.com/harry-stanley/brutal-engine/pull/577)), timestamps ([#585](https://github.com/harry-stanley/brutal-engine/pull/585)), fault injection ([#595](https://github.com/harry-stanley/brutal-engine/pull/595)) and recovery ran on a real GPU under Linux only, and under Windows only in CI, on lavapipe. CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).
- Graphics conformance suite: software Vulkan in CI; real GPUs locally on the reference machine for each graphics PR, recorded in the PR. Decision (maintainer, 2026-11-26): no self-hosted nightly runner in M1, revisited at its close. **Closed 2026-12-12** (#334 to #338): CI runs the whole suite on lavapipe on both OSes, and its PRs ran it under Linux on the RTX 2070 SUPER ([#582](https://github.com/harry-stanley/brutal-engine/pull/582), [#610](https://github.com/harry-stanley/brutal-engine/pull/610), [#629](https://github.com/harry-stanley/brutal-engine/pull/629), [#633](https://github.com/harry-stanley/brutal-engine/pull/633)). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264). Decision (maintainer, 2026-12-14): still no self-hosted nightly runner for 0.2. The nightly job stays on software Vulkan ([CI tiers](06-ci-cd-and-release.md#ci-tiers)) and real-GPU coverage stays the reference-machine runs recorded in each graphics PR, because the reference machine is a dual-boot development PC that can't serve as an always-on runner. This is revisited at [M4 [now M6]](#m6-visuals-07), when GPU-heavy rendering work starts.
- `BrutalEngine.World`: ECS core, schedules, command buffers, hierarchy and transforms, generated queries. **Closed 2026-12-12:** the design note (#56), the ECS (#125 to #131, #339 to #351, with their splits and fixes), the source generators (#352 to #355; #355 runs a generated world under NativeAOT) and the benchmarks against ADR-0006's targets ([#356](https://github.com/harry-stanley/brutal-engine/issues/356), [world note, section 12](design/world.md#12-testing)). The chunk loop and 0 bytes meet the targets on the reference machine; generated-system iteration and command-buffer playback miss them, a deviation (below). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).
- `BrutalEngine.Runtime`: host lifecycle, fixed-step loop, module registry, splash, crash reports. **Closed 2026-12-14:** the design note (#57), #357 to #381, #639 and HelloWindow rewritten on the host (#383); the last was `PresentMode` validation (#652). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).
- `BrutalEngine.DebugOverlay`: ImGui with our SDL3 platform backend and a renderer on our render interface. Frame-timing and log panels. **Closed 2026-12-12:** the design note (#382) and #400 to #410. #409 proves the overlay on the GPU and under NativeAOT, under Linux on the RTX 2070 SUPER and lavapipe, and in CI on lavapipe on both OSes ([#646](https://github.com/harry-stanley/brutal-engine/pull/646)). The overlay at Windows 150 % and 200 % display scale is a deviation (below). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).
- TestUtilities (moved from M0): the in-memory VFS lands with Platform, image diff with the graphics conformance suite, and the headless host stub with Runtime. **Closed 2026-12-11:** the in-memory VFS (#243), the fake platform and manual clock (#358), the headless host (#367) and the golden-image diff (#336). CI: [run 49202790264](https://github.com/harry-stanley/brutal-engine/actions/runs/49202790264).

**Sample:** `SpriteStress`, a benchmark scene. **Budget:** 100k moving sprites at 60 FPS on min-spec (the renderer here is a simple instanced path, finalised in M2). Gated on the reference machine (Linux, RTX 2070 SUPER, NativeAOT): 100k sprites at a CPU median of 0.818 ms and p99 of 3.023 ms against the 8.3 ms target, GPU p99 0.272 ms, 0 managed bytes ([results](../samples/SpriteStress/README.md#results)); min-spec is not verified, nor is Windows ([#656](https://github.com/harry-stanley/brutal-engine/issues/656)), in 0.2. **Closed 2026-12-14** (#384 to #388): CI runs it on lavapipe on both OSes in every full-tier run ([#387](https://github.com/harry-stanley/brutal-engine/issues/387)), and the nightly adds its benchmark ([run 49073774095](https://github.com/harry-stanley/brutal-engine/actions/runs/49073774095)).

**Close-out**, against the [milestone definition of done](08-workflow.md#definition-of-done-for-a-milestone):

- Issues: every M1 issue is closed but this close-out. By the maintainer's decisions, the benchmark misses #654 and #655 moved to M2, and the deferred Windows checks are #656, with no milestone (the deviations below).
- The sample: `release.yml` ([#389](https://github.com/harry-stanley/brutal-engine/issues/389), [#640](https://github.com/harry-stanley/brutal-engine/issues/640)) publishes SpriteStress and HelloWindow with NativeAOT for win-x64 and linux-x64. Its dry run from `main` built, checked and zipped all four ([run 48914898900](https://github.com/harry-stanley/brutal-engine/actions/runs/48914898900), at `c5e7cf6`). The playthrough is SpriteStress's CI run on lavapipe on both OSes; its real-GPU run is the Linux gate on the reference machine (the **Sample** line above, #388).
- Benchmarks: SpriteStress's budget is met on the reference machine under Linux (the **Sample** line above). Min-spec budgets are unverified: there's no min-spec machine ([open questions](#open-questions-to-resolve-during-milestones)). ADR-0006's targets are below.
- Release: `v0.2.0`, tagged on `main` by the maintainer after this close-out, with the `## [Unreleased]` section of `CHANGELOG.md` as its notes. No package is published to NuGet ([Licensing obligations](01-vision-and-scope.md#licensing-obligations)).

**Deviations approved for 0.2.**

- **Windows checks on the reference machine.** Decision (maintainer, 2026-12-14): Windows can't be booted on the reference machine for a while, so these are unverified on Windows in 0.2 and come back in [#656](https://github.com/harry-stanley/brutal-engine/issues/656): SpriteStress's gate on Windows 11 (the benchmark and the validation run), `SetContentSize` at Windows 150 % and 200 % display scale, and the debug overlay at Windows 150 % and 200 %. Window creation at those scales passed on Windows (#97), and Linux passed both paths (#467).
- **ADR-0006's targets.** Decision (maintainer, 2026-12-14): on the reference machine, generated-system iteration over 1M entities x 2 components took 1.83 ms against the 1 ms target ([#654](https://github.com/harry-stanley/brutal-engine/issues/654)), and 100k command-buffer spawns plus despawns took a mean of 8.15 ms in order and 11.96 ms shuffled against the 5 ms target ([#655](https://github.com/harry-stanley/brutal-engine/issues/655)). Both allocate 0 bytes. #654 and #655 move to M2 ([world note, section 12](design/world.md#12-testing)).
- **Manual QA checklist on real hardware.** Decision (maintainer, 2026-12-14): not written, as for 0.1, and now scheduled: [#660](https://github.com/harry-stanley/brutal-engine/issues/660) (M2) writes it. M1's hand checks on the reference machine are #27 (S1 on Arch Linux), #97, #416 and #467.
- **Docs site.** Decision (maintainer, 2026-12-14): there's no docfx site or `docs.yml`. It stays [M6 [now M8]](#m8-10-hardening-100) work. Until then, `docs/` is the documentation.

Not verified in 0.2, as planned: min-spec budgets, any GPU but the RTX 2070 SUPER ([R15](10-risks.md)), and macOS, which is best-effort and unverified ([ADR-0015](adr/0015-tested-platforms-windows-linux.md)).

---

## M2: 2D essentials (0.3)

- `Rendering2D`: cameras (pixel-perfect and HD), sprite batching and sorting, atlases, materials, debug shapes, render layers/targets.
- `Input`: action maps, contexts, gamepads, rebinding, fixed-step latching, record/replay.
- `Audio` + `Audio.Sdl3`: mixer, buses, DSP basics, streaming music (decoders per [ADR-0017](adr/0017-audio-decoding.md)), device change handling.
- `Assets` + `brutal-cook`: GUIDs and `.meta`, importers (images, Aseprite, fonts, audio, shaders, tilemaps), incremental deterministic cooking, packs, async runtime loading, dev-mode hot reload.
- `Text`: FreeType bitmap + SDF, dynamic atlases, layout, rich text.
- `Tilemaps`: chunked rendering, Tiled/LDtk import, auto-tiling.
- Publishing targets for Windows and Linux (the macOS `.app` bundle is best-effort and unverified, [ADR-0015](adr/0015-tested-platforms-windows-linux.md)) and `dotnet new brutalgame` template.
- Runtime starts the audio device and the asset database and installs Input, Audio and Assets as default modules; every default can be turned off or replaced.
- The project file (`brutal.project.json`) and its entry point, shared by the editor and code-only projects.
- Every design note has "Levels of control" and "Editor needs" sections.
- Cameras render into any target (editor views, render-to-texture).

**Sample game 1:** a small complete top-down or platformer game with tilemaps, audio, text, menus via simple sprites, and gamepad support.

---

## M3: Editor foundations (0.4)

- Serialisation: field metadata and JSON and binary serialisers from the generator; scenes and prefabs with overrides, sub-scenes, versions and migrations; asset and entity references ([ADR-0022](adr/0022-text-scenes.md)).
- Scripting: a per-entity script layer, attribute-registered systems, per-call exception isolation in development ([ADR-0023](adr/0023-script-layer.md)).
- A hostable engine: start, tick and stop, several runs and worlds per process, a caller-owned window and device.
- Reloading game code in development ([ADR-0021](adr/0021-reload-game-code.md)).
- The UI core ([ADR-0024](adr/0024-ui-core.md)).
- A testing package for games: headless host, scenes, input replay, image comparison.

**Sample:** sample game 1 moved to scenes and scripts, and a sample that drives the engine without `GameHost`.

---

## M4: Minimal editor (0.5)

The minimal editor ([ADR-0020](adr/0020-editor-before-1-0.md)):

- A launcher: projects, several editor versions side by side.
- The Scene view, Hierarchy, Inspector, Assets and Console.
- Play mode with reload.
- Prefabs.
- Build and Run.
- The editor widget library and its design system.

**Sample:** a small game built entirely in the editor.

---

## M5: Gameplay systems (0.6)

- `Physics2D`: Box2D 3.1 integration, ECS sync, events, queries, job-system integration, tilemap collision generation, determinism tests.
- `Animation`: sprite-sheet clips, property curves, skeletal 2D runtime (our format), state machines.
- `UI`: retained tree, flexbox-subset layout, themes, widgets, gamepad navigation, data binding, IME text fields.
- Localisation: `LString` everywhere, language switching, pseudo-localisation tests. Spike S8 (complex-script shaping) result implemented or documented.
- Game UI widgets on the UI core ([ADR-0024](adr/0024-ui-core.md)).
- Each subsystem's editor panel (colliders, animation, the UI designer).

**Sample game 2:** a physics-driven game with skeletal characters, full UI menus and settings, two languages.

---

## M6: Visuals (0.7)

- 2D lighting (point, spot, global), normal maps, shadows from occluders.
- Post-processing chain on the frame graph (bloom, LUT grading, vignette, CRT and pixel-art presets).
- `Particles`: CPU system with modules, sub-emitters and collision. GPU path only if benchmarks require it.
- Parallel execution of World schedules.

**Sample:** sample game 1 or 2 upgraded with lighting and particles, plus a lighting stress benchmark.

---

## M7: Networking (0.8)

- Spike S7 (transport choice) → ADR.
- Transport, replication with interest management and delta compression, snapshot interpolation, client prediction and reconciliation, network simulator, headless dedicated-server build, fuzzed parsers.

**Sample game 3:** a small 2 to 8 player networked game, playable across Windows and Linux against a dedicated server.

---

## M8: 1.0 hardening (1.0.0)

- Full public API review, including the editor's extension API: naming, consistency, every `PublicAPI.Unshipped.txt` entry moved to Shipped.
- Package validation baseline set. The breaking-change policy takes effect.
- Documentation: manual (getting started, every subsystem, publishing, licence obligations), the editor manual and tutorials, API reference, all samples documented.
- Performance pass against all budgets on min-spec hardware. Soak tests clean for 7 consecutive nights.
- Security review: asset and packet parsers fuzzed clean, dependency audit, SECURITY.md process tested.
- Signing and notarisation enabled if certificates are available.
- Release `1.0.0`.

---

## After 1.0 (not scheduled)

C# hot reload while a game keeps running (development builds already reload game code between play sessions, [ADR-0021](adr/0021-reload-game-code.md)), FMOD audio plugin, additional render backends (Metal, D3D12, or SDL_GPU), GPU particles if not done, more platforms, 3D.

---

## Open questions to resolve during milestones

| ID | Question | Needed by |
|----|----------|-----------|
| Q1 | ~~World model~~ **Resolved:** ADR-0006 accepted (in-house archetype ECS) | - |
| Q2 | ~~Test hardware~~ **Resolved:** RTX 2070 SUPER on Windows 11 and bare-metal Arch Linux, which becomes the *reference machine* for performance budgets. No min-spec machine is available, so min-spec budgets stay unverified claims until one is (see Q7) | - |
| Q3 | Skeletal animation authoring tool support (own format only, Spine import after licence review, DragonBones, or other) | M5 |
| Q4 | Networking transport (spike S7) | M7 |
| Q5 | Ahwoo's view on the "BrutalEngine" name and NuGet IDs (R9). The maintainer accepts the name for now | Revisit before 1.0 |
| Q6 | macOS hardware: no Mac available. S3 showed GitHub's macos-15 runner can run MoltenVK (paravirtual Metal) for correctness tests, and CI did in M0. [ADR-0015](adr/0015-tested-platforms-windows-linux.md) took macOS out of CI, because nobody can debug a macOS-only failure without a Mac. A real Mac (Mac mini or rented cloud Mac) is still needed for real GPU families, performance, windowed presentation, and `.app` signing/notarisation | Before the first release that claims macOS support (end of M2) |
| Q7 | Min-spec hardware for performance budgets (e.g. an integrated-GPU laptop). Until then, budgets are measured on the reference machine only | Before M8 |
| Q8 | The editor's visual design reference: which existing editors and tools set the look the design system aims for | M4 |
