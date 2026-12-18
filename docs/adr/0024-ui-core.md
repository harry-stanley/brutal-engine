# ADR-0024: One UI core for games and the editor

- **Status:** Accepted
- **Date:** 2026-12-18
- **Deciders:** the maintainer

## Context

- **Game UI is planned** as a retained element tree with a flexbox-subset layout, themes, widgets, gamepad navigation,
  IME text fields, data binding and rendering through Rendering2D ([Architecture 3.17](../03-architecture.md#317-in-game-ui-brutalengineui)).
- **The editor needs a UI** (ADR-0020), and it must look professional and high quality. The roadmap's former
  "ImGui-based editor" (quoted in [ADR-0020](0020-editor-before-1-0.md)'s Context) is rejected for that reason.
- **The game runs inside the editor** (ADR-0020) and draws through the editor's GPU device into a viewport, so a UI
  drawn by the engine's own renderer shares the device naturally.
- **ImGui already powers the debug overlay** ([ADR-0013](0013-imgui-without-brutal-backends.md)), in development
  builds only.
- **Game UI and editor UI need different widgets** but the same foundations: layout, GPU drawing of shapes, text and
  images, text editing with selection, clipboard and IME, input with focus and hit-testing, styling and themes,
  animation, high-DPI. The editor also needs docking, several OS windows, virtualised trees with thousands of rows,
  property grids, tables, menus and shortcuts.

## Options considered

1. **One UI core, two widget libraries** (the split Unreal uses: Slate for the editor, UMG for games on top). Pros:
   the expensive foundations are built once and proven by both; each widget library is designed for its users;
   everything draws through the engine's renderer. Cons: the core must serve zero-allocation game frames and rich
   desktop editing; the core becomes large, early work.
2. **A separate editor UI framework**, independent of game UI. Pros: total freedom for the editor. Cons: every
   foundation built twice (layout, text editing, styling, input), double the maintenance.
3. **The game UI module used as is for the editor** (Godot's and Unity's UI Toolkit approach). Cons: editor needs
   would reshape the game module, or the editor would be held back by it.
4. **A desktop framework** (for example Avalonia) with the game in a Vulkan viewport. Pros: polished desktop UI out of
   the box. Cons: a large new dependency, a second windowing system in the process, Vulkan image sharing between two
   renderers.
5. **Dear ImGui with docking.** Pros: fastest to build; already integrated. Cons: rejected: doesn't meet the look and
   quality bar.

## Decision

Decision (maintainer, 2026-12-18): option 1.

1. **A UI core library** provides layout, GPU drawing (anti-aliased shapes, rounded corners, borders, shadows,
   images, clipping), text display and editing (through the Text module, with selection, clipboard and IME), input
   (hit-testing, focus, keyboard, mouse, drag and drop), styling and themes, animation and high-DPI scaling.
2. **Game widgets** (the `UI` module of Architecture 3.17) and **editor widgets** (docking, several OS windows,
   virtualised trees and lists, property grids, tables, menus, context menus, shortcuts) are separate libraries on
   the core. Editor widgets never ship in games.
3. **The core keeps the engine's frame rules** for games: no allocation in steady-state frames. Editor-only
   features that allocate live in the editor widget library.
4. **The editor is not built on ImGui.** The debug overlay stays on ImGui in development builds for now; once the
   core exists, a later decision says whether to rebuild it on the core for one consistent look.
5. **A design system** (typography, spacing, colour and theme tokens, icons, component rules) is designed for the
   editor before its widgets are built; the reference look is chosen by the maintainer.
6. **Placement** in the layer map (the core and the game widgets in L4 next to the planned `UI` module; editor
   widgets with the editor in L6) is fixed in the UI core's design note.

## Consequences

- The UI core moves to M3 (editor foundations), before the minimal editor (M4); game widgets land in M5 with the
  other gameplay systems.
- Text (M2) must provide what text editing needs: caret positions, hit-testing, selection ranges, IME composition
  display, high quality at every DPI.
- Rendering2D (M2) must render into any target and draw the core's primitives efficiently.
- New risk: the UI core's scope (it is a UI framework); a spike early in M3 sizes it, with accessibility and IME
  scoped explicitly.
- docs/03 3.17 and the layer map are updated; the roadmap's "ImGui-based editor" wording is already gone (ADR-0020).
- Revisit if the core can't meet both the game frame rules and the editor's needs; option 2 (separate editor
  foundations) is the fallback.
