using System;
using System.Numerics;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class InputServiceTests
{
    private static readonly TimeSpan _delta = TimeSpan.FromMilliseconds(16);
    private static readonly WindowId _window = new(2);

    [Fact]
    public void BeginFrame_AppliesTheBatchToTheInputWindow()
    {
        InputService service = Player(_window);
        Assert.Equal(0, service.FrameCount);
        Assert.Equal(default, service.Mouse);

        service.BeginFrame(
            new InputBatch()
                .In(_window).Down(Scancode.W).Down(MouseButton.Right).Motion(1, 1, 30, 40).Add(PlatformEventKind.WindowMouseEntered)
                .In(new(3)).Down(Scancode.S).Motion(1, 1, 50, 60).Events,
            _delta);

        Assert.Equal(1, service.FrameCount);
        Assert.True(service.IsKeyDown(Scancode.W));
        Assert.False(service.IsKeyDown(Scancode.S));
        Assert.Equal(new MouseSnapshot(new Vector2(30, 40), MouseButtons.Right, true), service.Mouse);

        // An empty batch keeps the state, and so does a new map.
        service.BeginFrame(default, TimeSpan.Zero);
        service.SetMap(Map("other", _driving));

        Assert.Equal(2, service.FrameCount);
        Assert.True(service.IsKeyDown(Scancode.W));
        Assert.Equal(new MouseSnapshot(new Vector2(30, 40), MouseButtons.Right, true), service.Mouse);
    }

    [Fact]
    public void BeginFrame_NegativeDelta_ThrowsFirst()
    {
        InputService service = Player();
        service.BeginFrame(new InputBatch().Down(Scancode.W).Events, _delta);

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() =>
            service.BeginFrame(new InputBatch().Down(Scancode.S).Up(Scancode.W).Events, TimeSpan.FromTicks(-1)));

        Assert.Equal("frameDelta", e.ParamName);
        Assert.Equal(1, service.FrameCount);
        Assert.True(service.IsKeyDown(Scancode.W));
        Assert.False(service.IsKeyDown(Scancode.S));
    }

    // A refused frame doesn't use the skip up.
    [Fact]
    public void MarkBatchesSkipped_NextFrameReleases()
    {
        InputService service = Player();
        service.BeginFrame(new InputBatch().Down(Scancode.W).Down(MouseButton.Left).Events, _delta);

        service.MarkBatchesSkipped();
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => service.BeginFrame(default, TimeSpan.FromTicks(-1)));
        Assert.True(service.IsKeyDown(Scancode.W));
        Assert.Equal(MouseButtons.Left, service.Mouse.Buttons);

        service.BeginFrame(default, _delta);
        Assert.False(service.IsKeyDown(Scancode.W));
        Assert.Equal(MouseButtons.None, service.Mouse.Buttons);
    }

    // Every kind a pump can report, the ones the service ignores included. The window's first batch is larger than any
    // batch the service has had.
    [Fact]
    public void BeginFrame_EveryKind_DoesNotAllocate()
    {
        InputService service = Player(_window);
        InputBatch everyKind = EveryKind(new());
        InputBatch large = new(capacity: 20_000);
        for (int i = 0; i < 300; i++)
        {
            _ = EveryKind(large);
        }

        _ = Frames(service, everyKind, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Frames(service, large, 1) + Frames(service, everyKind, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // Per frame: the W key held, 7 for the position, 2 for the button, 1 for the pointer in the window.
        Assert.Equal(1001 * (1 + 7 + 2 + 1), checksum);
        Assert.Equal(1002, service.FrameCount);
    }

    private static object? MarkBatchesSkipped(InputService service)
    {
        service.MarkBatchesSkipped();
        return null;
    }

    private static object? BeginFixedStep(InputService service)
    {
        service.BeginFixedStep();
        return null;
    }

    private static object? BeginFrame(InputService service, TimeSpan frameDelta)
    {
        service.BeginFrame(default, frameDelta);
        return null;
    }

    // Every PlatformEventKind, with its own payload. Each time round, the window's focus events release W and the middle
    // button, which then go down, up and down again.
    private static InputBatch EveryKind(InputBatch batch)
    {
        GamepadId pad = new(1);
        _ = batch.In(_window);
        foreach (PlatformEventKind kind in Enum.GetValues<PlatformEventKind>())
        {
            PlatformEventHeader window = new(kind, _window, 0);
            PlatformEventHeader platform = new(kind, default, 0);
            _ = kind switch
            {
                // None has no event, and the input kinds are below, after the window got its focus and the pointer back.
                PlatformEventKind.None or PlatformEventKind.WindowFocusGained or PlatformEventKind.WindowMouseEntered
                    or PlatformEventKind.KeyDown or PlatformEventKind.KeyUp or PlatformEventKind.TextInput or PlatformEventKind.MouseMotion
                    or PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp
                    or PlatformEventKind.MouseWheel => batch,
                PlatformEventKind.QuitRequested => batch.Add(PlatformEvent.Create(platform)),
                PlatformEventKind.WindowResized or PlatformEventKind.WindowPixelSizeChanged =>
                    batch.Add(PlatformEvent.CreateSize(window, new(640, 480))),
                PlatformEventKind.WindowDisplayScaleChanged => batch.Add(PlatformEvent.CreateScale(window, 2)),
                PlatformEventKind.WindowDisplayChanged => batch.Add(PlatformEvent.CreateDisplay(window, new(1))),
                PlatformEventKind.DisplayAdded or PlatformEventKind.DisplayRemoved
                    or PlatformEventKind.DisplayCurrentModeChanged => batch.Add(PlatformEvent.CreateDisplay(platform, new(1))),
                PlatformEventKind.DisplayContentScaleChanged =>
                    batch.Add(PlatformEvent.CreateDisplayScale(platform, new(1), 2)),
                PlatformEventKind.GamepadAdded or PlatformEventKind.GamepadRemoved or PlatformEventKind.GamepadRemapped =>
                    batch.Add(PlatformEvent.CreateGamepadDevice(platform, new(pad))),
                PlatformEventKind.GamepadButtonDown or PlatformEventKind.GamepadButtonUp =>
                    batch.Add(PlatformEvent.CreateGamepadButton(platform, new(pad, GamepadButton.Start))),
                PlatformEventKind.GamepadAxisMotion =>
                    batch.Add(PlatformEvent.CreateGamepadAxis(platform, new(pad, GamepadAxis.LeftX, 1))),
                _ => batch.Add(kind),
            };
        }

        return batch.Add(PlatformEventKind.WindowFocusGained).Add(PlatformEventKind.WindowMouseEntered)
            .Down(Scancode.W, 'w').Down(Scancode.W, 'w', isRepeat: true).Up(Scancode.W).Down(Scancode.W, 'w')
            .Down(MouseButton.Middle).Up(MouseButton.Middle).Down(MouseButton.Middle)
            .Motion(1, 2, 3, 4).Wheel(0.5f, 1).Text("é");
    }

    private static long Frames(InputService service, InputBatch batch, int frames)
    {
        long checksum = 0;
        for (int i = 0; i < frames; i++)
        {
            service.MarkBatchesSkipped();
            service.BeginFrame(batch.Events, _delta);
            checksum += service.IsKeyDown(Scancode.W) ? 1 : 0;
            checksum += (long)(service.Mouse.Position.X + service.Mouse.Position.Y);
            checksum += (long)service.Mouse.Buttons;
            checksum += service.Mouse.IsInWindow ? 1 : 0;
            checksum += service.FrameCount > 0 ? 0 : 1;
        }

        return checksum;
    }
}
