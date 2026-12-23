#!/usr/bin/env bash
# Self-test for ci-tier.sh. CI runs it before selecting a tier, so a broken rule fails loudly
# instead of silently skipping the full tier.
set -euo pipefail

script="$(dirname "$0")/ci-tier.sh"
failures=0

check() {
  local expected=$1 description=$2 paths=$3 actual
  actual=$(printf '%s' "$paths" | bash "$script")
  if [ "$actual" = "$expected" ]; then
    echo "ok    $expected  $description"
  else
    echo "FAIL  expected $expected, got $actual: $description"
    failures=$((failures + 1))
  fi
}

nl=$'\n'

# Docs tier: nothing that is built, tested or packed changed.
check docs "docs folder" "docs/06-ci-cd-and-release.md${nl}docs/spikes/README.md"
check docs "community files" "CONTRIBUTING.md${nl}CHANGELOG.md${nl}SECURITY.md${nl}CODE_OF_CONDUCT.md"
check docs "GitHub templates and owners" ".github/ISSUE_TEMPLATE/bug_report.yml${nl}.github/pull_request_template.md${nl}.github/CODEOWNERS"
check docs "name only starts like a backend" "docs/src/BrutalEngine.Graphics/notes.md"
check docs "docs page about samples" "docs/samples/HelloWindow.md"
check docs "docs page named like the conformance suite" "docs/tests/BrutalEngine.Graphics.Conformance/README.md"

# Fast tier: no path can affect native interop, NativeAOT or GPU tests.
check fast "README is packed into every package" "docs/06-ci-cd-and-release.md${nl}README.md"
check fast "NOTICE is packed into every package" "NOTICE.txt"
# These three used Core, then World paths, until each joined the full tier (the smoke harness uses them); the
# analyzers keep their intent.
check fast "markdown inside a project" "src/BrutalEngine.Analyzers/README.md"
check fast "docs plus code" "docs/a.md${nl}src/BrutalEngine.Analyzers/DiscardedStatusResultAnalyzer.cs"
check fast "Core tests only (the harness doesn't use them)" "tests/BrutalEngine.Core.Tests/Memory/HeapAllocatorTests.cs"
check fast "analyzers" "src/BrutalEngine.Analyzers/DiscardedStatusResultAnalyzer.cs"
check fast "other workflows" ".github/workflows/codeql.yml${nl}.github/dependabot.yml"
# release.yml runs only on a tag or a manual dispatch, never on a PR, so nothing in a PR's run exercises it; its
# scripts are full tier (below), and the tier job runs their self-tests.
check fast "release workflow" ".github/workflows/release.yml"
check fast "lock file outside the smoke harness" "tests/BrutalEngine.Core.Tests/packages.lock.json"
check fast "ECS world tests (the harness doesn't use them)" "tests/BrutalEngine.World.Tests/EntityTests.cs"
check fast "World generator tests" "tests/BrutalEngine.Generators.Tests/Systems/SystemGeneratorTests.cs"
check fast "shared test utilities" "tests/TestUtilities/FakeGraphicsBackend.cs"
# Build-time tools aren't shipped, so they are fast tier; the cook job builds and tests them in every build tier.
check fast "cook tool" "tools/BrutalEngine.Cook/Program.cs"
check fast "cook tool tests and the tools solution" "tests/BrutalEngine.Cook.Tests/Shaders/ShaderManifestTests.cs${nl}BrutalEngine.Tools.slnx"

# Full tier.
check full "empty list" ""
check full "smoke harness" "tests/BrutalEngine.Aot.Smoke/VulkanOffscreenScenario.cs"
check full "Core (used by the smoke harness)" "src/BrutalEngine.Core/Logging/Logger.cs"
check full "Core code and tests" "src/BrutalEngine.Core/Memory/HeapAllocator.cs${nl}tests/BrutalEngine.Core.Tests/Memory/HeapAllocatorTests.cs"
check full "Vulkan backend" "src/BrutalEngine.Graphics.Vulkan/Device.cs"
check full "platform abstraction" "src/BrutalEngine.Platform/IWindow.cs"
check full "audio backend" "src/BrutalEngine.Audio.Sdl3/Mixer.cs"
check full "runtime" "src/BrutalEngine.Runtime/Game.cs"
check full "debug overlay (loads the native imgui library)" "src/BrutalEngine.DebugOverlay/Overlay.cs"
check full "Text (loads FreeType)" "src/BrutalEngine.Text/Interop/FreeTypeNative.cs"
check full "SDL3 platform backend" "src/BrutalEngine.Platform.Sdl3/SdlPlatform.cs"
check full "SDL3 platform backend tests (Gpu trait)" "tests/BrutalEngine.Platform.Sdl3.Tests/SdlWindowTests.cs"
check full "SDL3 audio backend tests" "tests/BrutalEngine.Audio.Sdl3.Tests/SdlAudioBackendTests.cs"
check full "Vulkan backend tests (Gpu trait)" "tests/BrutalEngine.Graphics.Vulkan.Tests/LoaderSetupTests.cs"
check full "graphics conformance suite" "tests/BrutalEngine.Graphics.Conformance/Device/DeviceTests.cs"
check full "graphics conformance suite's project and lock file" "tests/BrutalEngine.Graphics.Conformance/BrutalEngine.Graphics.Conformance.csproj${nl}tests/BrutalEngine.Graphics.Conformance/packages.lock.json"
# The debug overlay's tests hold Gpu-trait tests and the smoke harness's golden image; the harness compiles three
# TestUtilities files. The rest of TestUtilities, and TestUtilities' own tests, stay fast.
check full "debug overlay GPU tests (Gpu trait)" "tests/BrutalEngine.DebugOverlay.Tests/Gpu/OverlayGpuTests.cs"
check full "debug overlay golden image (embedded by the smoke harness)" "tests/BrutalEngine.DebugOverlay.Tests/Gpu/Golden/frame-srgb.png"
check full "debug overlay tests' project and lock file" "tests/BrutalEngine.DebugOverlay.Tests/BrutalEngine.DebugOverlay.Tests.csproj${nl}tests/BrutalEngine.DebugOverlay.Tests/packages.lock.json"
check full "debug overlay CPU tests (same project)" "tests/BrutalEngine.DebugOverlay.Tests/Input/KeyMapTests.cs"
check full "PNG codec (compiled into the smoke harness)" "tests/TestUtilities/Png.cs"
check full "image diff (compiled into the smoke harness)" "tests/TestUtilities/ImageDiff.cs${nl}docs/a.md"
check full "image diff result (compiled into the smoke harness)" "tests/TestUtilities/ImageDiffResult.cs"
check fast "image diff's own tests" "tests/TestUtilities.Tests/ImageDiffTests.cs"
check fast "TestUtilities file named like the image diff" "tests/TestUtilities/ImageDiffs.cs"
check fast "docs page named like the overlay tests" "docs/a.md${nl}docs/tests/BrutalEngine.DebugOverlay.Tests/Gpu.md${nl}src/BrutalEngine.Analyzers/DiscardedStatusResultAnalyzer.cs"
# The 2D renderer's tests hold Gpu-trait tests over its shader and pipelines.
check full "2D renderer" "src/BrutalEngine.Rendering2D/Internal/Rendering/SpriteGpuObjects.cs"
check full "2D renderer shader next to docs" "docs/a.md${nl}src/BrutalEngine.Rendering2D/Shaders/sprite2d.slang"
check full "2D renderer GPU tests (Gpu trait)" "tests/BrutalEngine.Rendering2D.Tests/Gpu/SpriteShaderGpuTests.cs"
check full "2D renderer CPU tests (same project)" "tests/BrutalEngine.Rendering2D.Tests/Rect2DTests.cs"
check docs "docs page named like the 2D renderer" "docs/src/BrutalEngine.Rendering2D/notes.md"
# A Gpu-trait test proves the texture loader, so its files are full tier. The rest of Assets stays fast.
check full "texture loader" "src/BrutalEngine.Assets/Loaders/TextureLoader.cs"
check full "texture loader's asset and header next to docs" "docs/a.md${nl}src/BrutalEngine.Assets/Loaders/TextureAsset.cs"
check full "texture payload header" "src/BrutalEngine.Assets/Internal/TextureHeader.cs"
check full "Assets GPU tests (Gpu trait)" "tests/BrutalEngine.Assets.Tests/Gpu/TextureLoaderGpuTests.cs"
check full "Assets test project file, which embeds the GPU test's shaders" "tests/BrutalEngine.Assets.Tests/BrutalEngine.Assets.Tests.csproj"
check fast "another loader of Assets" "src/BrutalEngine.Assets/Loaders/BytesLoader.cs"
check fast "asset database and the texture loader's CPU tests" "src/BrutalEngine.Assets/AssetDatabase.cs${nl}tests/BrutalEngine.Assets.Tests/Loaders/TextureLoaderTests.cs"
check docs "docs page named like the texture loader" "docs/src/BrutalEngine.Assets/Loaders/TextureLoader.cs"
check full "CI workflow" ".github/workflows/ci.yml"
check full "pinned natives" "natives/macos-vulkan/pins.env"
check full "composite action" ".github/actions/setup-software-vulkan/action.yml"
check full "tier script" ".github/scripts/ci-tier.sh"
check full "release scripts and their self-tests" ".github/scripts/release-check.sh${nl}.github/scripts/release-notes-test.sh${nl}.github/scripts/release-checksums.sh"
check full "release workflow with its scripts" ".github/workflows/release.yml${nl}.github/scripts/release-notes.sh"
check full "workflow script check and its self-test" ".github/scripts/workflow-scripts-check.sh${nl}.github/scripts/workflow-scripts-check-test.sh"
check full "central package versions" "Directory.Packages.props"
check full "nested build props" "tests/Directory.Build.props"
check full "SDK pin" "global.json"
check full "one native path among docs" "docs/a.md${nl}src/BrutalEngine.Graphics/Renderer.cs${nl}docs/b.md"
check full "sample code" "samples/HelloWindow/Program.cs"
check full "sample README (no docs carve-out for samples)" "samples/HelloWindow/README.md"
check full "sample next to docs" "docs/a.md${nl}samples/HelloWindow/HelloWindow.csproj"
# The vulkan-smoke job runs SpriteStress on every OS, as it runs HelloWindow.
check full "SpriteStress sample" "samples/SpriteStress/SpriteStressGame.cs"
check full "SpriteStress shader next to docs" "docs/a.md${nl}samples/SpriteStress/Shaders/sprite.slang"
# The smoke harness's world scenarios run the ECS world and its generated systems.
check full "ECS world (the smoke harness's world scenarios)" "src/BrutalEngine.World/EcsWorld.cs"
check full "World source generators" "src/BrutalEngine.Generators/Systems/SystemGenerator.cs"
check full "World README next to docs" "docs/a.md${nl}src/BrutalEngine.World/README.md"

if [ "$failures" -ne 0 ]; then
  echo "$failures tier rule check(s) failed."
  exit 1
fi
echo "All tier rule checks passed."
