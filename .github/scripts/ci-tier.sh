#!/usr/bin/env bash
# Picks the CI tier for a pull request from its changed paths (one per line on stdin).
#
# Prints "full" if any path can affect native interop, NativeAOT or the GPU smoke tests, "docs" if every path is
# documentation that nothing builds, tests or packs, and otherwise "fast".
# Empty input prints "full": an empty list can't prove the change is safe to skip.
# The tiers are described in docs/06-ci-cd-and-release.md ("CI tiers"). Keep the two in sync.
set -euo pipefail

# Extend this when a module starts touching native code, or the smoke harness starts using a module. Samples are
# run on every OS by the vulkan-smoke job, so any change under samples/ (README included) gets the full tier. The
# native backends' test projects hold the Gpu-trait tests, which only the vulkan-smoke job runs, and so does the graphics
# conformance suite, which the vulkan-smoke job runs in a step of its own. Core is here because
# the smoke harness uses it (through Graphics.Vulkan), and it is compiled into the harness's NativeAOT executable. So
# are World and its source generators: the harness's world scenarios run generated systems in that executable. Text
# loads the native FreeType library. The audio backend's tests hold no Gpu-trait test: they are here because they run
# the native SDL and SDL_mixer libraries.
readonly FULL_TIER_PATHS='^(src/BrutalEngine\.(Core|Platform|Graphics|Audio|Runtime|DebugOverlay|World|Generators|Text)[^/]*/|tests/BrutalEngine\.(Audio\.Sdl3|Platform\.Sdl3|Graphics\.Vulkan)\.Tests/|tests/BrutalEngine\.Graphics\.Conformance/|tests/BrutalEngine\.Aot\.Smoke/|samples/|natives/|\.github/(actions|scripts)/|\.github/workflows/ci\.yml$|global\.json$|[Nn]u[Gg]et\.config$|(.*/)?Directory\.(Build|Packages)\.(props|targets)$)'

# Documentation only. README.md and NOTICE.txt are not here: every package includes them (src/Directory.Build.props).
readonly DOCS_TIER_PATHS='^(docs/|(CHANGELOG|CONTRIBUTING|CODE_OF_CONDUCT|SECURITY)\.md$|\.github/(ISSUE_TEMPLATE/|pull_request_template\.md$|CODEOWNERS$))'

# The debug overlay's tests hold Gpu-trait tests, which only the vulkan-smoke job runs, and the golden images the smoke
# harness's overlay-offscreen scenario embeds; the harness also compiles these three files of TestUtilities (the PNG
# codec and the image diff) into its NativeAOT executable. The rest of TestUtilities stays fast tier.
readonly OVERLAY_FULL_TIER_PATHS='^(tests/BrutalEngine\.DebugOverlay\.Tests/|tests/TestUtilities/(Png|ImageDiff|ImageDiffResult)\.cs$)'

# The 2D renderer's shader and pipelines are proven only by the Gpu-trait tests of its test project, which only the
# vulkan-smoke job runs.
readonly RENDERING2D_FULL_TIER_PATHS='^(src/BrutalEngine\.Rendering2D/|tests/BrutalEngine\.Rendering2D\.Tests/)'

# The texture loader is proven on a device only by the Gpu-trait test of the Assets tests, which only the vulkan-smoke job
# runs. The project file embeds the shaders that test draws with. The rest of Assets and its tests stays fast tier.
readonly ASSETS_FULL_TIER_PATHS='^(src/BrutalEngine\.Assets/(Loaders/Texture(Loader|Asset)|Internal/TextureHeader)\.cs$|tests/BrutalEngine\.Assets\.Tests/(Gpu/|BrutalEngine\.Assets\.Tests\.csproj$))'

paths=$(cat)
if [ -z "$paths" ]; then
  echo full
elif grep -Eq "$FULL_TIER_PATHS" <<< "$paths"; then
  echo full
elif grep -Eq "$OVERLAY_FULL_TIER_PATHS" <<< "$paths"; then
  echo full
elif grep -Eq "$RENDERING2D_FULL_TIER_PATHS" <<< "$paths"; then
  echo full
elif grep -Eq "$ASSETS_FULL_TIER_PATHS" <<< "$paths"; then
  echo full
elif ! grep -Evq "$DOCS_TIER_PATHS" <<< "$paths"; then
  echo docs
else
  echo fast
fi
