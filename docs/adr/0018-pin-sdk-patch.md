# ADR-0018: Pin the .NET SDK patch

- **Status:** Accepted
- **Date:** 2026-12-11
- **Deciders:** the maintainer
- **Supersedes:** the SDK roll-forward policy of [ADR-0014](0014-dotnet-11.md) (`rollForward: latestPatch`); the rest of ADR-0014 stands

## Context

- **Main's CI broke without a commit.** Since the nightly run of 2026-12-09, every CI job fails in restore with NU1004 on every project, for example: `The package reference Microsoft.NET.ILLink.Tasks version has changed from [11.0.0, ) to [11.0.1, ). The packages lock file is inconsistent with the project dependencies so restore can't be run in locked mode.` The same happens for `Microsoft.DotNet.ILCompiler`.
- **The cause is a new SDK patch.** `global.json` pinned SDK `11.0.100` with `rollForward: latestPatch` ([ADR-0014](0014-dotnet-11.md#decision)). .NET SDK 11.0.101 shipped, and `actions/setup-dotnet`, which reads `global.json`, installed it on the runners (`dotnet-install: Installed version is 11.0.101` in the failing job logs). The SDK adds implicit references to the trimming and NativeAOT packages at its own runtime patch version, so 11.0.101 asks for 11.0.1 where every committed `packages.lock.json` records 11.0.0.
- **CI restores in locked mode** ([CI/CD and release, workflows](../06-ci-cd-and-release.md#ciyml-every-pr-and-every-push-to-main-plus-nightly)), so any SDK patch that moves those implicit versions fails every job. Machines with only 11.0.100 installed still pass, which hides the drift locally.

## Options considered

1. **Pin the patch** (`rollForward: patch`). The SDK host uses exactly the pinned version when it's installed and rolls forward to the latest installed patch only when it isn't. Pros: CI and contributors build with the SDK the lock files were made with; a new SDK release changes nothing until a PR adopts it. Cons: servicing updates arrive only through a deliberate PR.
2. **Move to 11.0.101 and regenerate the lock files.** Pros: the latest servicing release. Cons: fixes today only; the next SDK patch breaks main again in the same way.
3. **Keep `latestPatch`.** Pros: servicing updates without a PR. Cons: every SDK patch that moves the implicit package versions breaks main, and locally green builds can disagree with CI.

## Decision

Decision (maintainer, 2026-12-11): option 1. `global.json` keeps `version` `11.0.100` and sets `rollForward` to `patch`. Options 2 and 3 are rejected for the reasons above.

## Consequences

- **An SDK bump is a PR.** It changes `version` in `global.json` and regenerates every `packages.lock.json` in the same change, so CI's locked restore checks the new versions. Dependabot's `dotnet-sdk` ecosystem (`.github/dependabot.yml`) keeps proposing these bumps; a bump PR without regenerated lock files fails CI.
- **Contributors install the exact pinned SDK.** With only a later patch installed the host rolls forward to it: a locked restore (`CI=true`) then fails with NU1004 just as CI did, and an ordinary local restore rewrites every `packages.lock.json` to the newer implicit versions, a change that must not be committed.
- **Servicing fixes in the SDK wait** for the bump PR. That is the intended trade: the build changes only when a reviewed change says so.
- **Docs updated with this ADR:** the [tech stack](../02-tech-stack.md)'s SDK row, the [ADR index](README.md) and ADR-0014's status line.
