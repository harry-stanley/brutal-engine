# BrutalEngine

An open-source, production-grade 2D game engine for C#, running on Windows and Linux. macOS is a best-effort target that isn't tested yet ([ADR-0015](docs/adr/0015-tested-platforms-windows-linux.md)). Built on the [BRUTAL framework](https://github.com/ahwootech/BRUTAL) and .NET 11.

> **Status: M1 (0.2) complete.** The core runtime and renderer are on `main`: the SDL3 platform layer, the render interface with its Vulkan 1.3 backend, the archetype ECS, the Runtime host and the debug overlay, with the HelloWindow and SpriteStress samples. No package is on NuGet yet. M2 (2D essentials) is next. The engineering plan lives in [docs/](docs/README.md), and the [roadmap](docs/09-roadmap.md) records what each milestone verified.

## At a glance

- Code-first engine shipped as NuGet packages. Games are ordinary .NET 11 applications.
- Vulkan 1.3 behind an abstract render interface (MoltenVK on macOS, unverified), SDL3 for platform, input and audio.
- Data-oriented world model: an in-house archetype ECS with hierarchy ([ADR-0006](docs/adr/0006-world-model.md)).
- Offline asset cooking into versioned packs, with hot reload during development.
- NativeAOT release builds for win-x64 and linux-x64 (osx-arm64 is best-effort and unverified).
- Planned v1 scope: sprites, cameras, input, audio, text, tilemaps, Box2D physics, sprite and skeletal animation, in-game UI, localisation, 2D lighting and post-processing, particles, networking. See the [roadmap](docs/09-roadmap.md).

## Licence

BrutalEngine is MIT licensed (see [LICENSE](LICENSE)).

It is built with BRUTAL, which is used under the BRUTAL License v1.0. Games made with BrutalEngine must meet BRUTAL's obligations: the BRUTAL copyright notice in the credits, the BRUTAL logo shown before gameplay, and [NOTICE.txt](NOTICE.txt) distributed with the game. The engine does all three by default. See [Vision and scope, licensing obligations](docs/01-vision-and-scope.md#licensing-obligations).
