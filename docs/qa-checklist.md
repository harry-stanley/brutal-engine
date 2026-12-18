# Manual QA checklist (real hardware)

The hand checks that gate each release: the Manual QA row of the [testing strategy](05-testing-strategy.md#test-layers) and the "Manual QA checklist completed on real hardware" item of the [milestone definition of done](08-workflow.md#definition-of-done-for-a-milestone). Each check is a step that says which OS it runs on, whether it needs the maintainer at the PC, what hardware it needs, its entry point, what to do, the expected result and what its record holds.

CI can't run these checks: its runners have one virtual display at a fixed scale, no hardware GPU, no gamepad and no audio device to switch. Nothing here is automated. The list grows with the engine: checks for features that don't exist yet are under [Not yet](#not-yet), with the milestone that adds them, and the PR that lands such a feature moves its line into a step.

## Summary

| Step | Check | OS | Presence | Hardware |
|------|-------|----|----------|----------|
| [QA-1](#qa-1-hellowindow-windowed-runs) | HelloWindow windowed runs | Windows and Linux | Remote | None |
| [QA-2](#qa-2-window-interaction) | Window interaction | Windows and Linux | At the PC | None |
| [QA-3](#qa-3-spritestress-benchmark) | SpriteStress benchmark | Windows and Linux | Remote | None |
| [QA-4](#qa-4-content-size-at-scaled-displays) | Content size at 150 % and 200 % | Windows and Linux | At the PC on Windows; Remote on Linux | None |
| [QA-5](#qa-5-debug-overlay-at-scaled-displays) | Debug overlay at 150 % and 200 % | Windows and Linux | At the PC | None |
| [QA-6](#qa-6-display-scale-change-while-running) | Display scale change while running | Windows and Linux | At the PC | None |
| [QA-7](#qa-7-moving-between-displays-with-different-scales) | Moving between displays with different scales | Windows and Linux | At the PC | Second display |
| [QA-8](#qa-8-fullscreen-on-each-display) | Fullscreen on each display | Windows and Linux | At the PC | Second display |
| [QA-9](#qa-9-fatal-error-message-boxes) | Fatal-error message boxes | Windows and Linux | At the PC | None |
| [QA-10](#qa-10-sleep-and-resume) | Sleep and resume | Windows and Linux | At the PC | None |

## The machine

- **The reference machine:** AMD Ryzen 9 5950X and an NVIDIA GeForce RTX 2070 SUPER, dual boot: Windows 11, and Arch Linux (CachyOS) with KDE Plasma on Wayland. It is the only machine the checklist runs on.
- **macOS isn't checked.** It is best-effort and unverified ([ADR-0015](adr/0015-tested-platforms-windows-linux.md)).
- **Both OSes, one commit.** Every step runs under Windows and under Linux, on the same release-candidate commit of `main`. A half that can't run (Windows couldn't be booted for 0.2, [#656](https://github.com/harry-stanley/brutal-engine/issues/656)) is recorded as not run, and shipping without it is a deviation the maintainer decides, listed in the milestone's close-out in the [roadmap](09-roadmap.md).

## Presence and hardware

- **At the PC:** the maintainer sits at the reference machine, because the step needs someone to look at the screen, click, change Windows' display settings, sleep and wake the machine, or connect hardware.
- **Remote:** the step needs no one at the screen: it runs from a shell, for example an agent session on the booted OS, and everything its record needs is printed. It still needs a logged-in desktop session, because its windows are real. Booting Windows on the dual-boot machine needs the maintainer, so every Windows step waits for that boot.
- **Linux display scales** can be set from a shell in the logged-in Plasma session, as [#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651) did: `kscreen-doctor -o` lists the outputs, `kscreen-doctor output.<name>.scale.1.5` sets 150 %, and the scale goes back to 1 afterwards. Under Windows the scale is set by hand in Settings > System > Display > Scale.
- **Second display:** a second monitor connected to the reference machine. QA-7 needs the two set to different scales. M1's hand checks ran with one display ([#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651)). Without a second display, QA-7 and QA-8's multi-display part are recorded as not run.

## Before a run

1. Check out the release-candidate commit and record `git rev-parse HEAD`.
2. Leave the machine otherwise idle: QA-3 measures time.
3. Unset `CI` in the shell. With `CI` set, the host shows no message box ([runtime design, section 2](design/runtime.md#2-lifecycle)), and QA-9 would see none.
4. Build each entry point from the repository root:
   - **Release, JIT:** `dotnet build samples/<Sample> -c Release`, then `dotnet run --project samples/<Sample> -c Release --no-build -- <options>`.
   - **Release, NativeAOT:** `dotnet publish samples/<Sample> -c Release -r <rid> -o <dir>`, with `<rid>` `win-x64` or `linux-x64` and `<dir>` an absolute scratch directory outside the repository. Run `<dir>/<Sample>` (`<dir>\<Sample>.exe` under Windows).
   - **Debug:** `dotnet run --project samples/HelloWindow -c Debug -- <options>`. A Debug build is a development build: the debug overlay, validation and the leak check are on ([runtime design, section 9](design/runtime.md#9-the-debug-overlay)). The overlay starts hidden; the grave key (left of 1 on a US layout, `Scancode.Grave`) shows and hides it.
   - **The QA harness** (QA-4, QA-8, QA-9): a throwaway console app, not committed, with a project reference to `src/BrutalEngine.Platform.Sdl3` and using the public API only, as [#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651) did. It starts the platform with `SdlPlatform.Create`, prints `SdlPlatform.VideoDriver`, and after each step calls `IPlatform.PumpEvents` before it prints a window's `IWindow.Size`, `IWindow.PixelSize`, `IWindow.ContentSize`, `IWindow.DisplayScale` and `IWindow.PixelDensity`. Its source goes in the first record that uses it.
5. Under Linux, the samples use SDL's default video driver (`wayland` in a Plasma Wayland session) unless `SDL_VIDEO_DRIVER` is set. Under Windows the driver is `windows`.

## Recording results

Results go on one issue per release, `test: run the manual QA checklist for 0.N`, in that release's milestone: one comment per OS session, as M1's hand checks were recorded on [#97](https://github.com/harry-stanley/brutal-engine/issues/97#issuecomment-7257199107), [#416](https://github.com/harry-stanley/brutal-engine/issues/416#issuecomment-7257199930) and [#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651). A failed step gets its own fix issue, linked from the comment. A step that couldn't run says why and counts as not run, never as passed.

Each comment starts with the session's header, then one block per step:

```text
OS:            Windows 11 <edition> <version> (build <n>)
               or <distro>, kernel <uname -r>, KDE Plasma <version>, <Wayland or X11> session
Commit:        <full SHA>
GPU driver:    <nvidia-smi --query-gpu=driver_version --format=csv,noheader>
.NET SDK:      <dotnet --version>
Displays:      <output name>, <width>x<height> @ <Hz>, scale <s>   (one line per display)

QA-<n>         PASS, FAIL (fix issue #<m>) or NOT RUN (<why>)
Video driver:  windows, wayland or x11 (SDL_VIDEO_DRIVER's value, "default (wayland)" or "default (windows)" when it isn't set, or the harness's VideoDriver line)
Entry point:   <sample, JIT or NativeAOT, Release or Debug, full command line>, or the harness and what it called
Printed:       <exit code and the values the step's Record field names>
Notes:         <what was seen; a screenshot for every visual check>
```

## Steps

### QA-1: HelloWindow windowed runs

- **OS:** Windows and Linux
- **Presence:** Remote (on Windows, after the maintainer boots it)
- **Hardware:** None
- **Entry point:** `samples/HelloWindow`, Release, JIT and NativeAOT, with `--frames 900 --exercise-resize --validation --require-driver NvidiaProprietary`
- **Do:** run both builds once under Windows; under Linux run both builds with SDL's default driver and again with `SDL_VIDEO_DRIVER=x11` (XWayland). `--require-driver` makes a run on any device but the RTX fail with exit 3.
- **Expected:** every run exits 0. The host's last lines show the splash for at least 2.0 s (`splash: <n> frames over <s> s`), at least one scene frame, both resizes logged by HelloWindow, `0 managed bytes allocated over <n> steady-state frames`, and no validation message.
- **Record:** per run, the build, the video driver, the exit code and the host's last lines.
- **From:** S1 on Arch Linux ([#27](https://github.com/harry-stanley/brutal-engine/issues/27), results in the [spike results](spikes/README.md#s1-windowed-on-arch-linux-real-hardware)), now on the Runtime host.

### QA-2: Window interaction

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** None
- **Entry point:** `samples/HelloWindow`, Release, JIT and NativeAOT, with `--validation` and no frame limit
- **Do:**
  1. Watch the start: the BRUTAL splash, then the slowly cycling clear colour.
  2. Drag-resize the window larger and smaller.
  3. Minimise it for at least 10 s, watching the process's CPU use (Task Manager under Windows, `top -p <pid>` under Linux), then restore it.
  4. Close it with the window's close button.
  Under Linux, do this with SDL's default driver and again with `SDL_VIDEO_DRIVER=x11`.
- **Expected:** the splash shows the logo unaltered on black before the scene. While resizing, the clear colour fills the whole window with no stretched or stale area once the drag stops. While minimised, the process stays near 0 % CPU (the host waits for events, [runtime design, section 4](design/runtime.md#one-frame)); after restoring, the colour keeps cycling. Closing exits 0 with `0 managed bytes` in the last line and no validation message. Under X11, #27 saw the colour lag behind the window edge during a drag (an observation, not a failure): record whether it still does.
- **Record:** per build and driver, the exit code, the host's last lines, the CPU use while minimised, and a screenshot of the splash and of the scene.
- **From:** the interactive part of [#27](https://github.com/harry-stanley/brutal-engine/issues/27), and "minimise and restore" in the [platform design's manual tests](design/platform.md#12-testing).

### QA-3: SpriteStress benchmark

- **OS:** Windows and Linux
- **Presence:** Remote (on Windows, after the maintainer boots it). The machine must be otherwise idle.
- **Hardware:** None
- **Entry point:** `samples/SpriteStress`, Release, NativeAOT, windowed at the default size
- **Do:**
  1. `--benchmark --sprites 100000 --warmup 120 --frames 1000 --present-mode immediate --report <absolute path>`, validation off.
  2. `--benchmark --sprites 100000 --frames 300 --present-mode immediate --validation`.
- **Expected:** both runs exit 0. Run 1 meets the gate's targets in the [recorded results](../samples/SpriteStress/README.md#results): `cpu_ms` at most 8.3 ms at the median and the p99, and `steady_alloc_bytes` 0. Run 2 reports no validation message. A milestone that sets a new budget in the [roadmap](09-roadmap.md) updates these targets.
- **Record:** the `spritestress:` line of each run, the report file, the display mode and the driver version.
- **From:** the SpriteStress gate ([#388](https://github.com/harry-stanley/brutal-engine/issues/388)), whose Windows half is deferred check 1 of [#656](https://github.com/harry-stanley/brutal-engine/issues/656).

### QA-4: Content size at scaled displays

- **OS:** Windows and Linux
- **Presence:** At the PC on Windows; Remote on Linux (the scale is set with `kscreen-doctor`)
- **Hardware:** None
- **Entry point:** the QA harness
- **Do:** at each display scale of 100 %, 150 % and 200 % (set before the harness starts):
  1. Create a window with `IPlatform.CreateWindow`, `WindowOptions.ContentSize` 800x450, then another with 641x359.
  2. Create one window at the default 1280x720 and call `IWindow.SetContentSize` with 800x450, then with 641x359.
- **Expected:** every `ContentSize` equals its request. M1's runs were exact on both OSes, so a difference is explained in the record or gets a fix issue. `Size` is in pixels under Windows and in points under Wayland, `PixelSize` is the request times the scale, rounded to whole pixels ([platform design, window coordinates](design/platform.md#window-coordinates-pixels-and-content-units)).
- **Record:** a table per OS, as in #97 and #467: scale, path (create or `SetContentSize`), request, `Size`, `PixelSize`, `ContentSize`, `DisplayScale`, `PixelDensity`.
- **From:** window creation at 150 % and 200 % under Windows ([#97](https://github.com/harry-stanley/brutal-engine/issues/97#issuecomment-7257199107)); creation and `SetContentSize` under Linux ([#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651)); `SetContentSize` under Windows, deferred check 2 of [#656](https://github.com/harry-stanley/brutal-engine/issues/656).

### QA-5: Debug overlay at scaled displays

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** None
- **Entry point:** `samples/HelloWindow`, Debug, with no frame limit
- **Do:** at 100 %, 150 % and 200 % (set before the sample starts), show the overlay with the grave key, look at its panels, drag a panel by its title bar, then close the window.
- **Expected:** the overlay's text is sharp at every scale, not a 100 % font scaled up: about 13 pixels tall at 100 %, 20 at 150 % and 26 at 200 %, because ImGui lays out in content units and its font density follows the framebuffer scale ([overlay design, coordinates and scale](design/debug-overlay.md#coordinates-and-scale)). The panels take the same share of the window at every scale, and the mouse acts on the widget under the pointer. Closing exits 0.
- **Record:** a screenshot at each scale, the exit code and the host's last lines.
- **From:** deferred check 3 of [#656](https://github.com/harry-stanley/brutal-engine/issues/656) (from the clarification on [#390](https://github.com/harry-stanley/brutal-engine/issues/390)); the overlay wasn't run at a scale other than 1 under Linux either.

### QA-6: Display scale change while running

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** None
- **Entry point:** `samples/HelloWindow`, Debug, with no frame limit
- **Do:** start at 100 % and show the overlay. While the sample runs, change the scale to 150 %, then 200 %, then back to 100 % (Windows: Settings; Linux: `kscreen-doctor`), watching the window after each change. Then close it.
- **Expected:** the run keeps going through every change. After each one, the clear colour fills the whole window, and the overlay redraws sharp at the new scale, its panels at the same share of the window, with the mouse acting on the widget under the pointer. No validation message, and closing exits 0.
- **Record:** a screenshot after each change, the exit code and the host's last lines.
- **From:** "DPI change" in the [testing strategy's Manual QA row](05-testing-strategy.md#test-layers), and "changing Windows' scale setting" while running in the [platform design's manual tests](design/platform.md#12-testing).

### QA-7: Moving between displays with different scales

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** Second display
- **Entry point:** `samples/HelloWindow`, Debug, with no frame limit
- **Do:** set the two displays to different scales (for example 100 % and 150 %). Show the overlay, move the window from one display to the other and back, then close it.
- **Expected:** rendering continues throughout. On each display, the clear colour fills the window and the overlay's text is sharp at that display's scale, with the mouse acting on the widget under the pointer. No validation message, and closing exits 0.
- **Record:** each display's resolution and scale, a screenshot on each display, the exit code and the host's last lines.
- **From:** "moving a window between displays with different scales" in the [platform design's manual tests](design/platform.md#12-testing).

### QA-8: Fullscreen on each display

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** Second display
- **Entry point:** `samples/HelloWindow`, Release, JIT, with `--frames 900 --user-data <dir>` (`<dir>` an absolute path: a relative one exits 64); then the QA harness
- **Do:**
  1. Write `<dir>/engine.json` as `{ "window.mode": "borderless" }` and run the sample.
  2. With the harness, for each display in `IPlatform.Displays` (print its name, `DisplayInfo.Id`, `DisplayInfo.ContentScale` and `DisplayInfo.CurrentMode`): create a window with `WindowOptions.Display` set to that display and `WindowOptions.Mode` set to `WindowMode.BorderlessFullscreen`; then call `IWindow.SetExclusiveFullscreen` with a mode from `IPlatform.GetFullscreenModes` for that display other than the current one; then `IWindow.SetMode` with `WindowMode.Windowed`.
  With one display, run both steps on it and record the second display's part as not run.
- **Expected:** step 1's window covers the whole display it opens on, presents frames and exits 0. In step 2 every call succeeds; each borderless window covers its own display and nothing else; the exclusive mode changes that display only (Wayland compositors may not switch the display's mode: record what it does); and going back to windowed restores the desktop mode, with the window back at its content size on that display.
- **Record:** the display list, each call's result, each window's sizes and display after each call, and the exit code of step 1.
- **From:** "multi-monitor" in the [testing strategy's Manual QA row](05-testing-strategy.md#test-layers), and "multi-monitor fullscreen modes" in the [platform design's manual tests](design/platform.md#12-testing).

### QA-9: Fatal-error message boxes

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** None
- **Entry point:** the QA harness; then `samples/HelloWindow`, Release, JIT, with `--require-driver NoSuchDriver`
- **Do:**
  1. In a harness that makes no other SDL call, so SDL never starts, call `SdlPlatform.TryShowFatalError` with a recognisable title and message, then click OK.
  2. Run the same harness from a copy of its output without SDL's native library (`SDL3.dll` under Windows, `libSDL3.so*` under Linux; a build with no RID keeps them under `runtimes/<rid>/native/`).
  3. Run the sample with `CI` unset and click OK on the box it shows.
- **Expected:** in step 1, a native message box shows that title and message with an OK button, and the call returns `true` after OK, with no exception. In step 2, the call returns `false` with no exception and the harness exits 0; if the OS has its own SDL3 that gets loaded instead, record that and count step 2 as not run on that OS. In step 3, the host's fatal-error box appears before the sample exits, the log has a `Critical` line naming the driver mismatch, and the exit code is 3.
- **Record:** the printed return values and exit codes, a screenshot of each box, and under Linux which program drew it.
- **From:** the message box check under Windows ([#416](https://github.com/harry-stanley/brutal-engine/issues/416#issuecomment-7257199930)); Linux message boxes were never checked.

### QA-10: Sleep and resume

- **OS:** Windows and Linux
- **Presence:** At the PC
- **Hardware:** None
- **Entry point:** `samples/HelloWindow`, Release, JIT, with `--validation` and no frame limit
- **Do:** with the sample running, put the machine to sleep (Windows: Start > Power > Sleep; Linux: `systemctl suspend`), leave it for at least 30 s, wake it, wait until the desktop is back, then close the window.
- **Expected:** the window presents again: the colour keeps cycling. Whatever the driver reports on resume (nothing, a swapchain recreation, or a device loss the host recovers from, [runtime design, section 4](design/runtime.md#one-frame)), the run never hangs and closing exits 0 with no validation message. A hang, or an exit 4 because recovery failed, is a FAIL: attach the log and the crash report.
- **Record:** the host's lines from around the resume, the exit code and the last lines.
- **From:** "sleep/resume" in the [testing strategy's Manual QA row](05-testing-strategy.md#test-layers).

## Not yet

Checks the testing strategy or the platform design asks for whose features don't exist yet. Each becomes a step in the milestone that adds its feature.

- **Gamepad hot-plug** (M2, `Input`: gamepads): connect and disconnect a gamepad while a game runs. Needs a gamepad.
- **Audio device switch** (M2, `Audio` and `Audio.Sdl3`: device change handling): change the default audio output while audio plays. Needs a second audio output.
- **IME text commits** (M3, the UI core's text fields, [ADR-0024](adr/0024-ui-core.md)): compose and commit text with an input method editor. Today the platform delivers committed text only, and no sample has a text field.
