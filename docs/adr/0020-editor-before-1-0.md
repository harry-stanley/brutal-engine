# ADR-0020: A minimal editor before 1.0, with play inside the editor

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

- **Today's plan puts the editor after 1.0.** "A visual editor. It comes after v1, on the same runtime" is a v1
  non-goal ([Vision, non-goals](../01-vision-and-scope.md#non-goals-for-v1)), and the roadmap lists an "ImGui-based
  editor on the same runtime (scene view, inspector, asset browser, play-in-editor)" under "After 1.0"
  ([Roadmap](../09-roadmap.md#after-10-not-scheduled)).
- **The editor is a client of the public API** ("Everything the future editor does goes through the same public
  runtime API. The editor is a client of the engine, not a fork", [Vision, goal 5](../01-vision-and-scope.md#goals)).
  1.0 freezes that API under semver (docs/09, M6 [now M8]). An editor built after 1.0 would find its missing
  runtime capabilities only when the API can no longer change without a major version.
- **The editor is how beginners reach the engine.** Beginners write simple C#; the editor handles scenes, assets,
  settings, play and publishing. Code-only use stays first-class: every project is a plain .NET application.
- **The runtime isn't built for an editor yet.** `GameHost` owns `Main` and the whole loop
  ([runtime note, sections 1 and 4](../design/runtime.md#1-entry-points)), and a second host with the default SDL
  platform in one process throws. Worlds already allow an editor world and a play world side by side
  ([world note, section 3](../design/world.md#3-components-and-the-registry)).

## Options considered

1. **Editor shape**
   1. **A standalone editor that opens a project folder; code in an external IDE** (VS Code, Rider, Visual Studio);
      the editor rebuilds when code changes. Pros: the IDE's tooling and debugger, the project stays a normal
      `.csproj`. Cons: two applications open while working.
   2. Game-project first, with the editor as a companion tool. Pros: simplest. Cons: weak for beginners.
   3. An all-in-one editor with its own code editing. Cons: rebuilds what IDEs already do well.
2. **Where play runs**
   1. **In the editor's process** (Unity's model): the game's code is loaded into the editor and runs in its Game
      view. Pros: fastest iteration, live inspection of the playing world, one debugger attach. Cons: needs reloadable
      game code (ADR-0021) and a hostable runtime; a game crash can take the editor down; the editor runs JIT while
      shipped games run NativeAOT.
   2. In a separate process launched by the editor, with a live link (Godot's model). Pros: crash isolation, the
      same executable that ships. Cons: slower iteration, inspection only through the link.
3. **When**
   1. **Fully planned now, a minimal editor before 1.0.** Pros: the runtime API is proven by its most demanding
      client while it can still change. Cons: 1.0 moves out.
   2. Planned now, built after 1.0. Cons: the API is frozen before it's proven.
   3. Editor first, growing with every subsystem from M2. Cons: no foundations to build on yet.

## Decision

Decision (maintainer, 2026-12-18): options 1.1, 2.1 and 3.1.

1. **A standalone editor** opens a project folder; code is edited in an external IDE; the editor rebuilds on change
   and reloads the game's code (ADR-0021). Every project also builds, runs, tests and publishes with no editor.
2. **Play runs inside the editor's process.** The edit world is snapshotted into a play world; Stop throws the play
   world away. Protection for the minimal editor: exceptions from scripts and systems are caught per call and pause
   play; a watchdog notices a frame that doesn't finish and offers to break into the debugger; the editor autosaves
   and recovers unsaved work after a crash. A separate, abandonable game thread is reconsidered after measurement.
3. **Build and Run** also builds the game as it ships (development or NativeAOT release) and runs it as its own
   process, so NativeAOT-only problems are found from the editor. A live link from the editor to such a process
   comes after the minimal editor.
4. **A minimal editor ships before 1.0**: a launcher (new and open project, several editor versions side by side,
   each project opened with the version it records), the Scene view, Hierarchy, Inspector, Assets and Console panels,
   play mode with code reload, prefabs, and Build and Run. Later editor versions add the tilemap, input, audio,
   profiler, animation, UI, particle and lighting panels with their subsystems.
5. **The editor's UI** is built on the engine's own UI core with an editor widget library (ADR-0024), not ImGui.
6. **The runtime is hostable**: the editor owns the windows, the loop and the GPU device, and the runtime's services,
   worlds and modules start, tick and stop inside it, more than once per process. The same API lets advanced users
   drive the engine themselves (ADR-0019, level 4).

## Consequences

- The roadmap gains two milestones before 1.0: M3 "Editor foundations" (serialisation and scenes, the script layer,
  the hostable engine, code reload, the UI core, a testing package for games) and M4 "Minimal editor". Gameplay
  systems, visuals, networking and hardening become M5 to M8.
- docs/01 changes: the editor leaves the non-goals; a goal states that the editor is a client of the public API and
  ships in a minimal form before 1.0.
- Every subsystem from M5 on is built with its editor panel.
- New runtime requirements: a hostable engine (Start, Tick, Stop; several per process; an editor-owned window and
  device), rendering into any target, generated metadata for every serialised field, live edits with change
  notification, input routing to the focused Game view, audio per world.
- New risks: in-process play stability; JIT and NativeAOT behaving differently; 1.0 moving out by two milestones.
- Revisit the in-process model if crashes or hangs inside the editor prove common in practice: running play in a
  separate process remains possible because projects are plain .NET applications.
