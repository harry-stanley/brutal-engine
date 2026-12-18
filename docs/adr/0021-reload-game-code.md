# ADR-0021: Reloading game code in development

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

- **Play runs inside the editor** (ADR-0020), and the editor rebuilds when the user's code changes. Without reloading
  the game's assemblies, every code change would mean restarting the editor.
- **Today, C# hot reload is a v1 non-goal** ("Hot reload of C# code. The architecture keeps it possible ... but it is
  not a v1 feature", [Vision, non-goals](../01-vision-and-scope.md#non-goals-for-v1)). The architecture already keeps
  it possible ([Architecture 3.21](../03-architecture.md#321-hot-reload-readiness)): no static mutable state in engine
  assemblies holding game types, registries owned by the host instance, component data keyed by stable type ids with
  schema versions, and game code loadable into a collectible `AssemblyLoadContext` in development.
- **.NET's mechanism:** an `AssemblyLoadContext` created as collectible can be unloaded; it is collected only when
  nothing references its types, instances or delegates any more. Anything that keeps such a reference (a static field
  in a shared assembly, an event subscription, a cached delegate, a thread, a native callback) keeps the old code
  alive.
- **Two kinds of reload are possible.** Edit-and-continue (.NET Hot Reload) patches the running code in place, with
  or without a debugger attached, but rejects some edits. Reloading the assembly replaces the code completely, for
  any edit, at a cost: running state must be rebuilt from data.
- **Release builds are NativeAOT** ([ADR-0007](0007-nativeaot-release.md)) and can't load assemblies at all, so
  reload is a development feature only.

## Options considered

1. **Reload the game's assemblies in a collectible load context, on every Play.** Each play session starts from a
   freshly loaded copy of the game's code, as a real launch does. Pros: no leftover static state between sessions;
   any code edit works. Cons: a reload per Play costs time; leaks that keep the old context alive must be found and
   fixed.
2. **Reload only when code changed.** Pros: faster Play. Cons: static state survives between play sessions, a classic
   source of confusing bugs, and needs a documented reset rule.
3. **Edit-and-continue only, no assembly reload.** Pros: keeps state while playing. Cons: many edits are rejected
   (interface changes, new virtual or abstract members, changed base types), so the editor would still need
   restarts.

## Decision

Decision (maintainer, 2026-12-18): option 1, with option 2 as the fallback.

1. **Game code loads into a collectible `AssemblyLoadContext`** in the editor and in development hosts; engine
   assemblies load once, in the default context, and are shared.
2. **Reload on every Play**, provided Play-to-first-frame for a small scene stays under 1 s on the reference machine.
   If it can't, reload only when code changed, and document a rule for resetting game statics at the start of play.
3. **State lives in data, not in game objects.** Scenes, prefabs, the selection and the undo history are kept in
   engine-owned data and serialised forms, so they survive a reload; every registry that holds game types (component
   registry, systems, script types, asset loaders registered by the game, modules) is cleared and rebuilt from the
   new assembly through generated registration code.
4. **Unload is tested.** Engine tests load a game assembly, run it, unload it and assert the context is collected,
   repeatedly; a leak is a failing test. The editor reports a context that fails to unload, naming the likely holder
   where it can.
5. **Edit-and-continue** through the IDE's debugger stays available as the IDE provides it; the engine doesn't depend
   on it.
6. **Release builds are unchanged**: NativeAOT, linked statically, no load contexts.

## Consequences

- docs/01: "Hot reload of C# code" moves out of the non-goals; reloading game code in development is a feature,
  delivered with the editor foundations (M3).
- docs/03 3.21 becomes a requirement rather than a readiness rule, and gains: no engine type may hold a game type
  through a static, an event or a cached delegate beyond a reload; native callbacks into game code go through
  engine-owned trampolines that are reset on reload.
- BRUTAL's own static state must be checked for references to game types (for example logging sinks or callbacks
  registered by game code); findings go into the upstream issues list, never filed upstream by us.
- New risk: an unloadable context (a leak) makes reload fail and memory grow. Mitigated by the unload tests and the
  editor's report.
- Revisit if reload time can't meet the target, or if unload leaks prove impractical to prevent; the fallback is a
  separate play process (ADR-0020's revisit).
