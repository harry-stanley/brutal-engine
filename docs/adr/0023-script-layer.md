# ADR-0023: A per-entity script layer over the ECS

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

- **The world is an archetype ECS** ([ADR-0006](0006-world-model.md)): components are unmanaged structs, systems run in
  named schedules, and the generator writes the query loops. A system is a `[EcsSystem]` partial class whose
  `Execute` method receives component references (samples/SpriteStress/Systems/MoveSprites.cs).
- **Beginners write simple C#** and reach the engine through the editor (ADR-0020). The common mental model they bring
  from Unity and Godot is "attach a script to an object; it has Start and Update methods and fields I can set in the
  inspector". Writing a component, a system and its registration to make one object move is a large first step.
- **Hot paths allocate nothing** ([Vision, goal 4](../01-vision-and-scope.md#goals)); ECS components can't hold managed
  references ([Architecture 3.6](../03-architecture.md#36-world-model)).
- **Today, game code that throws ends the run** at the host's crash boundary
  ([runtime note, section 1](../design/runtime.md#1-entry-points)). In the editor (play inside the editor process,
  ADR-0020) one script's exception must not end the session.

## Options considered

1. **ECS core plus an opt-in script layer of normal C# classes.** A script is a class attached to an entity, with
   lifecycle methods and serialised fields; a built-in system runs scripts. Pros: the familiar model for beginners;
   fields, references, inheritance work. Cons: scripts may allocate and are slower at scale; two ways to write
   behaviour.
2. **Scripts as structs.** Pros: allocation-free. Cons: no object references, awkward to write; loses the point of an
   easy layer.
3. **Pure ECS.** Pros: one model, fastest. Cons: steep for beginners.
4. **A node/object model over the ECS for all gameplay** (Godot-style). Cons: hides the ECS, duplicates the world
   model, and makes the fast path harder to reach.

## Decision

Decision (maintainer, 2026-12-18): option 1.

1. **A script is a normal C# class** derived from an engine base class, attached to an entity in the editor or in
   code. Lifecycle: `OnStart`, `OnUpdate`, `OnFixedUpdate`, `OnDestroy`, `OnEnable`/`OnDisable`, and the physics
   callbacks when physics lands.
2. **Inside a script**, the entity, its transform, its components (`Get`, `TryGet`, `Add`), scene access (spawn,
   find, destroy) and the engine services (input, audio, assets, time, logging) are a property or call away.
3. **Serialised fields** (public fields, or fields marked for serialisation) are saved in scenes and shown in the
   inspector, including asset and entity references. Their metadata and serialisers come from the source generator,
   with no runtime reflection, so scripts work under NativeAOT.
4. **How it sits on the ECS:** a scripted entity has an unmanaged component holding handles to its script instances,
   which live in an engine-owned managed store; one built-in system per schedule calls them in a documented, stable
   order (the order added, changeable by an attribute or a project setting).
5. **Scripts may allocate.** They're the easy path; the zero-allocation rule binds engine code and systems, not
   scripts. The profiler shows each script's time and allocations, so the user sees when to move behaviour to a
   system.
6. **Exceptions from a script or system call are caught per call** in the editor and development builds: the error is
   reported with the entity and script, and play pauses in the editor. Release builds keep the host's crash rule.
7. **Systems stay the fast path.** Systems may also be registered by attribute and discovered by the generator, so
   neither layer needs registration code. Scripts and systems work on the same entities and components, so moving a
   behaviour from a script to a system is a refactor, not a rewrite; the documentation includes a worked example.
8. **Placement:** the script layer sits above Input, Audio, Assets and Rendering2D and below Runtime (an L4 module,
   name decided in its design note); World itself gains only what the layer needs from it (managed-handle storage
   and the per-call exception boundary).

## Consequences

- New module and design note in M3 (editor foundations), with the generator work for script fields shared with
  serialisation (ADR-0022).
- Scripts take part in code reload (ADR-0021): script instances are rebuilt from serialised fields after a reload.
- Documentation and samples teach scripts first, then systems.
- Performance budgets (100k sprites, 1M-entity iteration) are measured with systems, never scripts; the docs say so.
- Revisit if the script layer's cost or complexity starts to shape the ECS itself.
