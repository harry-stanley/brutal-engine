# SpriteStress M1 gate: linux-x64

The Linux runs of the M1 SpriteStress gate ([#388](https://github.com/harry-stanley/brutal-engine/issues/388)), on the
reference machine on 2026-12-12. The summary and the pass or miss against the targets are in the sample's
[README](../../README.md#results).

| | |
|---|---|
| Commit | `dc3abcb47449935825a0a11c5e81c0c6c655b4fb` (main) |
| Build | NativeAOT, Release: `dotnet publish samples/SpriteStress -c Release -r linux-x64` |
| CPU | AMD Ryzen 9 5950X |
| GPU | NVIDIA GeForce RTX 2070 SUPER |
| Driver | NVIDIA 620.85.02: the NVIDIA open kernel module, and the Vulkan driver the log names `NvidiaProprietary` (Vulkan 1.4.357) |
| OS and kernel | CachyOS (Arch Linux), Linux 7.3.8-1-cachyos |
| Desktop | KDE Plasma, Wayland session |
| Display mode | HDMI-A-1 at 2560x1440, 144 Hz |
| Window | Windowed, the default 1280x720 content size |
| Vulkan | `VK_DRIVER_FILES` unset; the log lists the RTX 2070 SUPER (discrete) and llvmpipe (CPU); with no `--gpu` option the automatic selection prefers the discrete adapter |

## Runs

Benchmark, validation off ([report](report-linux-x64.json), [console](run-linux-x64.log)):

```sh
SpriteStress --benchmark --sprites 100000 --warmup 120 --frames 1000 --present-mode immediate --report <dir>/report-linux-x64.json
```

Exit 0. 1,000 of the 1,000 measured frames have a GPU time.

Validation on, 300 measured frames ([report](report-linux-x64-validation.json),
[console](run-linux-x64-validation.log)):

```sh
SpriteStress --benchmark --sprites 100000 --frames 300 --present-mode immediate --validation --report <dir>/report-linux-x64-validation.json
```

Exit 0, with no warning or error in the log and no "Graphics validation reported" line. Validation was on: it was
requested on the command line, where a missing validation layer fails device creation (only a config file's validation
falls back to a device without it), and `VkLayer_khronos_validation` is installed.

`<dir>` stands for the absolute directory the reports went to (`--report` takes a fully qualified path), elided here.
The validation run's `--report` is inferred rather than recorded: the run's notes give the command without it, but the
sample writes a report only with `--report`, and the committed report matches that run's console line.

## Quiet machine

Nothing else ran during the runs: no builds, test hosts or busy loops. The 1-minute load average was 0.75 before the
benchmark and 0.54 before the validation run.
