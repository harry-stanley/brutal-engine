# Design: platform layer (`BrutalEngine.Platform`, backend `BrutalEngine.Platform.Sdl3`)

## Purpose

The platform layer is everything the engine needs from the operating system: windows, events, displays and DPI, headless mode, a virtual file system, user and app paths, a clock and message boxes ([Architecture 3.7](../03-architecture.md#37-platform-layer-brutalengineplatform-backend-platformsdl3)). `BrutalEngine.Platform` is the backend-neutral abstraction (L2 library). `BrutalEngine.Platform.Sdl3` implements it on SDL3 through BRUTAL's bindings (L2 backend, [ADR-0003](../adr/0003-sdl3-platform.md)). L3 and above see only `BrutalEngine.Platform` types; no SDL or other binding type appears in its public surface (enforced by the binding-surface rule in [architecture tests](architecture-tests.md#rules)).

This note is the API sketch for M1's Platform issues. Signatures are the contract; XML docs, `PublicAPI.Unshipped.txt` entries, argument validation and tests follow the usual rules ([Coding standards](../07-coding-standards.md#public-api-design)). Where a member says "main thread", calling it from any other thread throws `WrongThreadException` (see [threading](#9-threading)).

BRUTAL citations are paths in the BRUTAL repository, re-checked against the sources pinned with `Ahwoo.Brutal.Sdl` 2026.10.3. Behaviour marked **observed** was seen on Windows 11 with the RTX 2070 SUPER (SDL 3.4, a scratch probe run for this note) or in CI run 45599521930 (the #41 `vulkan-smoke` logs). Other statements about SDL's behaviour come from SDL 3's documentation and haven't been run for this note; the issue that implements each part verifies them.

## 1. Platform, windows and sizes

### The platform root

```csharp
namespace BrutalEngine.Platform;

public interface IPlatform : IDisposable
{
    string BackendName { get; }                 // "SDL3"
    string VideoDriver { get; }                 // the driver really in use: "windows", "x11", "wayland", "cocoa", "offscreen", "dummy"
    HeadlessMode Headless { get; }              // derived from VideoDriver, see section 3
    TimeProvider Clock { get; }                 // section 7
    string BaseDirectory { get; }               // section 6
    Result<string> GetUserDataDirectory();      // section 6

    Result<IWindow> CreateWindow(WindowOptions options);
    PlatformEventBatch PumpEvents();            // section 2
    PlatformEventBatch Events { get; }          // the batch of the last pump
    bool WaitForEvents(TimeSpan timeout);       // section 2

    IReadOnlyList<DisplayInfo> Displays { get; }
    Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display);

    IReadOnlyList<GamepadInfo> Gamepads { get; }        // in the order they were connected
    Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble);

    Result<string> GetClipboardText();
    Result SetClipboardText(string text);
    Result SetCursor(SystemCursor cursor);
    Result SetCursorVisible(bool visible);
    Result ShowMessageBox(MessageBoxRequest request);   // section 8
}
```

- **Created by a backend, owned by the host.** `SdlPlatform.Create` ([section 11](#11-what-platformsdl3-exposes)) returns it; the host (Runtime, a sample or a test) disposes it after every window and after the graphics device. There is no global instance.
- **One per process.** SDL's video subsystem and hints are process-wide, so a second live `SdlPlatform` is misuse (`InvalidOperationException`). The backend counts live instances in a `static int`, which the static-state rule allows (primitive).
- **Thread-safety:** main thread only, except `BackendName`, `VideoDriver`, `Headless`, `Clock` and `BaseDirectory` (immutable, any thread).
- **Allocation:** in steady state, `PumpEvents`, `Events`, `WaitForEvents`, `Displays`, `Gamepads`, `RumbleGamepad` and every `IWindow` getter allocate nothing (a pumped display or gamepad event rebuilds `Displays` or `Gamepads`, which allocates). `CreateWindow`, clipboard, cursor creation (first use of each shape), display changes, message boxes, `GetFullscreenModes`, `IWindow.SetExclusiveFullscreen` (the SDL backend re-reads the display's mode list) and failures (the error message) allocate.
- **Gamepad failures:** `RumbleGamepad` returns `NotFound` for a gamepad that isn't in `Gamepads`, `Unsupported` for one without rumble and `Native` when SDL or the device refuses; a strength outside 0 to 1 or a negative duration throws. When SDL can't start its gamepad subsystem, the platform logs a warning and runs with `Gamepads` empty.
- **Dispose** destroys any window the host forgot (logging a warning for each), closes the gamepads, then stops SDL's gamepad and video subsystems, and SDL itself only when no other SDL subsystem is running ([section 10](#10-native-status-checks-and-the-brutal-log-bridge)). A second `Dispose` does nothing; every other member then throws `ObjectDisposedException`.

### Windows: an object, not a handle

```csharp
public interface IWindow : IDisposable
{
    WindowId Id { get; }                        // matches PlatformEvent.Window
    WindowSize Size { get; }                    // SDL window coordinates: pixels on Windows and X11, points on macOS and Wayland
    WindowSize PixelSize { get; }               // drawable pixels
    WindowSize ContentSize { get; }             // PixelSize / DisplayScale, rounded to nearest (midpoint away from zero): the UI layout space
    float PixelDensity { get; }                 // PixelSize / Size
    float DisplayScale { get; }                 // SDL's content scale, relative to pixels
    WindowState State { get; }
    WindowMode Mode { get; }
    DisplayId Display { get; }
    bool IsTextInputActive { get; }
    bool IsRelativeMouseMode { get; }
    IVulkanSurfaceSource? VulkanSurface { get; } // section 4; null unless created with WindowSurface.Vulkan

    Result SetTitle(string title);
    Result SetContentSize(WindowSize contentSize);
    Result SetMode(WindowMode mode);            // Windowed or BorderlessFullscreen
    Result SetExclusiveFullscreen(DisplayMode mode);
    Result StartTextInput();
    Result StopTextInput();
    Result SetRelativeMouseMode(bool enabled);
}

public readonly record struct WindowId(uint Value);           // 0 = no window (events not tied to one)
public readonly record struct WindowSize(int Width, int Height);
public readonly record struct DisplayId(uint Value);          // 0 = invalid

[Flags] public enum WindowState { None = 0, Visible = 1, Minimized = 2, Maximized = 4, InputFocus = 8, MouseFocus = 16, Occluded = 32 }
public enum WindowMode { Windowed = 0, BorderlessFullscreen, ExclusiveFullscreen }
public enum WindowSurface { None = 0, Vulkan }

public sealed record WindowOptions
{
    public string Title { get; init; } = "BrutalEngine";
    public WindowSize ContentSize { get; init; } = new(1280, 720); // content units (below); each side 1..16384
    public WindowMode Mode { get; init; } = WindowMode.Windowed; // ExclusiveFullscreen is rejected here: use SetExclusiveFullscreen
    public bool Resizable { get; init; } = true;
    public bool HighPixelDensity { get; init; } = true;      // ask for full-resolution pixels on high-DPI displays
    public WindowSurface Surface { get; init; } = WindowSurface.Vulkan;
    public DisplayId? Display { get; init; }                 // null: the primary display
}
```

**Why an object.** A window owns a native resource with a strict destruction order (its graphics surface first, then the window, then the platform), and there are only a handful per process. [Architecture 3.3](../03-architecture.md#33-memory) gives owners `IDisposable` and keeps handles for non-owning references to many pooled objects; a window is the former. An interface also lets a window carry capabilities (`VulkanSurface`) without a lookup table. Events refer to windows by `WindowId`, a plain value, so the event struct stays unmanaged and allocation-free.

- `CreateWindow` returns a failed `Result` for expected failures: the OS or driver refused (`ErrorKind.Native` with SDL's message), or the requested surface can't work in this mode (`ErrorKind.Unsupported`, [section 3](#3-headless-mode)). Invalid options (`null`, sizes out of range, `ExclusiveFullscreen`) throw `ArgumentException`. A `Display` that doesn't exist fails with `ErrorKind.NotFound`: displays can be unplugged between enumeration and the call.
- **Getters are snapshots** taken at creation and updated by `PumpEvents`, so they stay consistent for a whole frame and cost no native call. Setters ask the OS; the snapshot changes when the resulting event is pumped (SDL applies some changes asynchronously). Two getters are the exception: `IsTextInputActive` and `IsRelativeMouseMode` change when their setter succeeds, because those changes have no OS event to pump.
- **Setters** return `Result`: the OS may refuse (relative mouse mode on the `offscreen` driver or without a mouse; SDL 3.4's `dummy` driver accepts borderless fullscreen, observed). `BE1001` flags a discarded one.
- Main thread only. After `Dispose`, every member throws `ObjectDisposedException`; a second `Dispose` does nothing.

### Window coordinates, pixels and content units

There are three sizes, because SDL's window coordinates mean different things on different OSes:

| Member | Meaning | SDL source |
|--------|---------|-----------|
| `Size` | The window in SDL's window coordinates, the space of mouse positions and `WindowResized`. Their unit is the OS's: pixels on Windows and X11, points on macOS and Wayland | `SDL_GetWindowSize` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:6330`) |
| `PixelSize` | The drawable size in pixels: what the swapchain uses | `SDL_GetWindowSizeInPixels` (`:6386`) |
| `PixelDensity` | `PixelSize / Size`: 1.0 on Windows at any scale setting, 2.0 on a Retina display with `HighPixelDensity` | `SDL_GetWindowPixelDensity` (`:6091`) |
| `DisplayScale` | SDL's content scale, relative to pixels: how many pixels one unit of content takes (2.0 at 200 % on Windows, and on a Retina display with `HighPixelDensity`) | `SDL_GetWindowDisplayScale` (`:6101`) |
| `ContentSize` | `PixelSize / DisplayScale` per side, rounded to the nearest integer with midpoints away from zero: the window in **content units**, where UI and gameplay lay out | derived |
| `DisplayInfo.ContentScale` | The display's content scale, in window coordinates, pixel density not included | `SDL_GetDisplayContentScale` (`:5990`) |

SDL's high-DPI documentation gives this example, a 3840x2160 display at 200 %:

| OS | `Size` | `PixelSize` | `PixelDensity` | `DisplayScale` | `ContentSize` |
|----|--------|-------------|----------------|----------------|---------------|
| Windows | 3840x2160 | 3840x2160 | 1.0 | 2.0 | 1920x1080 |
| macOS (`HighPixelDensity`) | 1920x1080 | 3840x2160 | 2.0 | 2.0 | 1920x1080 |

Rules:

- **Scale once, from pixels.** UI and layout work in content units and render at content × `DisplayScale` pixels. Laying out in `Size` units and also scaling by `DisplayScale` doubles the scale on macOS and Wayland, so nothing lays out in `Size`.
- **Converting positions:** pixels = window coordinates × `PixelDensity`; content units = pixels / `DisplayScale`.
- **Window sizes are requested in content units.** `WindowOptions.ContentSize` and `SetContentSize` take content units, so a 1280x720 window has the same physical size on every OS at the same scale setting. The backend converts with window coordinates = content × `DisplayScale` / `PixelDensity`. At creation it estimates with the target display's `ContentScale` (`SDL_GetDisplayContentScale`); `ContentScale` is already in window coordinates, so it is not divided by `PixelDensity` (window coordinates = content × `ContentScale`). Then it reads the new window's own `DisplayScale` and `PixelDensity` and resizes once if the estimate was off, rounding to whole window coordinates. `ContentSize` reports the result, which can differ from the request by rounding or because the OS clamped it.
- **Leaving fullscreen applies a pending content size.** Creation corrects only windowed windows, and SDL doesn't keep a size set while fullscreen. So a content size waiting for the window (the one it was created fullscreen with, or one `SetContentSize` gave while fullscreen) is applied by `SetMode(Windowed)`: the window is synced, resized once to that size in window coordinates and synced again. A pumped snapshot that finds the window windowed without `SetMode` drops the pending size instead.
- **Verified at 150 % and 200 %** on the reference machine, by hand ([section 12](#12-testing)): window creation under Windows 11 on SDL's `windows` driver ([#97](https://github.com/harry-stanley/brutal-engine/issues/97#issuecomment-7257199107)), and creation and `SetContentSize` under Linux on KDE Plasma 6.8.4 with SDL's `wayland` driver ([#467](https://github.com/harry-stanley/brutal-engine/issues/467#issuecomment-7685486651)). Each `ContentSize` came back exact for 800x450 and 641x359, with `Size` in pixels on Windows and in points on Wayland, as above. `SetContentSize` at Windows 150 % and 200 % isn't verified: a deviation for 0.2, moved to [#656](https://github.com/harry-stanley/brutal-engine/issues/656). The macOS row stays unverified: macOS is best-effort, with no CI ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)).

Each change is its own event: `WindowResized` (new `Size`), `WindowPixelSizeChanged` (new `PixelSize`), `WindowDisplayScaleChanged` (new `DisplayScale`; `PixelDensity` is re-read with it) and `WindowDisplayChanged` (moved to another display). `ContentSize` is recomputed after any of them. Proven behaviour the consumers must handle:

- **SDL reports a size change right after creating a window** (`samples/HelloWindow/HelloWindowApp.cs:173` at `2cf5dfc`; **observed** as `WindowPixelSizeChanged` on the `windows`, `offscreen` and `dummy` drivers), so consumers compare sizes instead of reacting to the event alone.
- **A minimised window can report a zero pixel size** (`samples/HelloWindow/SwapchainPlanner.cs:26` at `2cf5dfc`, `samples/HelloWindow/HelloWindowApp.cs:161` at `2cf5dfc`). `State` has `Minimized`, and renderers skip frames while it is set or `PixelSize` has a zero side.

### Displays

```csharp
public sealed record DisplayInfo
{
    public required DisplayId Id { get; init; }
    public required string Name { get; init; }
    public required DisplayRect Bounds { get; init; }        // desktop, in window coordinates
    public required DisplayRect UsableBounds { get; init; }  // minus taskbars and menu bars
    public required float ContentScale { get; init; }
    public required DisplayMode CurrentMode { get; init; }
    public bool IsPrimary { get; init; }
}

public readonly record struct DisplayRect(int X, int Y, int Width, int Height); // SDL's desktop coordinates (window coordinates)

public readonly record struct DisplayMode
{
    public DisplayId Display { get; init; }    // the display this mode belongs to
    public int Width { get; init; }            // in window coordinates, before pixel density
    public int Height { get; init; }
    public float PixelDensity { get; init; }   // pixels = Width x PixelDensity by Height x PixelDensity
    public float RefreshRate { get; init; }    // Hz; 0 if unknown
}
```

`DisplayInfo` and `DisplayMode` use init-only properties, not positional parameters, so fields can be added without breaking their constructors. A `DisplayMode` mirrors SDL's `SDL_DisplayMode` (`displayID`, `w`, `h`, `pixel_density`, `refresh_rate`; `Brutal.Sdl/Generated/Sdl.Structs.gen.cs:177-188`) without its pixel format, rational refresh rate and internal pointer. SDL's `w` and `h` are before pixel density (a 1920x1080 mode with density 2.0 has 3840x2160 pixels), and so are `Width` and `Height`.

`Displays` is a snapshot list rebuilt (allocating) at creation and whenever a display event is pumped (`DisplayAdded`, `DisplayRemoved`, `DisplayContentScaleChanged`, `DisplayCurrentModeChanged`). Sources: `SDL_GetDisplays` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:5905`, array freed with `SDL_free`, `:41`), `SDL_GetPrimaryDisplay` (`:5915`), `SDL_GetDisplayName` (`:5937`), `SDL_GetDisplayBounds` (`:5950`), `SDL_GetDisplayUsableBounds` (`:5960`), `SDL_GetCurrentDisplayMode` (`:6051`); `GetFullscreenModes` uses `SDL_GetFullscreenDisplayModes` (`:6000`); an unknown display (never seen, or unplugged since) is `ErrorKind.NotFound`. `SetMode(BorderlessFullscreen)` is `SDL_SetWindowFullscreen` (`:6536`).

**Exclusive fullscreen.** `SetExclusiveFullscreen(mode)` takes a mode from `GetFullscreenModes`; SDL accepts only modes it returned. A display's `DisplayInfo.CurrentMode` may be missing from that list (SDL's fullscreen list need not contain the desktop mode), so passing it can fail with `ErrorKind.NotFound`: pick the mode from `GetFullscreenModes`. The backend re-reads `SDL_GetFullscreenDisplayModes(mode.Display)` and uses the first entry whose `w`, `h`, `pixel_density` and `refresh_rate` equal the mode's exactly. Exact float comparison is sound because the values came from SDL unchanged. There is no "closest" matching: a game that wants the nearest mode picks it from `GetFullscreenModes` itself. If several entries differ only in pixel format, the first one SDL returned is used; for the same reason `GetFullscreenModes` lists such entries once, at the first one's position, since `DisplayMode` has no pixel format to tell them apart. Then it calls `SDL_SetWindowFullscreenMode` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:6111`) and `SDL_SetWindowFullscreen`. A mode that matches nothing (the display was unplugged, its modes changed, or the value was built by hand) fails with `ErrorKind.NotFound`; `default(DisplayMode)` (display 0) throws `ArgumentException`.

### Input-related window state

- **Text input** is per window: `StartTextInput`/`StopTextInput` (`SDL_StartTextInput` `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9101`, `SDL_StopTextInput` `:9131`). Only committed text is delivered (`TextInput` events). IME composition UI is out of scope for M1.
- **Relative mouse mode** is per window (`SDL_SetWindowRelativeMouseMode`, `:9302`); motion events then carry deltas while the cursor is hidden and confined.
- **Cursors and the clipboard** are on `IPlatform`: `SetCursor` creates each `SystemCursor` shape once (`SDL_CreateSystemCursor` `:9372`, `SDL_SetCursor` `:9382`) and frees them at `Dispose`; `SetCursorVisible` uses `SDL_ShowCursor`/`SDL_HideCursor` (`:9422`, `:9432`). Clipboard text is UTF-8 through `SDL_SetClipboardText`/`SDL_GetClipboardText` (`:5525`, `:5538`; the returned buffer is copied, then `SDL_free`d).

```csharp
public enum SystemCursor { Default = 0, Text, Wait, Crosshair, Progress, ResizeNwse, ResizeNesw, ResizeEw, ResizeNs, Move, NotAllowed, Pointer }
```

## 2. Event model

### The event struct

`PlatformEvent` is a tagged union: a 16-byte header plus a 24-byte payload whose meaning depends on `Kind`, 40 bytes in all (`[StructLayout(LayoutKind.Explicit, Size = 40)]`). It is unmanaged: no strings or references, so a buffer of them is one flat array that the GC never scans.

```csharp
public readonly record struct PlatformEventHeader(PlatformEventKind Kind, WindowId Window, long Timestamp);

public readonly struct PlatformEvent
{
    public PlatformEventKind Kind { get; }      // offset 0 (ushort); offsets 2-3 reserved
    public WindowId Window { get; }             // offset 4; default for platform-wide events
    public long Timestamp { get; }              // offset 8: Clock.GetTimestamp() when the pump translated it
    public PlatformEventHeader Header { get; }  // the three above

    // Payload views. Reading a view that Kind doesn't carry throws InvalidOperationException.
    public KeyEventData Key { get; }
    public TextEventData Text { get; }
    public MouseMotionData MouseMotion { get; }
    public MouseButtonData MouseButton { get; }
    public MouseWheelData MouseWheel { get; }
    public WindowSize Size { get; }
    public DisplayId Display { get; }
    public float Scale { get; }
    public GamepadDeviceData GamepadDevice { get; }   // the gamepad payloads: input.md, section 6
    public GamepadButtonData GamepadButton { get; }
    public GamepadAxisData GamepadAxis { get; }

    // Factories, for backends and tests. Each throws ArgumentException if header.Kind isn't one of its kinds, if a
    // Window* kind has a default Window, or if QuitRequested or a Display* or Gamepad* kind has a
    // non-default one.
    public static PlatformEvent Create(PlatformEventHeader header);                                   // kinds without a payload
    public static PlatformEvent CreateKey(PlatformEventHeader header, KeyEventData key);
    public static PlatformEvent CreateText(PlatformEventHeader header, TextEventData text);
    public static PlatformEvent CreateMouseMotion(PlatformEventHeader header, MouseMotionData motion);
    public static PlatformEvent CreateMouseButton(PlatformEventHeader header, MouseButtonData button);
    public static PlatformEvent CreateMouseWheel(PlatformEventHeader header, MouseWheelData wheel);
    public static PlatformEvent CreateSize(PlatformEventHeader header, WindowSize size);
    public static PlatformEvent CreateDisplay(PlatformEventHeader header, DisplayId display);
    public static PlatformEvent CreateScale(PlatformEventHeader header, float scale);
    public static PlatformEvent CreateDisplayScale(PlatformEventHeader header, DisplayId display, float scale);
    public static PlatformEvent CreateGamepadDevice(PlatformEventHeader header, GamepadDeviceData device);
    public static PlatformEvent CreateGamepadButton(PlatformEventHeader header, GamepadButtonData button);
    public static PlatformEvent CreateGamepadAxis(PlatformEventHeader header, GamepadAxisData axis);
}

public readonly record struct KeyEventData(Scancode Scancode, Keycode Keycode, KeyModifiers Modifiers, bool IsRepeat);
public readonly record struct TextEventData(int Offset, int Length);
public readonly record struct MouseMotionData(float X, float Y, float DeltaX, float DeltaY, MouseButtons Buttons);
public readonly record struct MouseButtonData(MouseButton Button, byte Clicks, float X, float Y);
public readonly record struct MouseWheelData(float X, float Y, float MouseX, float MouseY); // SDL's normal direction: flipped amounts are negated back, so +Y scrolls away from the user and +X right
```

Payloads, by kind (offsets are within the 40-byte event):

| Kinds | Factory | Views (offsets) |
|-------|---------|-----------------|
| `QuitRequested`, `WindowShown`, `WindowHidden`, `WindowMoved`, `WindowMinimized`, `WindowMaximized`, `WindowRestored`, `WindowFocusGained`, `WindowFocusLost`, `WindowMouseEntered`, `WindowMouseLeft`, `WindowOccluded`, `WindowExposed`, `WindowCloseRequested` | `Create` | none. `WindowMoved` carries no position: M1 has no window-position API |
| `KeyDown`, `KeyUp` | `CreateKey` | `Key` (16-27) |
| `TextInput` | `CreateText` (normally through `PlatformEventBuffer.AddText`) | `Text` (16-23) |
| `MouseMotion` | `CreateMouseMotion` | `MouseMotion` (16-35) |
| `MouseButtonDown`, `MouseButtonUp` | `CreateMouseButton` | `MouseButton` (16-27) |
| `MouseWheel` | `CreateMouseWheel` | `MouseWheel` (16-31) |
| `WindowResized` (window coordinates), `WindowPixelSizeChanged` (pixels) | `CreateSize` | `Size` (16-23) |
| `WindowDisplayChanged`, `DisplayAdded`, `DisplayRemoved`, `DisplayCurrentModeChanged` | `CreateDisplay` | `Display` (16-19) |
| `WindowDisplayScaleChanged` | `CreateScale` | `Scale` (20-23) |
| `DisplayContentScaleChanged` | `CreateDisplayScale` | `Display` (16-19) and `Scale` (20-23) |
| `GamepadAdded`, `GamepadRemoved`, `GamepadRemapped` | `CreateGamepadDevice` | `GamepadDevice` (16-19) |
| `GamepadButtonDown`, `GamepadButtonUp` | `CreateGamepadButton` | `GamepadButton` (16-23) |
| `GamepadAxisMotion` | `CreateGamepadAxis` | `GamepadAxis` (16-27) |

`Display` always sits at offset 16 and `Scale` at 20, so the one kind with both reads both. `QuitRequested`, the `Display*` kinds and the `Gamepad*` kinds have a default `Window`; every `Window*` kind has a real one, and key, text and mouse kinds carry the window SDL reports them for (the focused one), or a default `WindowId` when SDL reports none.

`PlatformEventKind` (`ushort`, `None = 0`) for M1: `QuitRequested`; window: `WindowShown`, `WindowHidden`, `WindowMoved`, `WindowResized`, `WindowPixelSizeChanged`, `WindowDisplayScaleChanged`, `WindowDisplayChanged`, `WindowMinimized`, `WindowMaximized`, `WindowRestored`, `WindowFocusGained`, `WindowFocusLost`, `WindowMouseEntered`, `WindowMouseLeft`, `WindowOccluded`, `WindowExposed`, `WindowCloseRequested`; keyboard and text: `KeyDown`, `KeyUp`, `TextInput`; mouse: `MouseMotion`, `MouseButtonDown`, `MouseButtonUp`, `MouseWheel`; displays: `DisplayAdded`, `DisplayRemoved`, `DisplayContentScaleChanged`, `DisplayCurrentModeChanged`. Added since: `GamepadAdded`, `GamepadRemoved`, `GamepadRemapped`, `GamepadButtonDown`, `GamepadButtonUp`, `GamepadAxisMotion`. New kinds are appended, never renumbered. Every other SDL event (gamepad touchpads and sensors, joysticks that aren't gamepads, touch, pen, drops, IME editing, audio devices) is ignored.

- **Mouse positions** are in window coordinates, the same space as `Size` (SDL's float coordinates). Convert them as in [section 1](#window-coordinates-pixels-and-content-units).
- **Timestamps** come from `IPlatform.Clock` at translation, not from SDL's event timestamp, whose time base is SDL's own. Events of one pump keep the OS order, and that order (not the timestamp) is what input latching ([Architecture 3.10](../03-architecture.md#310-input-brutalengineinput)) relies on.

### Keys

- `Scancode` (`enum : ushort`) is the physical key. Values 4-231 are USB HID keyboard usage IDs; the rest are SDL's own values. Every value is SDL's (`SdlScancode.A = 4`, `Brutal.Sdl/Generated/Enums/SdlScancode.gen.cs:10`), so translation is a range check plus a cast. A Platform.Sdl3 test asserts every member's value equals the SDL member of the same name.
- `Keycode` (`readonly record struct` over `uint`) is the key in the current layout: a Unicode code point for keys that produce one, otherwise the scancode with bit 30 set. That is SDL's encoding (`SdlKeycode.A = 97`, `F1 = 1073741882`, `Brutal.Sdl/Generated/Enums/SdlKeycode.gen.cs:19,75`; mask `Sdl.Constants.KeycodeScancodeMask = 0x40000000`, `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:788`), documented as ours. Members: `IsCharacter`, `Character` (a `Rune`), `FromScancode(Scancode)`.
- `KeyModifiers` (`[Flags] enum : ushort`) uses SDL's bit values (`Brutal.Sdl/Generated/Sdl.Constants.gen.cs:386-403`: `LeftShift = 1` ... `Scroll = 0x8000`), with `Shift`, `Control`, `Alt` and `Gui` as both-sides combinations.
- `MouseButton` (`enum : byte`, `None = 0, Left = 1, Middle, Right, X1, X2`) and `MouseButtons` (`[Flags] enum : byte`, `None = 0, Left = 1 ... X2 = 16`) match SDL's numbering (`SDL_BUTTON_*`, `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:27-31`; `SdlMouseButtonFlags`, `Brutal.Sdl/Generated/Enums/SdlMouseButtonFlags.gen.cs:10-14`). Both are byte-backed so that `MouseButtonData` is 12 bytes and `MouseMotionData` 20, as the payload table needs.

### One buffer per pump

```csharp
public readonly ref struct PlatformEventBatch
{
    public ReadOnlySpan<PlatformEvent> Events { get; }
    public bool HasDeferredEvents { get; }                    // more were waiting; they come next pump
    public ReadOnlySpan<byte> GetText(in PlatformEvent textEvent); // the UTF-8 bytes of a TextInput event
}

public sealed class PlatformEventBuffer   // filled by backends; read through PlatformEventBatch
{
    public PlatformEventBuffer(int eventCapacity, int textCapacityBytes);
    public int Capacity { get; }
    public int Count { get; }
    public bool HasRoom { get; }            // room for one more event, and at least TextReserveBytes of text
    public const int TextReserveBytes = 1024;
    public long DeferredPumpCount { get; }  // pumps that stopped because the buffer was full
    public long TruncatedTextCount { get; } // TextInput events cut to fit
    public void Clear();
    public void Add(in PlatformEvent platformEvent);     // throws InvalidOperationException when full
    public void AddText(WindowId window, long timestamp, ReadOnlySpan<byte> utf8);
    public void MarkDeferred();                          // records that the pump stopped with events left
    public PlatformEventBatch AsBatch();
}
```

Only the backend knows that SDL still had events queued when the buffer filled up, so it records that with `MarkDeferred`: it sets the batch's `HasDeferredEvents` and counts the pump once in `DeferredPumpCount` (calling it again in the same pump changes nothing). `Clear` resets the flag and keeps both counters.

- **Who pumps:** the host, once per frame on the main thread (`IPlatform.PumpEvents`, [Architecture 3.2](../03-architecture.md#frame-loop-fixed-step-simulation-variable-rate-rendering)). Each pump clears the buffer, lets SDL collect OS events once (`SDL_PumpEvents`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9507`), then dequeues and translates one event at a time with `SDL_PeepEvents(SDL_GETEVENT)` over SDL's whole type range (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9517`) while `HasRoom` holds, reading the platform clock once per dequeued event for its timestamp. When the buffer is full, it records the deferral only if `SDL_PeepEvents(SDL_PEEKEVENT)` still finds an event. Input and the host then read the same batch through `Events`.
- **Why not `SDL_PollEvent`: SDL's poll sentinel** (observed on the dummy driver, Ahwoo.Brutal.Sdl 2026.10.3). `SDL_PollEvent` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9579`) and `SDL_WaitEventTimeout` (:9599) queue an internal `SDL_EVENT_POLL_SENTINEL` (`SdlEventType.PollSentinel`, 0x7F00, `Brutal.Sdl/Generated/Enums/SdlEventType.gen.cs:129`) behind the events already queued, and `SDL_PollEvent` returns false when it reaches it. A polling pump that stopped on a full buffer would leave the sentinel queued, so the next pump would stop at it with real events behind (a frame of delay). A full-range `SDL_HasEvents` (:9549) counts the sentinel, so an exactly full buffer with only a sentinel left would report a deferral. `SDL_PumpEvents` queues no sentinel; `SDL_PeepEvents` with `SDL_GETEVENT` skips and removes one it reaches, and with `SDL_PEEKEVENT` skips it. So a sentinel left anywhere in the queue (by `SDL_WaitEventTimeout`, for example) neither delays events nor reports a deferral.
- **Capacity:** `PlatformOptions.EventCapacity`, default 1,024 events (40 KiB), and `TextCapacityBytes`, default 8 KiB; both fixed at creation. A frame with more events than that is a hitch, not normal input.
- **Overflow policy: defer, never drop.** When the buffer is full, the pump stops dequeuing: the rest stay in SDL's own queue, in order, and arrive at the next pump (`HasDeferredEvents`, `DeferredPumpCount`). Dropping either end loses edges: dropping the newest loses key releases (stuck keys), dropping the oldest loses presses whose releases survive. Deferring only delays them by a frame. The one lossy case is text: SDL 3's text events have no length limit (`SdlTextInputEvent.text` is a `byte*`, `Brutal.Sdl/Generated/Sdl.Structs.gen.cs:348`), so a single event longer than the remaining text space (at least 1 KiB, because the pump stops below `TextReserveBytes`) is cut at a code-point boundary and counted in `TruncatedTextCount`.
- **Lifetime:** a batch, and the spans and text it hands out, are valid until the next `PumpEvents` or `Dispose` (`WaitForEvents` keeps the event it receives aside and doesn't touch the current batch). Reading one after that is a bug; the `ref struct` keeps a batch from being stored in a field.
- **Zero allocation:** the event array and text buffer are allocated once at creation; translating, adding and reading allocate nothing. An allocation test pumps 1,000 batches of every kind and asserts 0 bytes ([section 12](#12-testing)).
- **Waiting:** `WaitForEvents(timeout)` blocks in `SDL_WaitEventTimeout` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9599`) and keeps the event it receives raw, with the clock's reading at the wait as its timestamp, copying its text (if any) into the pump's own storage, because SDL 3's event text is SDL-owned memory released by later event calls. It isn't translated then: the next pump translates it first and hands it out first. The current batch isn't touched. It returns false on timeout. Hosts use it while every window is minimised, as HelloWindow does (`samples/HelloWindow/HelloWindowApp.cs:161-170` at `2cf5dfc`).
- **Snapshots:** every window-range event the pump takes, including the ones it doesn't translate, refreshes the snapshot of the window it names from the pump; a refresh that finds the window windowed clears a pending fullscreen size (the content size kept, when the window was created fullscreen or resized while fullscreen, for its return to windowed).
- **Displays:** a display-range event sets a flag on the pump; the platform's `Displays` getter acknowledges it by rebuilding the list, so the pump itself never allocates for it.
- **Gamepads:** a gamepad added, removed or remapped event first opens, closes or reads that gamepad, which rebuilds `Gamepads` (allocating), and is then added to the batch, but only for a gamepad the platform holds. One that SDL can't open logs a warning and sends no event, neither when it is added nor when it is removed, and a second added event for an open one adds nothing. So `Gamepads` is as it is after the whole batch, and an event can name a gamepad that is gone again. An event can also name one that was never added: a gamepad that another user of SDL had open before the platform started may send button and axis events, but no added or removed event, and isn't in `Gamepads`. The pump passes those on, and a reader ignores the ids it doesn't know. A remap can swallow a release: a button held at that moment may never send its `GamepadButtonUp`, not even when the gamepad is unplugged, a trigger held then may send nothing when it is let go, and a stick whose axis is another one now never sends the 0 of the old one. So whoever keeps a state releases everything of that gamepad at `GamepadRemapped`, as the [input note, section 6](input.md#players-and-assignment) says for Input. Axis values are normalised as in the [input note, section 6](input.md#what-platform-adds-after-the-020-release), and a button or an axis without a member is ignored; both allocate nothing. By default SDL drops gamepad events while the game has a window and none has the focus; it still sends releases then. So the platform sets `SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS` to 1 before it starts the gamepads. A value that is there already, from the environment or another user of SDL, stays as it is instead, and that is logged at `Information`. When the platform stops, it resets the hint only if it set it and the value is still 1, so a value that another user set during the run stays too. Only a 1 set by another user during the run can't be told apart, and is reset.
- **Quit:** `QuitRequested` (all windows closed, or the OS asked) and `WindowCloseRequested` are plain events; closing is the host's decision.

## 3. Headless mode

```csharp
public enum HeadlessMode
{
    None = 0,   // real windows on the desktop
    Offscreen,  // invisible windows; Vulkan presents through VK_EXT_headless_surface where a driver offers it
    NoSurface,  // invisible windows with no graphics surface: platform tests, servers
}
```

The host asks for it with `PlatformOptions.Headless`. The backend picks the SDL video driver before `SDL_Init` by setting the `SDL_VIDEO_DRIVER` hint (`Sdl.Constants.HintVideoDriver`, `Brutal.Sdl/Generated/Sdl.Constants.gen.cs:316`; `SDL_SetHint`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11814`), as HelloWindow does (`samples/HelloWindow/HelloWindowApp.cs:98-102` at `2cf5dfc`):

| Mode | SDL driver | Windows | Linux | macOS |
|------|-----------|---------|-------|-------|
| `None` | SDL's default | `windows` | `x11` or `wayland` | `cocoa` |
| `Offscreen` | `offscreen` | windows work; Vulkan surfaces don't (below) | works (Mesa lavapipe in CI) | expected to work on bundled MoltenVK; unverified, no CI ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)) |
| `NoSurface` | `dummy` | works | works | works |

Rules:

- **The driver in use wins.** An `SDL_VIDEO_DRIVER` environment variable overrides the hint, and `SDL_SetHint` then returns false (**observed**: with the variable set to `dummy`, the hint `offscreen` was refused and `dummy` was used). So a refused hint is not an error. After `SDL_Init` the backend reads `SDL_GetCurrentVideoDriver` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:5882`), exposes it as `VideoDriver`, and derives `Headless` from it (`offscreen` is `Offscreen`, `dummy` is `NoSurface`, anything else `None`). If the host asked for a headless mode and the driver doesn't give it, `SdlPlatform.Create` fails with `ErrorKind.Unsupported`, naming the driver and the variable. A host that asked for `None` gets whatever the user forced, and can read it from `Headless`.
- **`NoSurface` has no Vulkan.** SDL's `dummy` driver refuses `SDL_WINDOW_VULKAN` (**observed**: "Vulkan support is either not configured in SDL or not available in current SDL video driver (dummy) or platform"). `CreateWindow` with `WindowSurface.Vulkan` therefore fails fast with `ErrorKind.Unsupported` without calling SDL. Platform tests use `WindowSurface.None`.
- **`Offscreen` and Vulkan on Windows fail fast.** SDL's offscreen driver creates surfaces with `VK_EXT_headless_surface`, and no Windows driver we have offers it (NVIDIA on the RTX 2070 SUPER, Mesa lavapipe for Windows; `samples/HelloWindow/README.md:131-132` at `2cf5dfc`). SDL doesn't fail the window: on Windows it creates it and lists only `VK_KHR_surface` as required (**observed**, with "Installed Vulkan doesn't implement the VK_EXT_headless_surface extension" on SDL's log), while on Linux and macOS it lists `VK_KHR_surface, VK_EXT_headless_surface` (**observed**, CI run 45599521930, HelloWindow's "Instance extensions" lines on ubuntu-24.04 and macos-15). So for an `Offscreen` window with `WindowSurface.Vulkan`, the backend reads SDL's required extensions right after creating the window and, if `VK_EXT_headless_surface` isn't among them, destroys the window and returns `ErrorKind.Unsupported`: "Headless Vulkan windows need VK_EXT_headless_surface, which no installed Vulkan driver offers. Windows drivers don't; run windowed." The rule is about the extension, not the OS, so a future Windows driver that offers it simply works. Windows GPU tests run windowed (the CI runner has a desktop session).
- **Swapchain extent.** A headless surface reports an undefined current extent (`0xFFFFFFFF`), so the swapchain takes its size from `PixelSize` (`samples/HelloWindow/SwapchainPlanner.cs:19-20` at `2cf5dfc`). That is Graphics' rule; Platform guarantees `PixelSize` is real in every mode.
- Headless platforms never show message boxes ([section 8](#8-message-boxes-and-fatal-errors)).

## 4. Vulkan surface source

Decision (maintainer, 2026-11-26): add one documented L2 edge Graphics → Platform; the window exposes a backend-neutral surface source (`nint` and spans only), implemented by Platform.Sdl3. This section owns that capability's definition; `docs/design/graphics.md` (#54) references it and builds swapchain creation on it.

```csharp
namespace BrutalEngine.Platform;

public interface IVulkanSurfaceSource
{
    int RequiredInstanceExtensionCount { get; }
    ReadOnlySpan<byte> GetRequiredInstanceExtension(int index);   // UTF-8 name, no NUL terminator
    Result<nint> CreateVulkanSurface(nint instance);              // returns the VkSurfaceKHR
}
```

- **Extension names** are what the instance must enable to create surfaces for this window, e.g. `VK_KHR_surface` and `VK_KHR_win32_surface`. They come from `SDL_Vulkan_GetInstanceExtensions` (`Brutal.Sdl/Manual/Libraries/Sdl.Vulkan.cs:9-17`), called through the raw binding once at window creation and copied into storage the window owns: BRUTAL's convenience wrapper allocates a `string[]` per call (`:47-59`). The names are ASCII, valid UTF-8, and the same for every window of one platform, so a graphics backend reads them from its first window before creating its instance. Getters allocate nothing and run on any thread. `index` outside `0..Count-1` throws `ArgumentOutOfRangeException`. The spans stay valid while the window is alive.
- **`CreateVulkanSurface(instance)`** calls the raw `SDL_Vulkan_CreateSurface` (`Brutal.Sdl/Manual/Libraries/Sdl.Vulkan.cs:19-32`) with no allocation callbacks, not BRUTAL's wrapper, which throws instead of returning a status (`:61-67`). `instance` is the `VkInstance`, which must have been created with every required extension. It returns the `VkSurfaceKHR` as `nint`: a non-dispatchable 64-bit handle fits because every supported RID is 64-bit, and it is what BRUTAL's binding passes (`Brutal.Sdl/Manual/Libraries/Sdl.Vulkan.cs:7`). Expected failure is a `Result`, never an exception: SDL's error text with `ErrorKind.Native`. Misuse throws: `instance == 0` (`ArgumentException`), a disposed window (`ObjectDisposedException`), the wrong thread (`WrongThreadException`).
- **Ownership.** The caller owns the surface. The graphics backend that created it destroys it with `vkDestroySurfaceKHR` from its own instance (as HelloWindow does, `samples/HelloWindow/VulkanContext.cs:103-106` at `2cf5dfc`), after its swapchain and **before the window is disposed** and before the instance is destroyed. The window can't observe `vkDestroySurfaceKHR`, so it can't check this: the order is a documented rule kept by the host's reverse-order shutdown (graphics before platform, [Architecture 3.2](../03-architecture.md#lifecycle)). Likewise there is at most one live surface per window, a rule the window can't check for the same reason.
- **Threads.** `CreateVulkanSurface` is main thread only (window-system calls; on macOS the Metal layer must be made there). The extension getters are any thread.
- **Lifetime.** Exists exactly as long as its window: `IWindow.VulkanSurface` returns the same object until `Dispose`, after which its members throw `ObjectDisposedException`. It is `null` for a window created with `WindowSurface.None`.
- **A window that can't present doesn't exist.** A headless window that would need `VK_EXT_headless_surface` without a driver offering it fails at `CreateWindow` with `ErrorKind.Unsupported` ([section 3](#3-headless-mode)), so every `IVulkanSurfaceSource` handed out can at least attempt a surface. Whether a queue family can present to it is Graphics' check.

**The layer edge.** Approving this note approves one listed same-layer edge, which P1 adds to `EngineLayers` (`tests/BrutalEngine.Architecture.Tests/EngineLayers.cs:51-55`) and to the edge table in [architecture tests](architecture-tests.md#the-layer-map) with this reason:

| Edge | Reason |
|------|--------|
| Graphics → Platform | the render interface creates swapchains for Platform windows through `IVulkanSurfaceSource` ([platform](platform.md#4-vulkan-surface-source)) |

Only Graphics gets the edge. `Graphics.Vulkan` must not reference Platform: the map allows a backend exactly one same-layer edge, to the abstraction it implements (`tests/BrutalEngine.Architecture.Tests/LayerMap.cs:108-115`), and the layering rule checks direct references (`tests/BrutalEngine.Architecture.Tests/LayeringRule.cs:65`). So Graphics hands the backend the surface source through a Graphics-owned type, and no Graphics.Vulkan signature or call names an `IWindow` or `IVulkanSurfaceSource`.

## 5. Virtual file system

All engine file access goes through mount points ([Architecture 3.7](../03-architecture.md#37-platform-layer-brutalengineplatform-backend-platformsdl3)). The VFS is pure managed code (`System.IO` for directories), lives in `BrutalEngine.Platform` (namespace `BrutalEngine.Platform.Vfs`), and needs no backend. The in-memory file system is a public type here, not a test-only helper (Decision (maintainer, 2026-11-26): TestUtilities moves to M1, and its in-memory VFS lands with Platform).

### Paths

```text
path    = scheme "://" [ segment *( "/" segment ) ]
scheme  = lower *( lower / digit / "-" )       ; 1-32 characters, e.g. res, user, test-assets
segment = 1*( allowed character )              ; at most 255 bytes in UTF-8
```

- **Allowed characters:** any Unicode scalar except U+0000 to U+001F, U+007F, and `\ / : * ? " < > |`. A segment may not end in `.` or a space, or be a Windows device name (`CON`, `PRN`, `AUX`, `NUL`, `COM1`-`COM9`, `LPT1`-`LPT9`, in any case, with or without an extension). A segment is at most 255 bytes in UTF-8, the Linux limit for a file name (ext4's `NAME_MAX` counts bytes); that is never looser than Windows' 255 UTF-16 code units, so a 200-character CJK name (600 bytes) is rejected everywhere instead of failing only on Linux. The whole path is at most 1,024 bytes in UTF-8. These are the rules of the strictest supported OS for each limit, so a path that works on one OS works on all three.
- **Normalisation:** `.` segments are removed, repeated `/` are collapsed and a trailing `/` is dropped. Nothing else changes: no case folding, no Unicode normalisation, and `\` is rejected rather than converted, so Windows-only paths fail everywhere.
- **Traversal rejection:** a `..` segment is invalid anywhere. Paths are never resolved against a parent, so no valid path can name anything outside its mount.
- **Comparison** is ordinal and case-sensitive on every OS.

```csharp
namespace BrutalEngine.Platform.Vfs;

public readonly struct VfsPath : IEquatable<VfsPath>
{
    public static VfsPath Parse(string path);                  // ArgumentException if invalid (for literals in code)
    public static bool TryParse(string? path, out VfsPath result); // for data and user input
    public string Scheme { get; }                              // "res"
    public string RelativePath { get; }                        // "textures/hero.png"; "" for the mount root
    public string Name { get; }                                // last segment, "" for the root
    public VfsPath Combine(string relative);                   // relative is parsed with the same rules
    public bool IsDefault { get; }                             // default(VfsPath) is invalid: passing it throws ArgumentException
    public override string ToString();                         // "res://textures/hero.png"
}
```

`VfsPath` is immutable and thread-safe. `Parse`/`TryParse` allocate (the normalised text and its two parts); paths are built at load time, not per frame.

### Mounts and operations

```csharp
public sealed class VirtualFileSystem
{
    public void Mount(string scheme, IFileSystem fileSystem);     // duplicate or invalid scheme: InvalidOperationException / ArgumentException
    public bool Unmount(string scheme);
    public bool IsMounted(string scheme);

    public Result<bool> Exists(VfsPath path);
    public Result<VfsEntryKind> GetEntryKind(VfsPath path);
    public Result<byte[]> ReadAllBytes(VfsPath path);
    public Result<Stream> OpenRead(VfsPath path);                 // the caller disposes the stream
    public Result WriteAllBytes(VfsPath path, ReadOnlySpan<byte> contents); // atomic replace, creates parent directories
    public Result Delete(VfsPath path);                           // a file, or an empty directory
    public Result CreateDirectory(VfsPath path);
    public Result<IReadOnlyList<VfsEntry>> List(VfsPath directory); // one level, sorted ordinally
}

public interface IFileSystem   // what a mount implements; relativePath is a normalised VfsPath.RelativePath
{
    bool IsReadOnly { get; }
    Result<VfsEntryKind> GetEntryKind(string relativePath);
    Result<byte[]> ReadAllBytes(string relativePath);
    Result<Stream> OpenRead(string relativePath);
    Result WriteAllBytes(string relativePath, ReadOnlySpan<byte> contents);
    Result Delete(string relativePath);
    Result CreateDirectory(string relativePath);
    Result<IReadOnlyList<VfsEntry>> List(string relativePath);
}

public enum VfsEntryKind { None = 0, File, Directory }
public readonly record struct VfsEntry(string Name, VfsEntryKind Kind, long Length); // Length is 0 for directories
```

Mount points:

| Scheme | Mounted by | Backed by | Writable |
|--------|-----------|-----------|----------|
| `res://` | the host (Runtime) | `DirectoryFileSystem` over `IPlatform.BaseDirectory`, or an absolute directory the host passes (the game's `Assets/` folder, `$(BrutalEngineAssetsDirectory)`, in development). Packs arrive with Assets in M2 | no |
| `user://` | the host | `DirectoryFileSystem` over `IPlatform.GetUserDataDirectory()` | yes |
| any other scheme | tests, tools | usually `InMemoryFileSystem` | as created |

Errors (`EngineError.Kind`):

| Failure | Kind |
|---------|------|
| No file system mounted at the scheme; the entry doesn't exist; a file was expected and a directory found, or the reverse | `NotFound` |
| Write, delete or create on a read-only mount; a file too large for `ReadAllBytes` (over `Array.MaxLength`) | `Unsupported` |
| Access denied by the OS | `Unavailable` |
| Any other OS I/O error (sharing violation, disk full, deleting a non-empty directory) | `Io`, with the OS message and `HResult` as `NativeCode` |
| Programming errors: `default(VfsPath)`, `null` arguments, mounting a scheme twice | exceptions, as above |

Backends:

- **`DirectoryFileSystem(DirectoryFileSystemOptions options)`** with `RootDirectory` (fully qualified and existing: a relative root throws `ArgumentException`, a missing one `DirectoryNotFoundException`), `IsReadOnly` and, with [#264](https://github.com/harry-stanley/brutal-engine/issues/264), `VerifyCase` (default true). Paths are joined under the root after VFS validation, so they can't leave it lexically; the OS resolves them, so symbolic links inside the root are followed, except that a write's rename replaces a link at its target name with a regular file and a delete removes the link itself, whatever it leads to (a file or a directory), not its target. `List` gives a link its final target's length; a link that leads to no file (dangling, or a loop) is a file to `GetEntryKind` and a file of length 0 to `List`. `VerifyCase` makes every path segment match the on-disk name exactly, also on case-insensitive file systems (Windows, default macOS), so a game that loads `Hero.png` as `hero.png` fails on the developer's Windows machine instead of only on Linux: on a mismatch `GetEntryKind` answers `None` and every other operation fails with `NotFound` naming the on-disk spelling. A segment spelled exactly as listed passes even when a case-sensitive file system also lists other spellings; with no exact spelling, the error names the first of the others in ordinal order. A name the listing doesn't have in any spelling, and a parent directory the OS reports missing, are left to the operation (so writes and creates spell new names as asked, and a removed root keeps its rules); on Windows such a name can still reach an existing entry unchecked (an 8.3 short name, or a letter NTFS folds and an ordinal case-insensitive comparison doesn't). A parent directory the OS refuses to list fails the operation with `Unavailable` and the OS code, even when the OS would open the name inside it. It costs a directory listing per path segment per call, which suits M1's load-time I/O; the asset database (M2) revisits it. `WriteAllBytes` writes a temporary sibling, flushes it to disk, then renames it over the target, so a crash never leaves a half-written save; if the write fails, the temporary file is deleted and the target keeps its old contents. Decisions (maintainer, 2026-11-27): the temporary name is `.<16 random lowercase hex digits>.betmp`, the same length for every target, because a name built from the target's (`<name>.<random>.tmp`) is too long for a 255-character name on Windows and for 255 bytes on Linux; `List` doesn't hide temporary files of writes in progress or left by a crash, since hiding the pattern would hide a real file of that name too; on Windows a file that a stream has open, an `OpenRead` stream included, can't be replaced (the rename fails with access denied even when the reader shares delete access), which is an OS limit reported as `Unavailable` with the OS code and not retried. When an OS call fails, the error keeps the exception's `HResult` as `NativeCode`: a missing entry, a file where a directory is expected or the reverse, and a removed root are `NotFound`, access denied is `Unavailable`, and anything else is `Io`; no operation creates a removed root again, unless the root is removed during the call, between the check that it exists and the creation of a directory (a window the OS gives no way to close).
- **`InMemoryFileSystem(bool isReadOnly = false)`**: a dictionary of byte arrays, for tests and generated content. `WriteAllBytes` copies the bytes; `OpenRead` returns a read-only `MemoryStream` over a copy. Tests seed it by writing, then may make it read-only with `Freeze()`.

Threading and allocation:

- `VirtualFileSystem` is thread-safe: asset I/O threads read while the main thread mounts ([Architecture 3.2](../03-architecture.md#threading-model)). Mounts are an immutable array replaced under a lock; operations read it lock-free. `InMemoryFileSystem` is thread-safe (a lock). `DirectoryFileSystem` is thread-safe as far as the OS is: concurrent writers of one path race, and the last rename wins. Every `IFileSystem` implementation must be thread-safe, because `VirtualFileSystem` calls it from any thread.
- `VirtualFileSystem` doesn't own what it mounts: `IFileSystem` isn't disposable, `Unmount` only removes the mount, and whoever created a file system keeps any resources it holds.
- File I/O is not a hot path, and it allocates: results, byte arrays, streams, entry lists, error messages and `VerifyCase` listings. Nothing here runs in a steady-state frame. Asynchronous reads arrive with the asset database (M2), behind the same paths.

## 6. Paths

- **`BaseDirectory`** is the absolute directory holding the application, from `SDL_GetBasePath` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9742`; BRUTAL's marshaller copies SDL's string and doesn't free it, which is right because SDL owns it, `Brutal.Sdl/CustomStringMarshaller.cs:91-97`). It is read once at creation; if SDL fails, creation fails with `ErrorKind.Native`. `res://` maps here by default.
- **`GetUserDataDirectory()`** is `SDL_GetPrefPath(Organization, Application)` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:9757`; it returns a `byte*` that is copied and then freed with `SDL_free`, `:41`). It is resolved on first call, not at creation, because SDL creates the directory: a test or tool that never asks never creates a folder in the user's profile. Later calls return the cached value. Failure is `ErrorKind.Io` with SDL's message. `PlatformOptions.UserDataDirectory` (absolute) replaces it, so tests pass a temporary directory. `Organization` and `Application` become folder names, so each must match `[A-Za-z0-9 ._-]{1,64}`, otherwise `ArgumentException`.
- **The rotating file log sink bypasses the VFS** (Decision (maintainer, 2026-11-25)): logging must work before the VFS exists and while crashing. The host passes it an absolute directory: `Path.Join(platform.GetUserDataDirectory().Value, "logs")`, or a directory of its own when that fails.
- Both strings are OS paths for `System.IO` and native code, never `VfsPath`s.

## 7. Clock

The clock is the BCL's `TimeProvider`, which the engine already uses for log timestamps (`LoggerOptions.TimeProvider`, [logging](logging.md#key-types)):

- `IPlatform.Clock` is `PlatformOptions.Clock`, defaulting to `TimeProvider.System`. Frame timing uses `GetTimestamp()` and `TimestampFrequency` (or `GetElapsedTime`): monotonic, high-resolution (`TimeProvider.System` reads `Stopwatch.GetTimestamp()`), and allocation-free.
- Tests inject a hand-written `TimeProvider` subclass that returns scripted timestamps ([Testing strategy](../05-testing-strategy.md#test-conventions): time is injected). No new dependency is needed.
- **No platform clock type and no SDL clock.** `SDL_GetPerformanceCounter`/`Frequency` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:14232`, `:14242`) would read the same kind of counter through a native call per read, and a second interface would duplicate `TimeProvider`. Event timestamps use the same clock ([section 2](#the-event-struct)), so one time base serves the loop, input and logs. (This drops the SDL clock first planned for P5.)

## 8. Message boxes and fatal errors

```csharp
public sealed record MessageBoxRequest(MessageBoxKind Kind, string Title, string Message)
{
    public IWindow? Parent { get; init; }
}
public enum MessageBoxKind { Information = 0, Warning, Error }
```

- `IPlatform.ShowMessageBox(request)` shows a modal OS box with an OK button (`SDL_ShowSimpleMessageBox`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:12235`; flags from `SdlMessageBoxFlags`) and blocks until it is dismissed. Main thread only. A refusal is a `Result` (`ErrorKind.Native`). On a headless platform it returns `ErrorKind.Unavailable` at once without calling SDL, so CI never blocks on a dialog.
- **Crash reports** ([Architecture 3.5](../03-architecture.md#35-error-handling)) run after the host boundary has caught the exception, on the main thread. If the platform still exists, Runtime calls `ShowMessageBox` with `MessageBoxKind.Error`. If it doesn't (it failed to start, or was already disposed), Runtime calls `SdlPlatform.TryShowFatalError(string title, string message)`, a stateless static that needs no `SdlPlatform` instance and returns false if no box could be shown: a null title or message (SDL isn't called), an SDL failure, or an SDL library that can't be loaded (it catches `DllNotFoundException`, `EntryPointNotFoundException`, `BadImageFormatException` and `TypeInitializationException` only, so running out of memory while converting the text still propagates). Runtime skips both when running headless or under CI. P5 verifies on Windows and Linux that `SDL_ShowSimpleMessageBox` works without `SDL_Init`, which `TryShowFatalError` relies on; on macOS that is unverified (no macOS CI, [ADR-0015](../adr/0015-tested-platforms-windows-linux.md)). Both must be shown only after the crash report is on disk.
- Message boxes allocate (marshalling), which is fine on these paths.

## 9. Threading

| API | Threads |
|-----|---------|
| `IPlatform`: creation, `Dispose`, `CreateWindow`, `PumpEvents`, `Events`, `WaitForEvents`, displays, clipboard, cursors, message boxes, `GetUserDataDirectory` | main thread only |
| `IPlatform.BackendName`, `VideoDriver`, `Headless`, `Clock`, `BaseDirectory` | any thread (immutable) |
| Every `IWindow` member, `IVulkanSurfaceSource.CreateVulkanSurface` | main thread only |
| `IVulkanSurfaceSource` extension getters | any thread |
| `PlatformEventBatch` | the pumping thread, until the next pump |
| `PlatformEventBuffer` | not thread-safe: owned by one backend, used on the pumping thread |
| `VfsPath`, `VirtualFileSystem`, `InMemoryFileSystem`, `DirectoryFileSystem` | thread-safe |
| Any `IFileSystem` implementation | must be thread-safe |

- **The main thread is the thread that created the platform.** On macOS it must also be the process's main thread when the `cocoa` driver is used: SDL requires it ([Architecture 3.2](../03-architecture.md#threading-model)). Cocoa's rule already applies to `SDL_Init`, so on macOS `SdlPlatform.Create` checks **before** it: it works out the driver SDL will use (the `SDL_VIDEO_DRIVER` environment variable if set, otherwise the driver it is about to request, otherwise `cocoa`) and, unless that is `dummy` or `offscreen`, calls `SDL_IsMainThread` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11978`). SDL documents that call as safe on any thread and, on Apple platforms, as reporting the thread that runs `main()`. If it returns false, `Create` fails with `ErrorKind.Unsupported` instead of letting Cocoa abort the process. P3 implements this rule as a pure decision function and unit-tests it on every OS; its native behaviour on macOS is unverified (no macOS CI, [ADR-0015](../adr/0015-tested-platforms-windows-linux.md)).
- **Misuse is detected on every call, in every build:** each main-thread member starts with a thread check that throws `WrongThreadException` naming the API. That is stricter than 3.2's "asserted in debug builds", because a wrong-thread SDL call in a release build is undefined behaviour rather than a clean failure, and the check is one integer comparison, which stays within the zero-allocation, no-measurable-cost budget. The runtime reuses a managed thread id once its thread has exited (CoreCLR hands the next thread an id from its recycle list, [`src/coreclr/vm/threads.h:4136-4140`](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/vm/threads.h#L4136-L4140), and NativeAOT recycles ids "when threads die", [`src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/ManagedThreadId.cs:6-7`](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/ManagedThreadId.cs#L6-L7), both at dotnet/runtime `v11.0.0`), so the check is only sound when the captured thread outlives the object it guards, as the main thread does (`src/BrutalEngine.Core/ThreadAffinity.cs:18-19`).
- **Shared types in Core.** Graphics and World need the same check, so it lands in `BrutalEngine.Core`, added by P1:

```csharp
namespace BrutalEngine.Core;

public sealed class WrongThreadException : InvalidOperationException
{
    public WrongThreadException(string apiName, int expectedThreadId, int actualThreadId);
    public WrongThreadException();                                          // the three standard constructors (CA1032)
    public WrongThreadException(string message);
    public WrongThreadException(string message, Exception innerException);
    public string ApiName { get; }
    public int ExpectedThreadId { get; }
    public int ActualThreadId { get; }
}

public readonly struct ThreadAffinity    // captures one thread; default(ThreadAffinity) is invalid and its checks throw InvalidOperationException
{
    public static ThreadAffinity CurrentThread();
    public int ThreadId { get; }
    public bool IsCurrentThread { get; }
    public void ThrowIfNotCurrentThread(string apiName);   // WrongThreadException; allocates only when throwing
}
```

The engine always throws through the first constructor (via `ThreadAffinity`), with the API's name and both managed thread ids. The standard three, as on `StaleHandleException` (`src/BrutalEngine.Core/StaleHandleException.cs:14-38`), leave `ApiName` empty and both ids 0.

- **Tests and SDL threads.** xUnit runs tests on worker threads, not the process's main thread. The design assumes SDL's video functions work from the thread that initialised them on Windows and Linux. On macOS, `cocoa` needs the process's main thread, so native-boundary tests use the `dummy` driver (and `offscreen` where they need Vulkan), which don't use Cocoa. **Assumptions to verify in P3** on the Windows and Linux runners, before anything builds on them: SDL initialises and runs `dummy` (and `offscreen`, in `vulkan-smoke`) from a test worker thread. On macOS the assumption stays unverified while macOS is out of CI ([ADR-0015](../adr/0015-tested-platforms-windows-linux.md)). If it fails where it's tested, or on macOS once macOS CI returns, the choice between a main-thread test harness and macOS-only exclusions comes back to the maintainer.
- Because SDL is process-wide and the platform is one per process, every Platform.Sdl3 native test is in one non-parallel collection ([Testing strategy](../05-testing-strategy.md#test-conventions)), and each test creates and disposes its own platform. No fixture keeps a platform alive between tests, so the create/dispose and one-per-process tests can run.

## 10. Native status checks and the BRUTAL log bridge

**`SdlCheck`** (internal to Platform.Sdl3) is the single helper for SDL statuses ([Architecture 3.5](../03-architecture.md#35-error-handling)):

```csharp
internal static class SdlCheck
{
    public static Result Check(byte status, string call);              // SDL bool: 0 is failure
    public static Result<nint> NotNull(nint pointer, string call);     // pointer-returning calls
    public static EngineError Error(string call);                      // ErrorKind.Native, "<call> failed: <SDL_GetError text>"
}
```

- BRUTAL's raw layer returns SDL's bool as a `byte` (`Brutal.Sdl/Manual/Libraries/Sdl.Init.cs:9-10`), and its convenience wrappers throw `SdlException` on failure (`Sdl.Init.Initialize`, `Sdl.Video.CreateWindow` at `Brutal.Sdl/Generated/Libraries/Sdl.Video.gen.cs:647-652`, `Sdl.Vulkan.CreateSurface`). Engine code calls the raw `Sdl.PInvoke` functions and checks every status through `SdlCheck`, so expected failures become `Result`s and the message carries `SDL_GetError` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:2134`). `BE1001` sees only `Result` and `VkResult`, so an unchecked `byte` status is a review item in P3-P6.
- The error text is read only on failure, so successful calls allocate nothing. SDL keeps the error per thread, and all calls are on the main thread.
- Teardown (`SDL_DestroyWindow` `:6834`, `SDL_QuitSubSystem` `:11948`, `SDL_ResetHint` `:11829`, `SDL_Quit` `:11968`) returns nothing to check, except that `SDL_ResetHint` returns false for a hint SDL doesn't have (the environment variable of the same name refused it), which is logged at `Debug`. Stopping the platform, or a failed start, stops only SDL's video subsystem: `SDL_QuitSubSystem(SDL_INIT_VIDEO)` releases the reference its `SDL_Init` took (none after a failed `SDL_Init`), each hint the platform set is reset (the gamepads' background hint only while it still has the platform's value), and `SDL_Quit` runs only when `SDL_WasInit(0)` (`:11958`) reports no subsystem still running, so a subsystem another module started (an audio backend's) keeps running.

**The log bridge (P6).** BRUTAL's modules log through its process-global `LogSystem` (`Brutal.Logging/LogSystem.cs:21-39`; SDL's category is created at `Brutal.Sdl/Sdl.cs:151`, Vulkan's at `Brutal.Vulkan/Manual/Partials/Vulkan.cs:5`) and those messages are dropped unless `LogSystem.Initialize` runs. Platform.Sdl3 is the first backend to start, so it installs the bridge: an `ILoggerProvider` that forwards every BRUTAL category into the engine `Logger` given in `PlatformOptions.Logger`, under categories `Brutal.Sdl`, `Brutal.Vulkan` and so on. Rules:

- One per process, because `LogSystem` is global: the platform installs it at creation and disables it at `Dispose` (`LogSystem.IsEnabled = false`). Graphics.Vulkan doesn't install a second one.
- Installed once per process: `LogSystem.Initialize` creates a new logger factory on every call and none can be disposed from outside (`Factory` is internal), so the first platform created with a logger runs it once, with one provider and `Debug` as the minimum level, and each later platform with a logger re-points that provider at its own logger and sets `LogSystem.IsEnabled` again. A process that creates many platforms (the test suite) therefore keeps one factory. Only a successful `Create` attaches it; a platform created without a logger neither installs it nor touches `LogSystem` at `Dispose`. `Dispose` also unbinds the provider, so no engine logger is held while no platform is live.
- Each BRUTAL category forwards to the engine category `Brutal.<name>` (characters the engine doesn't allow in a category name become `_`, and the name is cut to 64 characters), with levels mapped one to one. A message that BRUTAL logs with an exception gets the exception's text on a new line. A category the engine logger can't create (it's full or disposed) forwards nothing instead of throwing into BRUTAL.
- BRUTAL's `Trace` level stays off: every SDL wrapper logs a trace per call (for example `Brutal.Sdl/Manual/Libraries/Sdl.Vulkan.cs:15`), and enabled BRUTAL messages are materialised as strings, so enabling it would allocate on every native call in the frame loop. BRUTAL checks `IsEnabled` before formatting (`Brutal.Logging/LogCategory.cs:94-95`), so a disabled level costs nothing.
- Forwarded messages allocate (BRUTAL's own formatting). They are warnings and errors, not steady-state frame traffic.

## 11. What Platform.Sdl3 exposes

The backend may expose SDL types, but its public surface is a factory and options, nothing else. The backend-neutral options live in Platform:

```csharp
namespace BrutalEngine.Platform;

public sealed record PlatformOptions
{
    public required string Organization { get; init; }     // [A-Za-z0-9 ._-]{1,64}
    public required string Application { get; init; }      // same rule
    public HeadlessMode Headless { get; init; }            // default None
    public int EventCapacity { get; init; } = 1024;        // 64..65536
    public int TextCapacityBytes { get; init; } = 8192;    // 2048..1048576 (at least twice TextReserveBytes)
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    public string? UserDataDirectory { get; init; }        // absolute; replaces SDL_GetPrefPath
    public Logger? Logger { get; init; }                   // category "Platform"; also receives BRUTAL's logs
}
```

```csharp
namespace BrutalEngine.Platform.Sdl3;

public sealed class SdlPlatform : IPlatform
{
    public static Result<SdlPlatform> Create(PlatformOptions options, SdlPlatformOptions? sdlOptions = null);
    public static bool TryShowFatalError(string title, string message);
    // plus the IPlatform members
}

public sealed record SdlPlatformOptions
{
    public string? VulkanLibraryPath { get; init; }        // absolute; sets SDL_HINT_VULKAN_LIBRARY before SDL_Init
}
```

- `Create` checks the macOS main-thread rule ([section 9](#9-threading)), sets the hints, calls `SDL_Init(SDL_INIT_VIDEO)` (`Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:11928`) and reads the driver. Expected failures are `Result`s: no display or video driver, the requested headless mode unavailable, the main-thread rule broken on macOS (all `Unsupported` or `Native`). Misuse throws: invalid options, a second live instance.
- `VulkanLibraryPath` points SDL at the Vulkan loader that BRUTAL already uses, so both load one library: the bundled macOS loader, or an explicit `--vulkan-loader`. The constant is `Sdl.Constants.HintVulkanLibrary` (`Brutal.Sdl/Generated/Sdl.Constants.gen.cs:350`), as in `samples/HelloWindow/BundledVulkan.cs:123-147` at `2cf5dfc`. Choosing and preloading the loader is Graphics.Vulkan's job; the host passes the path it chose. If the user forced the hint through the environment, the refused hint is logged, not an error (as for the video driver).
- No other public type: the window, surface source, event translation, cursors and `SdlCheck` are internal. Nothing exposes an SDL type, so the backend's public surface needs no binding types at all.

## Failure modes

| Failure | Result |
|---------|--------|
| SDL can't start video, no display, required headless driver unavailable, macOS off the main thread | `SdlPlatform.Create` fails: `Unsupported` or `Native` with SDL's message |
| Window creation refused by the OS or driver | `CreateWindow` fails: `Native` |
| A display that no longer exists; a fullscreen mode SDL no longer lists | `CreateWindow`, `GetFullscreenModes` or `SetExclusiveFullscreen` fails: `NotFound` |
| Vulkan surface requested on `NoSurface`, or on `Offscreen` without `VK_EXT_headless_surface` | `CreateWindow` fails: `Unsupported` ([section 3](#3-headless-mode)) |
| `SDL_Vulkan_CreateSurface` fails | `CreateVulkanSurface` fails: `Native` |
| A setter, clipboard, cursor or message box refused | that call's `Result` fails: `Native` (`Unavailable` for message boxes when headless) |
| User data directory can't be created | `GetUserDataDirectory` fails: `Io` |
| More events than the buffer holds | deferred to the next pump and counted; nothing lost ([section 2](#one-buffer-per-pump)) |
| One text event longer than the free text space | cut at a code-point boundary, counted in `TruncatedTextCount` |
| VFS errors | `Result`s with `NotFound`, `Unsupported`, `Unavailable`, `Io` ([section 5](#mounts-and-operations)) |
| Wrong thread | `WrongThreadException` |
| Use after `Dispose`, invalid arguments, second platform, reading the wrong event payload | `ObjectDisposedException`, `ArgumentException`, `InvalidOperationException` |

## Consistency with Architecture 3.7

The design follows 3.7 except for the points below. None of them touches an ADR.

| 3.7 says | This note | Why |
|----------|-----------|-----|
| Events in "a value-type ring buffer" | A fixed per-pump buffer of value-type events, cleared each pump; overflow is deferred in SDL's queue | Every consumer reads the frame's events in the same frame on the main thread, so nothing needs a ring's history; deferring loses nothing, where a ring overwrites |
| Text input with IME composition; touch and pen; drag-and-drop files | Committed text only; the rest isn't translated in M1 | Out of M1's scope by this issue. Drops need a variable-length payload buffer like text's; composition UI belongs with the UI core's text fields (M3, [ADR-0024](../adr/0024-ui-core.md)) |
| Power and suspend events | Not in M1 | No M1 consumer; SDL's background events are mobile-only |
| Vsync mode | In Graphics (the swapchain's present mode) | Presentation is the render interface's (`docs/design/graphics.md`, #54) |
| Thread checks "asserted in debug builds" (3.2) | Checked in every build | [Section 9](#9-threading) |

## 12. Testing

- **Platform (pure, Windows and Linux CI, `tests/BrutalEngine.Platform.Tests`):** every rule above as unit tests: options validation, `PlatformEvent` payload views (including the wrong-view exception), `Keycode`, `PlatformEventBuffer` (capacity, `HasRoom` and the text reserve, deferral, truncation on code-point boundaries for 2-, 3- and 4-byte sequences, `Clear`), `VfsPath` grammar and every rejection, `VirtualFileSystem` routing and error kinds, `InMemoryFileSystem`, and `DirectoryFileSystem` on temporary directories (atomic replace, read-only mounts, `VerifyCase` on Windows and Linux, which covers both case-insensitive and case-sensitive file systems).
- **Property tests (CsCheck):** `VfsPath` normalisation is idempotent; a parsed path never contains `..`, `\`, `//` or a trailing `/`, and round-trips through `ToString`; with generated segments of 1- to 4-byte UTF-8 characters, a segment of allowed characters parses if and only if it is at most 255 UTF-8 bytes (and the path at most 1,024); random strings either fail to parse or yield a path that a `DirectoryFileSystem` resolves strictly inside its root; random buffer fills against a reference model keep every event, in order, across deferral.
- **Allocation tests:** filling and reading 1,000 batches of every event kind (pure, in Platform.Tests), and in Platform.Sdl3 1,000 `PumpEvents` calls over events pushed with `SDL_PushEvent` plus every `IWindow` getter, allocate 0 managed bytes. Also run under Windows dynamic coverage, as CI does.
- **Native boundary (Platform.Sdl3, Windows and Linux, `build-test` job):** with the `dummy` driver and `WindowSurface.None`: create and dispose, the one-per-process rule, the driver derivation from `SDL_VIDEO_DRIVER` (set in the native environment with `SDL_SetEnvironmentVariable` on `SDL_GetEnvironment()`, `Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs:188` and `:141`, because .NET's `Environment.SetEnvironmentVariable` doesn't reach native code on Linux and macOS, `samples/HelloWindow/BundledVulkan.cs:175-176` at `2cf5dfc`; or in a child process), window creation and sizes, setters' results, the startup size event, the `NoSurface`+Vulkan failure, clipboard round-trip, displays. Event translation is table-driven over synthetic `SdlEvent` values (pure), plus an `SDL_PushEvent` round trip. Gamepad events come from SDL's virtual gamepads, through the whole platform. Thread checks are tested from a second thread.
- **Vulkan surfaces** need a Vulkan driver, so they run in the `vulkan-smoke` job (or the conformance project that `docs/design/graphics.md`, #54, defines): `offscreen` surfaces on Linux, windowed on the Windows runner, and the `Offscreen`+Vulkan `Unsupported` failure on Windows. Locally they run on the RTX 2070 SUPER. macOS surfaces are unverified (no CI).
- **Manual (reference machine, release QA checklist, [Testing strategy](../05-testing-strategy.md#test-layers)):** DPI change while running (moving a window between displays with different scales, changing Windows' scale setting), multi-monitor fullscreen modes, IME text commits, minimise and restore. These can't run on CI runners (one virtual display, fixed DPI). No release QA checklist exists yet, so they stay unverified. M1's hand checks of this layer were the display scales in [section 1](#1-platform-windows-and-sizes) (#97, #467) and `TryShowFatal`'s message box under Windows (#416).

## 13. Issue split

Adjusted from the planned Platform issues P1-P6: events become their own issue, and the clock needs no SDL code.

| Id | Scope | Blocked by |
|----|-------|-----------|
| P1 | Create `src/BrutalEngine.Platform` + tests: `IPlatform`, `IWindow`, `WindowOptions`, sizes, ids, states, modes, `DisplayInfo`/`DisplayMode`, `SystemCursor`, `MessageBoxRequest`, `HeadlessMode`, `PlatformOptions`, `IVulkanSurfaceSource`; in Core, `WrongThreadException` and `ThreadAffinity`; the `Graphics → Platform` edge in `EngineLayers` and [architecture tests](architecture-tests.md#the-layer-map); the Architecture.Tests reference | this note |
| P1b | Events: `PlatformEvent` and payloads, `PlatformEventKind`, `Scancode`, `Keycode`, `KeyModifiers`, mouse types, `PlatformEventBuffer`, `PlatformEventBatch`; allocation and property tests | P1 |
| P2 | The VFS: `VfsPath`, `VirtualFileSystem`, `IFileSystem`, `DirectoryFileSystem`, `InMemoryFileSystem`; property tests | P1b (same project) |
| P3 | Create `src/BrutalEngine.Platform.Sdl3`: `SdlPlatform.Create`, `SdlCheck`, hints, the driver and headless rules, the macOS main-thread check, windows (create, sizes, setters, fullscreen), `IVulkanSurfaceSource`, `VulkanLibraryPath`; `dummy`-driver tests on Windows and Linux; surface tests in `vulkan-smoke`; verify the worker-thread assumption first | P1, [ADR-0011](../adr/0011-brutal-objectpool-dependency.md) |
| P4 | SDL event translation into `PlatformEventBuffer`, deferral, `WaitForEvents`, snapshot updates from events | P3, P1b |
| P5 | Base and user paths, displays and fullscreen modes, clipboard, cursors, message boxes and `TryShowFatalError` | P4 (same project) |
| P6 | The BRUTAL log bridge | P5 (same project) |

P1, P1b and P2 share `PublicAPI.Unshipped.txt` and run in sequence; P3 can start once P1 merges, alongside P1b and P2, because it's a different project (P4 waits for P1b).

## Levels of control

What each level of control offers for the platform layer ([ADR-0019](../adr/0019-levels-of-control.md); docs/08 rule 2, `docs/08-workflow.md:11`), as the code on `main` offers it. Anything later is named with its milestone.

- **Use.** The Runtime creates the platform at start-up from the options it builds (`src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:111`), by default SDL 3's (`src/BrutalEngine.Runtime/GameHost.cs:266`), and opens the main window unless the run has no graphics (`src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:54`). Game code reaches both as `EngineContext.Platform` and `EngineContext.Window` (`src/BrutalEngine.Runtime/EngineContext.cs:123`, `:134`). The host mounts the game's content read-only at `res://` and the per-user directory at `user://` (`src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:148`, `:167`), both reached through `EngineContext.Files` (`src/BrutalEngine.Runtime/EngineContext.cs:189`; [section 5](#5-virtual-file-system)).
- **Configure.**
  - **Through the host:** `EngineOptions` names the organisation and the application, which name the user data directory, and sets the headless mode and the user data and content directories (`src/BrutalEngine.Runtime/EngineOptions.cs:42`, `:48`, `:67`, `:80`, `:86`), and the main window's `WindowOptions` (`:92`). The host passes the first four to the platform (`src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:113-116`) and titles the window after the application when the title is left at its default (`src/BrutalEngine.Runtime/Internal/HostRun.Graphics.cs:51`). The player overrides some of them: the engine config file's `window.size` and `window.mode` keys (`src/BrutalEngine.Runtime/Internal/Config/ConfigKeys.cs:18`, `:21`) and the `--headless`, `--no-graphics`, `--size` and `--user-data` options (`src/BrutalEngine.Runtime/Internal/CommandLine/EngineCommandLine.cs:142`, `:143`, `:145`, `:150`).
  - **On the platform itself:** `PlatformOptions` (`src/BrutalEngine.Platform/PlatformOptions.cs:25`) also holds the event and text buffer capacities, the clock and the logger for the BRUTAL log bridge (`:59`, `:68`, `:78`, `:98`); the host sets the logger and leaves the rest at their defaults (`src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:117`). `WindowOptions` per window (`src/BrutalEngine.Platform/WindowOptions.cs:23`): the title, content size, mode, resizability, pixel density, surface and display (`:28-80`; [section 1](#1-platform-windows-and-sizes)).
- **Extend.**
  - **File systems:** any `IFileSystem` (`src/BrutalEngine.Platform/Vfs/IFileSystem.cs:54`), thread-safe as [section 9](#9-threading) requires, mounted at a scheme of its own with `VirtualFileSystem.Mount` (`src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs:65`; section 5). A game mounts on the run's `EngineContext.Files`; `res` and `user` are the host's, and a second mount at a taken scheme throws (`src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs:81`). The engine's own file systems are `DirectoryFileSystem` and `InMemoryFileSystem` (`src/BrutalEngine.Platform/Vfs/DirectoryFileSystem.cs:89`, `src/BrutalEngine.Platform/Vfs/InMemoryFileSystem.cs:44`).
  - **More windows:** `IPlatform.CreateWindow` (`src/BrutalEngine.Platform/IPlatform.cs:128`) opens any number. `Window*` events name their window; key, text and mouse events name the focused window when SDL reports one, and the default `WindowId` otherwise; `QuitRequested`, the `Display*` and the `Gamepad*` events carry the default `WindowId` (`src/BrutalEngine.Platform/PlatformEventHeader.cs:7-9`; [section 2, The event struct](#the-event-struct)). The host draws only to its main window (`src/BrutalEngine.Runtime/Internal/HostRun.Graphics.cs:118`), so a second window's swapchain and drawing are the game's own ([graphics note, section 3](graphics.md#3-swapchains)).
  - Nothing else in the platform is extended piecemeal: `IPlatform` and `IWindow` are replaced whole (below).
- **Replace.**
  - **Another platform:** `HostBackends.CreatePlatform` (`src/BrutalEngine.Runtime/HostBackends.cs:28`) gives the host any `IPlatform` (`src/BrutalEngine.Platform/IPlatform.cs:44`). The host calls it once with the options it built, and owns and disposes what it returns. A custom platform gets no Vulkan loader path (`src/BrutalEngine.Runtime/GameHost.cs:233`), and no SDL fatal-error box unless `HostBackends.ShowFatalError` supplies one (`src/BrutalEngine.Runtime/HostBackends.cs:41`). The runtime tests hand the host their platforms this way (`tests/BrutalEngine.Runtime.Tests/Rendering/GraphicsHarness.cs:53`).
  - **The platform without the host:** `SdlPlatform.Create` (`src/BrutalEngine.Platform.Sdl3/SdlPlatform.cs:141`) takes the same `PlatformOptions`. The caller pumps events and disposes the platform after its windows and any graphics device ([the platform root](#the-platform-root)).

## Editor needs

What the editor needs from the platform layer ([ADR-0020](../adr/0020-editor-before-1-0.md); docs/08 rule 2), and what `main` offers for each:

- **Several windows, one platform.** One `IPlatform` opens any number of windows, one pump returns every window's events, and every window member runs on the main thread (`src/BrutalEngine.Platform/IPlatform.cs:128`, `:151`; section 9). SDL allows one live platform per process: a second `SdlPlatform.Create` throws (`src/BrutalEngine.Platform.Sdl3/SdlPlatform.cs:139`), and `GameHost` refuses a second run with the default platform while one is live (`src/BrutalEngine.Runtime/GameHost.cs:240`). So the editor owns the one platform, and a play run in its process uses the editor's platform and a window or view the editor gives it: M3's hostable engine, with a caller-owned window ([roadmap, M3](../09-roadmap.md#m3-editor-foundations-04)).
- **A file-system mount per project.** A run's `res://` is `EngineOptions.ContentDirectory` (`src/BrutalEngine.Runtime/EngineOptions.cs:86`, `src/BrutalEngine.Runtime/Internal/HostRun.Steps.cs:147`), so a run can point it at a project folder. The editor's own `VirtualFileSystem` can mount each open project at a scheme of its own and unmount it (`src/BrutalEngine.Platform/Vfs/VirtualFileSystem.cs:65`, `:98`) while I/O threads read (section 5). `DirectoryFileSystem` checks each segment's letter case on every OS by default (`src/BrutalEngine.Platform/Vfs/DirectoryFileSystemOptions.cs:40`), so a path spelled with the wrong case fails in the editor on Windows as it does on Linux.
- **Headless runs for tools.** `HeadlessMode.NoSurface` runs with invisible windows and no graphics surface, and `Offscreen` with invisible windows ([section 3](#3-headless-mode)); the host takes either from `EngineOptions.Headless` or from `--no-graphics` and `--headless` (`src/BrutalEngine.Runtime/Internal/CommandLine/EngineCommandLine.cs:156-157`). A headless or CI run never shows a fatal-error box (`src/BrutalEngine.Runtime/Internal/FatalErrorReporter.cs:163`), so a build or test tool never blocks on one.
- **Message boxes.** `ShowMessageBox` (`src/BrutalEngine.Platform/IPlatform.cs:256`) shows a modal OS box with an OK button and blocks the main thread until it is dismissed ([section 8](#8-message-boxes-and-fatal-errors)); `MessageBoxRequest.Parent` puts it over an editor window (`src/BrutalEngine.Platform/MessageBoxRequest.cs:28`). That fits fatal errors. Questions with a choice (save before closing, overwrite a file) have no platform call: the editor draws them with its UI core ([ADR-0024](../adr/0024-ui-core.md)).
- **Clipboard, cursors and displays.** `GetClipboardText`, `SetClipboardText`, `SetCursor` and `Displays` (`src/BrutalEngine.Platform/IPlatform.cs:211`, `:220`, `:232`, `:191`) are main-thread calls; the debug overlay already uses the clipboard and cursor calls for its widgets ([debug overlay note, Clipboard and cursors](debug-overlay.md#clipboard-and-cursors)).
- **Game-code reload** ([ADR-0021](../adr/0021-reload-game-code.md)). The platform holds no game type: its events are values in buffers it owns ([section 2](#2-event-model)). A game's own `IFileSystem` mounted on a `VirtualFileSystem` the editor keeps would hold the game's load context until it is unmounted; mounts on a run's `EngineContext.Files` go with the run, which creates its own (`src/BrutalEngine.Runtime/Internal/HostRun.cs:56`).
