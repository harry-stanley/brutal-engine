# ADR-0022: Text scenes and prefabs

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

- **Scenes and prefabs are planned but not designed.** The world model has "scenes and prefabs as serialised entity
  templates (JSON in development, binary when cooked)" and "queries and serialisers emitted by the source generator"
  ([Architecture 3.6](../03-architecture.md#36-world-model)); the world note puts serialisers, scenes and prefabs in M2
  ([world note, section 9](../design/world.md#9-generated-code)).
- **The editor saves them** (ADR-0020), and projects live in git. Teams edit the same scenes; code-only users
  (projects are plain .NET applications) need to read, write or generate scenes without the editor.
- **Published games never read source scenes.** The cooker turns source assets into versioned binary packs
  ([Architecture 3.13](../03-architecture.md#313-assets-brutalengineassets-tool-brutalenginecook)).
- **NativeAOT forbids reflection-based serialisation**; the engine's generator already writes component registration
  and query loops ([world note, section 9](../design/world.md#9-generated-code)).
- **Components change shape over time.** World keys component data by stable ids with schema versions
  ([Architecture 3.21](../03-architecture.md#321-hot-reload-readiness)).

## Options considered

1. **Text in the project, binary only when cooked.** Pros: git diffs and merges work; files can be read and fixed by
   hand; code-only users and tools can generate them. Cons: larger and slower to open than binary; merge-friendliness
   needs a strict layout.
2. **Binary in the project too.** Pros: small and fast to open. Cons: no diffs or merges in git (teams need file
   locking), can't be read or fixed by hand, code-only users need a tool.
3. **Text by default, binary as an option for large scenes.** Cons: two formats to build, test and keep compatible,
   for a speed gain an editor cache gives anyway.
4. **Within option 1: JSON or a custom text format.** JSON: every tool can read it; .NET's source-generated
   `System.Text.Json` is NativeAOT-safe. A custom format reads more naturally but needs its own parser, documentation
   and tooling.

## Decision

Decision (maintainer, 2026-12-18): option 1, in JSON (option 4). Version control matters more than editor load speed.

1. **Scenes and prefabs are JSON files in the project.** Published builds contain only their cooked binary form.
   The editor may keep a binary cache in the project's ignored editor folder to open large scenes quickly; the JSON
   file is always the source of truth.
2. **Fixed layout for clean diffs and merges:** one entity per block; entities identified by stable ids, never by
   position; components in a stable order; fields in declaration order; fixed formatting; no timestamps or editor
   state. Saving an unchanged scene changes no bytes.
3. **Prefab instances store only their overrides.**
4. **Versions and migrations:** each file states its format version and each component's schema version; migrations
   run on load when a component's layout changes, and the editor offers to re-save. An unknown newer version is
   refused with a clear error.
5. **Generated, not reflected:** serialisers and the field metadata the inspector uses come from the source
   generator.
6. **The format is documented** for people and tools that write scenes without the editor.
7. **Other editor-authored assets** (materials, input maps, UI layouts, animation, localisation tables) follow the
   same rules. Project settings and `.meta` files are JSON too.

## Consequences

- docs/03 3.6 is reworded: JSON in projects (the source), binary when cooked.
- Serialisation, scenes and prefabs move to M3 (editor foundations) and stop being optional: the editor can't exist
  without them.
- The generator gains field metadata (name, type, default, range, tooltip, visibility) and JSON and binary
  serialisers.
- The cooker gains a scene and prefab importer producing the cooked binary form.
- Teams split large levels into sub-scenes and prefabs to keep edits apart; a merge helper for rare conflicts can
  follow later.
- Revisit if scene sizes in real projects make the JSON form too slow even with the editor cache.
