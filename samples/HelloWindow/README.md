# HelloWindow

A small game on the engine's Runtime host (`BrutalEngine.Runtime`): the host opens the window, creates the graphics
device, shows the BRUTAL splash and runs the frame loop; the game clears each scene frame to a slowly cycling colour. It
references only the engine, no BRUTAL package directly, and runs with the JIT and as NativeAOT.

The code is four small types:

- `Program`: takes the sample's own options out of the command line (`SampleOptions`), hands the rest to the host through
  `EngineOptions.CommandLine`, and runs `GameHost.Execute`. It uses `Execute` rather than `GameHost.Run<TGame>` because
  `Run<TGame>` constructs the game with `new()`, and this game needs its parsed options, so `Program` builds it and
  passes it in.
- `HelloWindowGame`: registers the modules.
- `DriverCheck`: `--require-driver`, checked when the modules start, after the graphics device is created and before
  the splash, so it holds however the run ends.
- `SceneModule`: records one render pass per frame that clears the acquired swapchain image, and nothing when a frame
  has no image (minimised, skipped, lost). It allocates nothing per frame.
- `ResizeExerciser`: `--exercise-resize`, below.

Everything else, from device selection and swapchain recreation to validation counting, the splash, the exit lines and
the exit code, is the host's: see [the runtime design](../../docs/design/runtime.md).

## Running

```sh
dotnet run --project samples/HelloWindow -c Release -- [options]

# NativeAOT
dotnet publish samples/HelloWindow -c Release -r linux-x64 -o out/hello-window
out/hello-window/HelloWindow --frames 300 --validation
```

Close the window to quit. A Release build is a release build of the game: validation, the leak check and the debug
overlay stay off unless an option turns them on (`samples/Directory.Build.targets` imports the host's development-build
switch).

Every engine option works (`--headless`, `--no-graphics`, `--frames <n>`, `--size <w>x<h>`, `--gpu <selection>`,
`--validation`, `--vulkan-loader <path>`, `--log-level <level>`, `--user-data <dir>`; the host prints them with any bad
option). The sample adds three, each at most once:

| Option | Meaning |
|--------|---------|
| `--exercise-resize` | Shrink the window to three quarters of its content size at a third of the scene's frames and restore it at two thirds, so the swapchain is recreated twice under the scene. The scene's frames run from its first frame, after the splash, to `--frames`, so both resizes land in the scene however long the splash takes. Needs `--frames` and a window (not `--no-graphics`). If the platform refuses a resize, or the run ends before both (in the splash, after a one-frame scene, or because the window was closed or another exit was requested first), the run exits 4 |
| `--require-cpu` | Use only a CPU device, such as lavapipe: the sample passes `--gpu type:cpu` to the engine, so it can't be combined with `--gpu` |
| `--require-driver <name>` | Fail start-up (exit 3), before the splash, unless the device's driver has this name, in any case, for example `MesaLlvmpipe`, `NvidiaProprietary` or `Moltenvk` |

Any other argument goes to the engine, which rejects what it doesn't know with exit code 64. M0's
`--inject-validation-error` is gone: the render interface keeps its validation canary internal (the render interface
design, section 12, "Who may use the seam"), so the smoke harness's `vulkan-offscreen --inject-validation-error` CI
steps and the graphics conformance canary hold that proof. `--headless` no longer needs `--frames`.

Each run ends with the host's lines, in the `Runtime` category. From a windowed NativeAOT run with
`--frames 900 --validation --exercise-resize` on Linux with an RTX 2070 SUPER:

```text
2026-12-11T06:48:32.018Z INFO [HelloWindow] Resizing the window to 960x540 (at frame 493, scene frame 203)
2026-12-11T06:48:33.434Z INFO [HelloWindow] Resizing the window to 1280x720 (at frame 696, scene frame 406)
2026-12-11T06:48:34.857Z INFO [Runtime] splash: 290 frames over 2.01 s, scene: 610 frames
2026-12-11T06:48:34.858Z INFO [Runtime] 0 managed bytes allocated over 894 steady-state frames.
```

CI's `vulkan-smoke` job runs the sample headless on Linux (`--headless --frames 240 --validation --require-cpu`) and
windowed on Windows (`--frames 5000 --exercise-resize --validation --require-cpu`), with the JIT and as NativeAOT. Each
run fails unless both lines show a splash, at least one scene frame and 0 steady-state bytes, and validation messages
fail it with exit code 2. CI also checks the published output's licence files and that it holds no XML doc files.
The JIT build runs with tiered compilation off, as every sample does, because tier-up work would otherwise make the
runtime allocate on the frame thread during steady frames ([testing strategy](../../docs/05-testing-strategy.md#allocation-tests)).

## Credits

A product built on BRUTAL must meet the BRUTAL License's conditions. HelloWindow meets them like this:

- **The logo (2.2):** the host's splash shows the official logo, embedded in `BrutalEngine.Runtime`, before the game
  starts, unaltered except for scaling ([the runtime design](../../docs/design/runtime.md#5-the-splash)).
- **The licence (1.0):** BRUTAL's `LICENSE.txt` ships next to the executable.
- **The credits (2.1):** `CREDITS.txt`, next to the executable, credits BRUTAL with its copyright line and BrutalEngine
  with its licence name and copyright lines. The build generates it from BRUTAL's `LICENSE.txt` and this repository's
  `LICENSE`, so no copyright line is retyped.
- **The notice (2.3):** BRUTAL's `NOTICE.txt` ships next to the executable.
- **Third-party licences (4.0):** each BRUTAL package lists the components it redistributes, with their licences, in
  its `LICENSES/` folder. They ship as `LICENSES/<package>/`, one folder per package, because packages use the same
  file names for different contents.

The files come from the restored BRUTAL packages, never from this repository, through the target every sample shares
(`samples/Directory.Build.targets`). Every BRUTAL package carries the same `LICENSE.txt` and `NOTICE.txt`, and the
build fails if a copy differs. CI checks the published output for `LICENSE.txt`, `NOTICE.txt`, `LICENSES/` and BRUTAL's
copyright line in `CREDITS.txt`.

## Exit codes

The host's (`HostExitCode`), with the numbers M0's sample used:

| Code | Meaning |
|------|---------|
| 0 | Pass |
| 2 | Validation was on and reported at least one error or warning |
| 3 | Start-up failed: no suitable device, a missing validation layer, a `--require-driver` mismatch, `--exercise-resize` without a window, or another start-up step |
| 4 | A fatal failure after start-up, leaks found, or `--exercise-resize` didn't make both resizes |
| 64 | Bad command line |

## Verified, and not verified

The tests (`tests/HelloWindow.Tests`) run the game on the headless host with the fake graphics backend: the options,
the scene's clear on every frame after the splash, the driver check, both resizes and their failure paths, the exit code
and the steady-state allocations. The sample's own M0 history (direct SDL and Vulkan code, macOS bundling) is in the
`v0.1.0-alpha` tag.

Run locally on Linux (Arch, RTX 2070 SUPER), with the JIT and as NativeAOT, with validation: windowed (with and
without `--exercise-resize`) and `--headless` (on llvmpipe, since the NVIDIA driver can't present headless), each with
0 steady-state bytes and no validation messages.

Not verified: the real-GPU Windows run (CI covers Windows on lavapipe only) and macOS, which isn't tested at all
([ADR-0015](../../docs/adr/0015-tested-platforms-windows-linux.md)).
