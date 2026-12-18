# Spike results

The spikes from the [Roadmap](../09-roadmap.md) and [Risks](../10-risks.md). M0's ran on 2026-11-25; S6 (2026-11-27) and S1 on Arch Linux (2026-11-30) ran later, and their rows and sections give their dates. The code is throwaway and lives only on spike branches, never on `main`:

- [`spike/m0-local-spikes`](https://github.com/harry-stanley/brutal-engine/tree/spike/m0-local-spikes/spikes): S1/S2 (Windows), S4, S5, S6/S8. Each folder holds the full raw report.
- [`spike/s3-software-vulkan`](https://github.com/harry-stanley/brutal-engine/tree/spike/s3-software-vulkan/spikes/s3): S3 on GitHub's Linux and Windows runners.
- [`spike/s1-macos-moltenvk`](https://github.com/harry-stanley/brutal-engine/tree/spike/s1-macos-moltenvk/spikes/smac): S1/S3 on GitHub's macOS runner.

Local runs used the reference machine (Windows 11, Ryzen 9 5950X, RTX 2070 SUPER, NVIDIA 621.24). Package versions: `Ahwoo.Brutal.*` 2026.10.x, .NET SDK 10.0.404, runtime 10.0.15. S1 on Arch Linux ran later, on 2026-11-30, on the same machine booted into Arch Linux ([S1 on Arch Linux](#s1-windowed-on-arch-linux-real-hardware)).

| Spike | Result | Decision impact |
|-------|--------|-----------------|
| S1 Windows: SDL3 + Vulkan 1.3 swapchain | **Pass** | Platform.Sdl3 / Graphics.Vulkan approach confirmed. Binding gaps listed below |
| S1 Arch Linux: windowed on real hardware (RTX 2070 SUPER), Wayland and X11, JIT and NativeAOT | **Pass** (2026-11-30, [details](#s1-windowed-on-arch-linux-real-hardware)) | S1's last criterion is met. Minimum glibc 2.34 (from symbol versions). An X11 drag-resize lag is recorded as a follow-up |
| S1/S3 macOS: bundled loader + MoltenVK on GitHub runner | **Pass** (offscreen) | MoltenVK bundling works. macOS GPU tests can run on every PR. A real Mac is still needed before release (Q6 updated) |
| S2 NativeAOT | **Pass** on all 3 OSes, 0 trim/AOT warnings: Windows locally, then Windows, Linux and macOS in CI ([CI run 45599521930](https://github.com/harry-stanley/brutal-engine/actions/runs/45599521930), [HelloWindow in CI](#hellowindow-in-ci)) | ADR-0007 confirmed for the code paths exercised |
| S3 Linux + Windows software Vulkan on GitHub runners | **Pass** | Software-Vulkan GPU test jobs can go into `ci.yml` |
| S4 Slang offline compilation | **Pass** | ADR-0002 (Slang) confirmed. ShaderC stays as the fallback |
| S5 ECS prototype | **Partial**: 1 target missed under stress | ADR-0006 stands. Design changes recorded for M1 |
| S6 audio decoding (prototype, 2026-11-27) | **Pass** on Linux and Windows, JIT and NativeAOT ([details](#s6-compressed-audio-decoding-prototype)) | [ADR-0017](../adr/0017-audio-decoding.md): SDL3_mixer as a decoder only |
| S8 text shaping (research) | Recommendation | Decide in an ADR at the start of M3 [now M5] |

---

## S1 + S2: SDL3 window, Vulkan 1.3 swapchain, NativeAOT (Windows)

**What ran:**
- SDL3 resizable Vulkan window. Instance with SDL's extensions, debug utils, the validation layer with synchronization validation, and a counting messenger.
- Vulkan 1.3 device with `dynamicRendering` + `synchronization2`, 2 frames in flight, animated clear.
- Two forced resizes to exercise OUT_OF_DATE and recreation. Full teardown in reverse order.

**Results:**
- JIT: exit 0, 300 frames presented at about 61 fps, 3 swapchain recreations, **0 validation errors or warnings**.
- A deliberate leak run is caught by the layer (exit 1), which proves the checks are live.
- NativeAOT `win-x64`: **0 warnings, 0 errors** with `TrimmerSingleWarn=false`, and behaviour identical to the JIT run. About 4.7 MB shippable output (exe + SDL3.dll + VulkanEx.dll).
- **Caveat:** BRUTAL assemblies don't declare `IsAotCompatible`/`IsTrimmable`, so "0 warnings" covers only the code reached. Every new BRUTAL code path we use must stay covered by AOT smoke tests.

**BRUTAL findings** (checked against the source):
- `AcquireNextImageKHR` and `Queue.PresentKHR` **throw** `VkResultError` on `VK_ERROR_OUT_OF_DATE_KHR`, which is a normal event (`Brutal.Vulkan/Generated/Extensions/VkDeviceExtensions.gen.cs`, around line 8361). Our backend must call these through the raw function table, so OUT_OF_DATE is a return code, not an exception.
- Command-buffer allocation and memory mapping are `internal` in core `Brutal.Vulkan`, so `Brutal.Vulkan.Abstractions` is required.
- `uint64` timeouts and timeline values are bound as signed `nint`. The SDL Vulkan binding covers only 3 functions (no presentation-support query).
- `Ahwoo.Brutal.Strings` depends on **`Microsoft.Extensions.ObjectPool` 11.0.0-preview.5** (verified in the nuspec), and the BRUTAL logging and DI stack pulls in about 24 assemblies. That's a pre-release dependency in a .NET 10 LTS product, so it's tracked as risk R16.

**Not verified:** manual drag-resize, minimise and close; SUBOPTIMAL; visual output, apart from one screenshot of HelloWindow's splash on the RTX 2070 SUPER (#50); long runs; windowed presentation on Linux or macOS at the time of the spike; windowed presentation on any real GPU other than the RTX 2070 SUPER. S1's last criterion, windowed on Arch Linux on real hardware with the minimum glibc and macOS versions recorded, was deferred when M0 closed. It passed on 2026-11-30, with a minimum glibc of 2.34 from symbol versions ([S1 on Arch Linux](#s1-windowed-on-arch-linux-real-hardware)). The minimum macOS version isn't recorded, because macOS is best-effort and unverified ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)). Since the spike, CI covers windowed presentation on Windows lavapipe with two resizes, and headless presentation on Linux ([HelloWindow in CI](#hellowindow-in-ci)). In M0 it also presented headless on macOS, until macOS left CI ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)).

## S1: windowed on Arch Linux (real hardware)

Run on 2026-11-30 at `main` `77fbb59`, on the reference machine booted into Arch Linux (CachyOS, bare metal), for [#27](https://github.com/harry-stanley/brutal-engine/issues/27). There was no spike code: the runs used `samples/HelloWindow` from `main`, which is written directly on BRUTAL's SDL3 and Vulkan bindings. This closes S1's last pass criterion.

**Environment** (measured on the reference machine):
- Kernel 7.3.6-3-cachyos, glibc 2.44.
- NVIDIA GeForce RTX 2070 SUPER with the NVIDIA proprietary driver 620.73.04 (device API 1.4.357). `vulkaninfo --summary` also lists llvmpipe (Mesa 26.3.1).
- Arch packages `vulkan-icd-loader` 1.4.363.0 and `vulkan-validation-layers` 1.4.363.1.
- KDE Plasma 6.8.3 on KWin 6.8.3, in a Wayland session. X11 means XWayland under KWin; no Xorg session was run.
- .NET runtime 11.0.0, `Ahwoo.Brutal.*` 2026.10.3.

**What ran** (unattended, one run at a time, each under `timeout -k 5 -s KILL 120`):
1. `verify.sh` at that commit: pass. That's a build with 0 warnings, 7,802 tests, the static-coverage run, format, the CI tier self-test, and the GPU smoke with its negative run exiting 2.
2. JIT: `dotnet build samples/HelloWindow/HelloWindow.csproj -c Release` (0 warnings), run as `dotnet run --project samples/HelloWindow/HelloWindow.csproj -c Release --no-build -- <options>`. NativeAOT: `dotnet publish samples/HelloWindow/HelloWindow.csproj -c Release -r linux-x64 -o <dir>`, run as `<dir>/HelloWindow <options>`.
3. For each of the two builds, five runs:

| Run | Command line (after the build's own prefix) | Expected exit | JIT | NativeAOT |
|-----|---------------------------------------------|---------------|-----|-----------|
| Wayland | `env SDL_VIDEO_DRIVER=wayland ... --frames 600 --exercise-resize --validation` | 0 | 0 | 0 |
| Wayland, injected error | `env SDL_VIDEO_DRIVER=wayland ... --inject-validation-error --frames 120` | 2 | 2 | 2 |
| X11 (XWayland) | `env SDL_VIDEO_DRIVER=x11 ... --frames 600 --exercise-resize --validation` | 0 | 0 | 0 |
| X11, injected error | `env SDL_VIDEO_DRIVER=x11 ... --inject-validation-error --frames 120` | 2 | 2 | 2 |
| Headless | `... --headless --frames 120 --validation` | 0 | 0 | 0 |

All 10 runs exited as expected. What they logged:

| | Wayland | X11 (XWayland) | Headless |
|---|---|---|---|
| SDL video driver, surface | `wayland`, `VK_KHR_wayland_surface` | `x11`, `VK_KHR_xlib_surface` | `offscreen`, `VK_EXT_headless_surface` |
| Device | RTX 2070 SUPER (device 0, queue family 0) | same | llvmpipe: the NVIDIA driver has no `VK_EXT_headless_surface`, so HelloWindow rejected the RTX ("no queue family with graphics and present support") |
| Swapchain | 3 images, `B8G8R8A8SRGB`, FIFO | 4 images, same format, FIFO | 5 images, same format, FIFO |
| 600-frame run, JIT / NativeAOT | 4.21 s / 4.20 s (142.5 / 143.0 fps). Splash 289 / 287 frames over 2.00 s, then the scene. 2 swapchain recreations (the two forced resizes, 1280x720 to 960x540 and back), 0 out-of-date, 0 suboptimal | 4.16 s / 4.15 s (144.1 / 144.5 fps). Splash 298 / 297 frames over 2.00 s. 3 recreations: the two forced resizes plus one at frame 5, right after window creation; 2 out-of-date, 1 suboptimal | 120 frames in 0.12 s / 0.09 s, all splash (the headless splash is the first 120 frames) |
| Steady-state allocations | 0 managed bytes in every run: 595 to 596 loop iterations in the 600-frame runs, 118 to 119 in the 120-frame runs | same | same |
| Validation, normal runs | 0 errors, 0 warnings | 0 errors, 0 warnings | 0 errors, 0 warnings |
| Validation, injected error | 2 errors, the first `VUID-VkImageMemoryBarrier2-oldLayout-01211` from the deliberate barrier, then `FAIL (ValidationMessages)` | same | not run headless |

**Minimum glibc: 2.34.** In `objdump -T`, the highest `GLIBC_` symbol version is `GLIBC_2.34` for the NativeAOT executable and for the bundled `libSDL3.so.0` (`libSDL3.so.0.4.12`). `libVulkanEx.so` references no versioned glibc symbols. This comes from the symbol versions only: nothing ran on a glibc 2.34 system. The Vulkan loader and the GPU driver come from the system, not the publish output, so they aren't part of this number.

**Interactive checks** (manual): the maintainer ran the JIT build (`dotnet run`, Release) under SDL's default driver (Wayland) and under `SDL_VIDEO_DRIVER=x11`, and reported the results verbally.
- Wayland: smooth, with no visual errors and no errors in the log. Splash, clear colour, drag-resize and the close button all worked.
- X11 (XWayland): it started and most things worked, but during a drag-resize the clear colour lagged behind the window edge. While enlarging, the newly exposed area stayed empty until the content caught up. No errors were logged.

**X11 resize lag (an observation, cause not proven).** HelloWindow's extent check is event-driven. It re-reads the drawable extent only when one is due (`samples/HelloWindow/HelloWindowApp.cs:156`): after SDL reports a pixel-size change, resize, minimise or restore (`samples/HelloWindow/HelloWindowApp.cs:365`), after a frame whose acquire or present reported out-of-date or suboptimal (`samples/HelloWindow/HelloWindowApp.cs:235`), or when there is no swapchain yet. It recreates the swapchain only when the extent changed (`samples/HelloWindow/HelloWindowApp.cs:174`). It presents with FIFO (`samples/HelloWindow/SwapchainPlanner.cs:10`) and keeps 2 frames in flight (`samples/HelloWindow/FrameRenderer.cs:27`). The likely cause, not proven: native Wayland holds the compositor for the client's next buffer at the new size, and XWayland doesn't, so the exposed area shows before a frame at the new size arrives. Because the check waits for SDL's size events, how promptly SDL delivers them under XWayland during a drag may also play a part; that wasn't measured either. This doesn't show a defect in engine code. It's a follow-up for the M1 Runtime host ([Runtime design](../design/runtime.md)), which HelloWindow moves onto when it is rewritten: reproduce it there, compare it with the Wayland run, and evaluate the mitigations (`_NET_WM_SYNC_REQUEST` resize sync in SDL's X11 backend under XWayland, rendering from an event watch during a live resize, fewer queued frames while resizing).

**Not verified:**
- The interactive checks ran with JIT only. NativeAOT ran only the unattended runs above.
- No screenshots were taken. The procedure asked for one per session type, so the visual results are the maintainer's verbal report.
- Minimise/restore CPU use (the procedure's `top` check) and Esc weren't reported separately for each session type. The maintainer reported no problems besides the X11 resize lag.
- Procedure step 5, the original spike on both session types, wasn't run.
- The headless runs used llvmpipe, not the RTX.
- An Xorg session, other compositors (GNOME, wlroots), other distributions, HiDPI scaling and multiple monitors.
- The minimum macOS version isn't recorded: macOS is best-effort and unverified ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)).

## S1 / S3: macOS on GitHub's `macos-15` runner

**Runner:** macOS 15.8.2 VM, Apple Paravirtual Metal device (Mac2 family, no Apple7+ or Metal 3).

**Results:**
- MoltenVK 1.4.2 (pinned release asset) plus a Vulkan-Loader built from a pinned tag, **bundled, with no SDK or Homebrew**. The device reports API 1.3.357.
- With `VK_KHR_portability_subset`, `dynamicRendering` and `synchronization2` enabled, an offscreen clear and readback matched 4096/4096 pixels.
- Validation layers, built from source and loaded from a bundled folder, report 0 errors. A deliberate canary error is caught.

**Two required engine behaviours:**
1. BRUTAL's resolver (`NativeLibrary.TryLoad(..., DllImportSearchPath.LegacyBehavior, ...)` in `Brutal.Vulkan/ImportResolver.cs`) **doesn't search the app directory**. The loader is found when shipped as a RID-specific asset (`runtimes/osx-arm64/native/`) with a RID-specific publish, or when the engine preloads it by absolute path. Engine plan: ship the natives as NuGet RID assets, and have the backend preload the loader explicitly.
2. The bundled loader doesn't find the bundled MoltenVK ICD by itself. The engine must set `VK_DRIVER_FILES` (or `VK_ADD_DRIVER_FILES`) to the bundled ICD JSON before `vkCreateInstance`.

**Costs:** the smoke job takes about 1 min. A validation-layer source build takes 6.5 to 13 min, so it must be cached.

**Limits:** the paravirtual GPU gives correctness, not real GPU families or performance. Not tested: windowed presentation, pipelines and shaders, `.app` bundles and signing.

## HelloWindow in CI

After the spikes, the `vulkan-smoke` CI job ([CI/CD](../06-ci-cd-and-release.md#ciyml-every-pr-and-every-push-to-main-plus-nightly), step 4) took over S1 and S2 for `samples/HelloWindow` (#41, [CI run 45599521930](https://github.com/harry-stanley/brutal-engine/actions/runs/45599521930)). On each OS it runs the JIT build and the NativeAOT publish with validation, plus negative tests (an injected validation error must exit 2, a bad option must exit 64). In that run, each presented 120 frames; the job presents more since the splash landed (#50):

| | ubuntu-24.04 | windows-2025 | macos-15 |
|---|---|---|---|
| Driver | lavapipe | lavapipe (Mesa for Windows) | MoltenVK from the CI bundle; the NativeAOT publish has it next to the executable |
| Presentation | headless (`VK_EXT_headless_surface`) | windowed in the runner's desktop session, two resizes | headless (`VK_EXT_headless_surface`) |
| Result | pass, 0 validation messages, 0 trim/AOT warnings | same | same, with no Vulkan SDK or Homebrew Vulkan. The NativeAOT publish also runs with no `--vulkan-loader` and no `VK_DRIVER_FILES`; the JIT build gets the bundled loader passed explicitly |

**Finding (Windows):** no Windows driver offers `VK_EXT_headless_surface`. Neither the NVIDIA driver on the reference machine nor Mesa lavapipe 26.3.1 for Windows lists it (checked with `vulkaninfo` for #24). SDL's offscreen video driver needs it to create a Vulkan surface, so on Windows `--headless` fails with a clear message, and CI runs HelloWindow windowed instead. Linux and macOS headless runs were the first time `--headless` presented anywhere.

This is software and paravirtual GPU coverage only. Real-GPU runs are the ones on the reference machine: Windows in M0, and Linux since [S1 on Arch Linux](#s1-windowed-on-arch-linux-real-hardware).

## S3: software Vulkan on GitHub's Linux and Windows runners

| | ubuntu-24.04 | windows-2025 |
|---|---|---|
| Driver | lavapipe, Mesa 25.2.8 (apt `mesa-vulkan-drivers`) | lavapipe, Mesa 26.3.1 (pal1000 `mesa-dist-win`, SHA-256 pinned) |
| Loader + layers | apt `libvulkan1` 1.3.275, `vulkan-validationlayers` 1.3.275 | LunarG SDK 1.4.363.1, silent install, SHA-256 pinned |
| Setup / total job | about 30 s / about 1 min | about 32 s / about 75 s |
| Result | 64x64 clear + readback exact, 0 validation messages, negative test caught | same |

**Findings:**
- **Hosted images ship the .NET 11 SDK.** Without a `global.json`, .NET 10 code silently runs on .NET 11. Our root `global.json` prevents this for engine code.
- Windows: BRUTAL loads `vulkan-1.dll` from System32 only, so on Windows the loader always comes from the driver or SDK (that matches the plan).
- Khronos publishes Windows validation-layer binaries only as a mutable nightly. Use the LunarG SDK instead.
- Linux (1.3.275) and Windows (1.4.363) validation-layer versions differ, so validation coverage differs between OSes.

## S4: Slang offline shader compilation

- `Ahwoo.Brutal.Slang` 2026.10.3 (Slang 2026.7). Natives ship for exactly `win-x64`, `linux-x64` and `osx-arm64`. Only Windows was executed.
- A realistic sprite shader (push constants, UBO, combined and separate samplers, three vertex inputs) compiled to SPIR-V that is **valid under `spirv-val --target-env vulkan1.3`**.
- Full reflection: set, binding and type for every descriptor, the 80-byte push-constant layout with offsets, vertex locations mapped to VkFormats, and entry points with stages.
- Diagnostics are `error[E…] --> path:line:col` with source excerpts. Output is byte-identical across compiles.
- MSL, HLSL and WGSL are also generated from the same source (MSL not compiled with Apple tools).
- **Binding gaps:**
  - The reflection layout types are empty structs, so the cooker needs raw `Slang.PInvoke` calls.
  - The blob getters are `internal` (`Brutal.Slang/Generated/Structs.gen.cs:313`).
  - String parameters need trailing NULs.
- **Watch item:** the push-constant matrix is decorated `RowMajor` even when column-major was requested. The renderer needs a GPU round-trip test for the matrix convention.

## S5: archetype ECS prototype (ADR-0006)

**Prototype:**
- Generational ids, unmanaged location map, 256-bit component masks, an add/remove edge cache, and swap-remove.
- Three SoA storage variants: 16 KB chunks, 64 KB chunks and a growable table.
- Cached queries, per-chunk change versions, and an unmanaged command buffer.
- Parallel queries on BRUTAL `JobScheduler`.
- A randomised reference-model test.

Results (BenchmarkDotNet, reference machine only):

| ADR-0006 target | Result |
|-----------------|--------|
| Iterate 1M entities x 2 components < 1 ms | **Pass** for chunk-span loops (531 to 695 µs), SIMD (136 to 234 µs) and parallel with 16 workers (139 to 178 µs). **Fail** for a per-entity `ref` pair enumerator (1.31 ms) |
| Spawn + despawn 100k / frame via command buffer < 5 ms | **Marginal**: 4.3 ms in spawn order. **Fail** when the despawn order is shuffled (about 6 ms) and at p99 (5.7 to 6.4 ms) |
| Zero managed allocations | **Pass**: 0 B in every benchmark and in 1,000-frame runs, including the parallel path |

**Design consequences for M1** (full detail in the spike's `DESIGN-NOTES.md`):
- 64 KB pooled chunks by default (16 KB is 18 to 31% slower here).
- Chunk loops or generator-rewritten systems as the primary query API, not per-entity enumerators.
- Batched or sorted command-buffer playback before the API is frozen.
- An explicit Pending state for reserved entities.
- A **world-owned component registry filled by generated code**, because a static `TypeId<T>` breaks the hot-reload rule (architecture 3.21).

**Not done:** hierarchy and transform propagation, the source generator, a NativeAOT publish, min-spec hardware (Q7).

## S6: compressed audio decoding (prototype)

Research in M0, then a prototype on 2026-11-27 at the start of M2. The decision is [ADR-0017](../adr/0017-audio-decoding.md): SDL3_mixer as a decoder only.

**Research (M0, nothing executed):** the SDL3_mixer that BRUTAL ships (`Ahwoo.Brutal.Sdl.Mixer`, SDL_mixer 3.2.4) has Vorbis, FLAC, MP3 and WAV decoders usable without its mixer, and no Opus (checked in the binaries and notices). It recommended a headless `MIX_CreateMixer` + track + `MIX_Generate` for streams and `MIX_CreateAudioDecoder_IO` + `MIX_DecodeAudio` for one-shot decodes, and Concentus (managed, BSD-3) as the first candidate if Opus is ever needed.

**What ran:** a throwaway probe on [`spike/s6-audio-decoding`](https://github.com/harry-stanley/brutal-engine/tree/spike/s6-audio-decoding/spikes/s6-audio-decoding) (its `REPORT.md` has the full results), on .NET 11 with `Ahwoo.Brutal.Sdl` and `Ahwoo.Brutal.Sdl.Mixer` 2026.10.3 (SDL 3.4.12, SDL_mixer 3.2.4) and `Microsoft.Extensions.ObjectPool` 11.0.0. Every run set `SDL_AUDIO_DRIVER=dummy` and checked every native status.

| Platform | JIT | NativeAOT | Evidence |
|----------|-----|-----------|----------|
| linux-x64, reference machine (Arch Linux, CachyOS) | Pass | Pass, 0 warnings | local run |
| linux-x64, GitHub `ubuntu-24.04` | Pass | Pass, 0 warnings | [run 45910777898](https://github.com/harry-stanley/brutal-engine/actions/runs/45910777898), job 140218323763 |
| win-x64, GitHub `windows-2025` | Pass | Pass, 0 warnings | [run 45910777898](https://github.com/harry-stanley/brutal-engine/actions/runs/45910777898), job 140218323454 |

The test audio is generated, not third-party: a 1.0 s stereo 44100 Hz tone written by a Python script as WAV, and encoded to Ogg Vorbis (ffmpeg n9.1, libvorbis), FLAC (flac 1.5.0) and MP3 (LAME 4.0).

**Results** (the same on every platform and build mode: the 19 result lines have the same SHA-256 in all six runs, and the workflow also diffs JIT against NativeAOT on each OS):

- **Decoders listed:** `WAV, STBVORBIS, DRFLAC, VOC, AIFF, AU, DRMP3, SINEWAVE, RAW`. No Opus.
- **One-shot decodes** from memory (`SDL_IOFromConstMem` + `MIX_CreateAudioDecoder_IO` + `MIX_DecodeAudio`) to f32 PCM on a worker thread: WAV, Ogg Vorbis, FLAC and MP3 each give the source's 44100 frames. WAV and FLAC equal the source bit for bit; Vorbis and MP3 are lossy (40.8 dB and 26 dB SNR against it), and each format's output has the same SHA-256 on Linux and Windows.
- **Streaming with a loop:** the Ogg file through a headless `MIX_CreateMixer`, one track over a memory stream (`MIX_SetTrackIOStream`) and `MIX_Generate` in 1024-frame chunks on a worker thread, played with `loops = 1` from frame 22050. The output is the one-shot decode bit for bit, then the decode from frame 22050 bit for bit (66150 frames). `MIX_Generate` returned a short count where the track ended, then 0.
- **Allocation:** 0 managed bytes per `MIX_DecodeAudio` and per `MIX_Generate` call after warm-up, with no BRUTAL `LogSystem` initialised (so BRUTAL's per-call trace logging was off; the engine's log bridge wasn't installed).
- **Lifetime:** decoders fail before `MIX_Init` ("Mixer not initialized"). Neither `MIX_Init`, decoding nor the headless mixer needs or starts SDL's audio subsystem; a decode with the subsystem started gives the same bytes.
- **Failure paths:** garbage, and the Ogg file cut inside its header pages (its first 3,960 of 7,921 bytes; the only audio page starts at byte 4,291), are both refused when the decoder is created ("Audio data is in unknown/unsupported/corrupt format"). Data truncated or corrupt after the headers (mid-stream) wasn't tried.

**Not run:** macOS ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)); real audio output (the dummy driver plays nothing); resampling; infinite loops, seeking and concurrent use of one decoder; data truncated or corrupt after its headers (mid-stream); long files and native leak tracking.

## S8: complex-script text shaping (research, nothing executed)

- BRUTAL's SDL3_ttf 3.2.2 contains HarfBuzz 8.5.0, but exports only `TTF_*`. Shaped output is reachable only through SDL_ttf's own layout (integer positions, no BiDi), so it's suitable only as a fallback.
- `Ahwoo.Brutal.FreeType` ships FreeType 2.14.3, with no HarfBuzz and no managed bindings, so we write our own `FT_*` imports.
- **Recommendation:**
  - Write our own small `LibraryImport` bindings to HarfBuzz's C API (about 25 functions), with BiDi, script itemisation and fallback handled in our layout code.
  - Get natives from the MIT `HarfBuzzSharp.NativeAssets.*` packages first, then build HarfBuzz per RID in our own natives workflow.
- Not yet executed: runtime tests, AOT, macOS export check.
