# ADR-0019: Levels of control and extension points

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

BrutalEngine is built on BRUTAL, whose stated aim is that every developer should have the option to build their own
engine without first spending years on the foundations. The maintainer wants the engine to serve two kinds of user
at once: people making their first game, who want features that make games easy to build, and experienced developers
who need to change how parts of the engine work for their game.

What the engine has today (main at 5e6aa75):

- **Layers that can be used on their own.** A game is an ordinary .NET application that references engine libraries
  ([Vision](../01-vision-and-scope.md#what-brutalengine-is)); the render interface, platform layer and world are public
  libraries below the host ([Architecture 3.1](../03-architecture.md#31-layering)). SpriteStress draws through the
  render interface with its own renderer (samples/SpriteStress/Rendering/SpriteRenderer.cs).
- **Some extension points exist but aren't presented as such.** Backends can be passed through `HostBackends`
  (src/BrutalEngine.Runtime/PublicAPI.Unshipped.txt:127-133), and the `BrutalEngine.Graphics.Backend` namespace
  (`IGraphicsBackend`, `IBackendDevice` and the command types) is public, but the runtime note says `HostBackends`
  "exists for the headless host and for servers" and that "a game never names one"
  ([runtime note, section 1](../design/runtime.md#1-entry-points)). Nothing states whether a third party may build on
  it, or how stable it is.
- **The host's order is fixed.** Games add modules and set options, but the start-up order and the frame loop can't
  be changed short of not using `GameHost` ([runtime note, section 4](../design/runtime.md#4-the-frame-loop)). Tests
  drive single libraries, or a few of them together in a rig (the NativeAOT smoke's overlay scenario creates the
  platform, the Vulkan backend, a device and the overlay itself), but no sample builds a game without `GameHost`, and
  nothing documents or tests that as a supported way to run a game.
- **Types are sealed and internal by default** ([Coding standards](../07-coding-standards.md#public-api-design)).
  That is right for a stable API, and it means flexibility only exists where a design adds it on purpose.
- **Design notes have no required section on extension.** Each note decides ad hoc whether, and how, users can plug
  in their own code.

Without a rule, extension points appear by accident (and are then hard to keep stable), or not at all (and advanced
users fork the engine).

## Options considered

1. **Named levels of control, each a supported way to use the engine.** Every subsystem is designed for four levels:
   *Use* (defaults through the editor and scripts), *Configure* (options, systems, prefabs, materials), *Extend*
   (named extension points), *Replace* (swap a whole part, or use the libraries without the host). Each extension
   point is listed, documented, public API under semver, and covered by a sample or test. Pros: deliberate
   flexibility with a stability promise. Cons: every extension point is API to keep stable; design notes grow a
   section.
2. **Open by default.** Make types public and members virtual so users can override anything. Pros: maximum
   flexibility. Cons: every internal detail becomes de facto API; performance rules (no allocation per frame, no
   virtual dispatch in hot loops) can't be held; semver becomes impossible to honour.
3. **No rule.** Keep deciding per note. Pros: no process cost. Cons: the gaps above stay; the principle isn't
   testable.

## Decision

Decision (maintainer, 2026-12-18): option 1.

1. **The four levels** are part of the engine's goals ([Vision](../01-vision-and-scope.md)). Every level is a
   supported way to use the engine, and a user moving from one level to the next keeps everything else working.
2. **Every design note has a "Levels of control" section** naming, for its subsystem, what each level offers and
   the extension points, with the interface or option each one uses.
3. **Extension points are deliberate.** Each is public API (`PublicAPI.Unshipped.txt`), documented with its
   contract (threading, allocation, ownership, when it's called), covered by tests, and shown in a sample or a
   documented example. Anything not named as an extension point stays sealed or internal.
4. **Level 4 is tested.** At least one sample or test builds a game without `GameHost` (driving the engine itself),
   and at least one test runs a custom backend through `HostBackends`, so replacing parts stays possible.
5. **Backends are a supported level-4 extension point.** The backend interfaces carry the same stability promise as
   the rest of the public API from 1.0; until then they may change in a minor release with a changelog entry.
6. **Hot-path rules apply to extensions.** Extension points called every frame take interfaces or delegates set up
   at start-up, and their contracts state the allocation rule the caller must keep.

## Consequences

- Easier: advanced users change how the engine works without forking; reviewers have a checklist for new
  public types; the editor (a client of the same API) gets the same hooks.
- Harder: each extension point is API to keep stable; design notes and their reviews take longer.
- Follow-up: the design-note template and docs/07 gain the "Levels of control" rule; the runtime note is revised to
  present `HostBackends` and default modules as extension points; each M2 note (input, audio, assets, asset
  pipeline, 2D renderer, materials, text, tilemaps, publishing) gains the section; a "drive the engine yourself"
  sample lands with the hostable engine (see ADR-0020).
- Revisit if extension points start to block performance work or API clean-up before 1.0.
