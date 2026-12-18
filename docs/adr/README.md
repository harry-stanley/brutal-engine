# Architecture decision records

One file per decision that is expensive to reverse. See the [ADR process](../08-workflow.md#adr-process).

| ADR | Title | Status |
|-----|-------|--------|
| [0001](0001-dotnet-10-lts.md) | Target .NET 10 LTS | Superseded by [0014](0014-dotnet-11.md) |
| [0002](0002-render-interface-vulkan-first.md) | Abstract render interface, Vulkan 1.3 first, Slang shaders | Accepted; amended by [0015](0015-tested-platforms-windows-linux.md) |
| [0003](0003-sdl3-platform.md) | SDL3 for platform, input and audio device | Accepted; the ImGui backend sentence is superseded by [0013](0013-imgui-without-brutal-backends.md) |
| [0004](0004-audio.md) | Own mixer on SDL3 audio, FMOD as an optional later plugin | Accepted |
| [0005](0005-offline-asset-cooking.md) | Offline asset cooking with dev-mode hot reload | Accepted |
| [0006](0006-world-model.md) | World model: archetype ECS with hierarchy | Accepted |
| [0007](0007-nativeaot-release.md) | NativeAOT for release builds, JIT for development | Accepted |
| [0008](0008-licence.md) | MIT licence for the engine | Accepted |
| [0009](0009-github-actions-ci.md) | GitHub as source of truth, GitHub Actions CI | Accepted; amended by [0015](0015-tested-platforms-windows-linux.md) |
| [0010](0010-monorepo-lockstep-packages.md) | Monorepo with lockstep-versioned NuGet packages | Accepted; amended by [0016](0016-trunk-based-milestones.md) |
| [0011](0011-brutal-objectpool-dependency.md) | Accept BRUTAL's .NET 11 `Microsoft.Extensions.ObjectPool` dependency, pinned to GA | Accepted; amended by [0015](0015-tested-platforms-windows-linux.md); errata in [0014](0014-dotnet-11.md#errata-for-adr-0011) |
| [0012](0012-m1-shader-cooking.md) | M1 shaders: a Slang-only cook command and committed SPIR-V | Accepted |
| [0013](0013-imgui-without-brutal-backends.md) | ImGui overlay on `Ahwoo.Brutal.ImGui` only, with our own backends | Accepted; the editor isn't built on ImGui: [0024](0024-ui-core.md) |
| [0014](0014-dotnet-11.md) | Target .NET 11 | Accepted; the SDK roll-forward policy is superseded by [0018](0018-pin-sdk-patch.md) |
| [0015](0015-tested-platforms-windows-linux.md) | Windows and Linux are the tested targets; macOS is best-effort and leaves CI | Accepted |
| [0016](0016-trunk-based-milestones.md) | Develop milestones on trunk and gate what each release ships | Accepted |
| [0017](0017-audio-decoding.md) | Decode compressed audio with SDL3_mixer, used as a decoder only | Accepted |
| [0018](0018-pin-sdk-patch.md) | Pin the .NET SDK patch (`rollForward: patch`) | Accepted |
| [0019](0019-levels-of-control.md) | Levels of control and extension points | Accepted |
| [0020](0020-editor-before-1-0.md) | A minimal editor before 1.0, with play inside the editor | Accepted |
| [0021](0021-reload-game-code.md) | Reloading game code in development | Accepted |
| [0022](0022-text-scenes.md) | Text scenes and prefabs | Accepted |
| [0023](0023-script-layer.md) | A per-entity script layer over the ECS | Accepted |
| [0024](0024-ui-core.md) | One UI core for games and the editor | Accepted |
