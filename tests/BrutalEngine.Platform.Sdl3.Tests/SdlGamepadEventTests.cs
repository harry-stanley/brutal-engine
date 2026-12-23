using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.SdlApi;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

// SDL's virtual gamepads through the whole platform. The rows look only at their own pads' events: a real controller may
// be plugged into the machine.
[Collection(SdlNativeTests.Name)]
public sealed unsafe class SdlGamepadEventTests
{
    private const string VideoDriverVariable = "SDL_VIDEO_DRIVER";
    private const string BackgroundEventsVariable = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";

    // Far above the ids SDL gives real devices, so opening it fails.
    private const uint NoDevice = 4_000_000_000;

    [Fact]
    public void VirtualPad_SendsItsEventsInOrder()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);

        Assert.Equal(["GamepadAdded"], Pump(platform, pad.Id));
        Assert.Equal(["Pad"], Names(platform, pad.Id));

        pad.SetButton(GamepadButton.South, true);
        Assert.Equal(["GamepadButtonDown South"], Pump(platform, pad.Id));

        // The first change of an axis makes SDL send every axis; after that, only the one that changed.
        pad.SetAxis(GamepadAxis.LeftTrigger, 32767);
        Assert.Contains("GamepadAxisMotion LeftTrigger 1", Pump(platform, pad.Id));
        pad.SetAxis(GamepadAxis.LeftTrigger, -32768);
        Assert.Equal(["GamepadAxisMotion LeftTrigger 0"], Pump(platform, pad.Id));

        // SDL queues the remap at once, and the button when it next reads the pad.
        Assert.NotEqual(0, Sdl.PInvoke.SetGamepadMapping(pad.Id, "0,Remapped pad,a:b0,b:b1,"));
        pad.SetButton(GamepadButton.East, true);
        Assert.Equal(["GamepadRemapped", "GamepadButtonDown East"], Pump(platform, pad.Id));
        Assert.Equal(["Remapped pad"], Names(platform, pad.Id));

        // SDL releases what is held on a pad that is unplugged, and then removes it.
        pad.Dispose();
        Assert.Equal(["GamepadButtonUp South", "GamepadButtonUp East", "GamepadRemoved"], Pump(platform, pad.Id));
        Assert.Empty(Names(platform, pad.Id));
        Assert.Empty(Pump(platform, pad.Id));
    }

    // SDL reports both as added, and neither can be opened: a pad that is unplugged again before the pump, and an id no
    // device has.
    [Fact]
    public void UnusablePad_IsSilent()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        _ = platform.PumpEvents();
        using var unplugged = VirtualGamepad.Attach("Pad", 0x0001);
        unplugged.Dispose();
        Assert.True(IsQueued(SdlEventType.GamepadAdded) && IsQueued(SdlEventType.GamepadRemoved));
        Push(SdlEventType.GamepadAdded, NoDevice);

        Assert.Empty(Pump(platform, unplugged.Id, NoDevice));
        Assert.Empty(Names(platform, unplugged.Id, NoDevice));

        Push(SdlEventType.GamepadRemapped, NoDevice);
        Push(SdlEventType.GamepadRemoved, NoDevice);
        Assert.Empty(Pump(platform, unplugged.Id, NoDevice));
    }

    [Fact]
    public void AddedTwice_IsOneEvent()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);

        Push(SdlEventType.GamepadAdded, pad.Id);
        Assert.Equal(["GamepadAdded"], Pump(platform, pad.Id));

        Push(SdlEventType.GamepadAdded, pad.Id);
        Assert.Empty(Pump(platform, pad.Id));
        _ = Assert.Single(Names(platform, pad.Id));
    }

    // By default SDL drops a pad's events while the game has a window and none has the focus, as here
    // once the only one is hidden.
    [Fact]
    public void WindowWithoutFocus_EventsStillArrive()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using SdlPlatform platform = Create();
        using IWindow window = platform.CreateWindow(new() { Title = "Platform.Sdl3.Tests", ContentSize = new(320, 200), Surface = WindowSurface.None }).Value;
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);
        _ = platform.PumpEvents();
        Assert.NotEqual(0, Sdl.PInvoke.HideWindow(Sdl.PInvoke.GetWindowFromID(window.Id.Value)));
        Assert.True(Sdl.PInvoke.GetKeyboardFocus().IsNull());

        pad.SetButton(GamepadButton.South, true);

        Assert.Equal(["GamepadButtonDown South"], Pump(platform, pad.Id));
    }

    [Fact]
    public void Pumping_DoesNotAllocate()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);

        // The first pump opens the pad, which allocates. The warm-up also takes the events SDL sends for every axis at first.
        _ = platform.PumpEvents();
        _ = PressAndMove(platform, pad, 10);

        long before = GC.GetAllocatedBytesForCurrentThread();
        int events = PressAndMove(platform, pad, 1000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(2000, events);
    }

    // Each round changes one button and one axis and pumps; returns how many of the pad's events arrived.
    private static int PressAndMove(SdlPlatform platform, VirtualGamepad pad, int rounds)
    {
        int events = 0;
        for (int i = 0; i < rounds; i++)
        {
            bool even = i % 2 == 0;
            pad.SetButton(GamepadButton.South, even);
            pad.SetAxis(GamepadAxis.LeftX, even ? (short)20000 : (short)-20000);
            foreach (ref readonly PlatformEvent platformEvent in platform.PumpEvents().Events)
            {
                events += PadOf(platformEvent) == pad.Id ? 1 : 0;
            }
        }

        return events;
    }

    // Pumps once and describes the events of the given pads, in order.
    private static string[] Pump(SdlPlatform platform, params uint[] ids)
    {
        List<string> events = [];
        foreach (ref readonly PlatformEvent platformEvent in platform.PumpEvents().Events)
        {
            if (!ids.Contains(PadOf(platformEvent)))
            {
                continue;
            }

            Assert.Equal(default, platformEvent.Window);
            events.Add(platformEvent.Kind switch
            {
                PlatformEventKind.GamepadButtonDown or PlatformEventKind.GamepadButtonUp => $"{platformEvent.Kind} {platformEvent.GamepadButton.Button}",
                PlatformEventKind.GamepadAxisMotion => FormattableString.Invariant($"{platformEvent.Kind} {platformEvent.GamepadAxis.Axis} {platformEvent.GamepadAxis.Value}"),
                _ => platformEvent.Kind.ToString(),
            });
        }

        return [.. events];
    }

    // The gamepad an event names; 0, which no gamepad has, for every other event.
    private static uint PadOf(in PlatformEvent platformEvent) => platformEvent.Kind switch
    {
        PlatformEventKind.GamepadAdded or PlatformEventKind.GamepadRemoved or PlatformEventKind.GamepadRemapped => platformEvent.GamepadDevice.Gamepad.Value,
        PlatformEventKind.GamepadButtonDown or PlatformEventKind.GamepadButtonUp => platformEvent.GamepadButton.Gamepad.Value,
        PlatformEventKind.GamepadAxisMotion => platformEvent.GamepadAxis.Gamepad.Value,
        _ => 0,
    };

    private static string[] Names(SdlPlatform platform, params uint[] ids) =>
        [.. platform.Gamepads.Where(info => ids.Contains(info.Id.Value)).Select(info => info.Name)];

    private static bool IsQueued(SdlEventType type) => Sdl.PInvoke.HasEvents((uint)type, (uint)type) != 0;

    private static void Push(SdlEventType type, uint id)
    {
        SdlEvent sdlEvent = new() { gdevice = new SdlGamepadDeviceEvent { type = type, which = id } };

        // Sound: sdlEvent is a local of this frame; SDL copies the event into its queue.
        Assert.True(Sdl.PInvoke.PushEvent(&sdlEvent) != 0, Sdl.PInvoke.GetError());
    }

    private static SdlPlatform Create() =>
        SdlPlatform.Create(new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = HeadlessMode.NoSurface }).Value;
}
