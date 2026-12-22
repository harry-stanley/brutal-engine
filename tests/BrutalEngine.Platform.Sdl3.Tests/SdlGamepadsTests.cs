using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Brutal.SdlApi;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

// The rows attach SDL's virtual gamepads and look only at those ids: a real controller may be plugged into the machine.
[Collection(SdlNativeTests.Name)]
public sealed class SdlGamepadsTests
{
    private const string VideoDriverVariable = "SDL_VIDEO_DRIVER";

    // A PlayStation 5 controller's USB ids, from which SDL tells its type.
    private const ushort SonyVendor = 0x054c;
    private const ushort Ps5Product = 0x0ce6;

    [Fact]
    public void Pump_AttachedPads_ListedInOrderWithTheirInfo()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var first = VirtualGamepad.Attach("First pad", 0x0001);
        using var second = VirtualGamepad.Attach("Second pad", Ps5Product, SonyVendor, rumble: false);
        Assert.Empty(Listed(platform, first, second));

        _ = platform.PumpEvents();

        GamepadInfo[] expected =
        [
            new() { Id = new GamepadId(first.Id), Name = "First pad", Type = GamepadType.Standard, VendorId = VirtualGamepad.TestVendor, ProductId = 0x0001, HasRumble = true },
            new() { Id = new GamepadId(second.Id), Name = "Second pad", Type = GamepadType.Ps5, VendorId = SonyVendor, ProductId = Ps5Product },
        ];
        Assert.Equal(expected, Listed(platform, first, second));
    }

    // The joystick subsystem runs before the platform starts, as another module could have started it.
    [Fact]
    public void Pump_PadAttachedBeforeStart_Listed()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using HeldSubsystem joysticks = new(SdlInitFlags.Joystick);
        using var pad = VirtualGamepad.Attach("Early pad", 0x0001);
        using SdlPlatform platform = Create();
        Assert.Empty(platform.Gamepads);

        _ = platform.PumpEvents();

        Assert.Equal("Early pad", Assert.Single(Listed(platform, pad)).Name);
    }

    [Fact]
    public void Pump_PlainJoystick_NotListed()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var wheel = VirtualGamepad.Attach("Wheel", 0x0001, type: SdlJoystickType.Wheel);
        using var pad = VirtualGamepad.Attach("Pad", 0x0002);

        _ = platform.PumpEvents();

        Assert.Equal(pad.Id, Assert.Single(Listed(platform, wheel, pad)).Id.Value);
    }

    [Fact]
    public void Pump_DetachedPad_RemovesOnlyThatOne()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var first = VirtualGamepad.Attach("First pad", 0x0001);
        using var second = VirtualGamepad.Attach("Second pad", 0x0002);
        _ = platform.PumpEvents();
        IReadOnlyList<GamepadInfo> before = platform.Gamepads;

        first.Dispose();
        _ = platform.PumpEvents();

        Assert.Equal("Second pad", Assert.Single(Listed(platform, first, second)).Name);
        Assert.False(IsOpen(first));
        Assert.True(IsOpen(second));

        // A list read earlier is a snapshot, so it still has both.
        Assert.Equal(2, before.Count(info => info.Id.Value == first.Id || info.Id.Value == second.Id));
    }

    [Fact]
    public void Pump_Reattached_NewId()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var unplugged = VirtualGamepad.Attach("Pad", 0x0001);
        _ = platform.PumpEvents();
        unplugged.Dispose();
        _ = platform.PumpEvents();

        using var again = VirtualGamepad.Attach("Pad", 0x0001);
        _ = platform.PumpEvents();

        Assert.NotEqual(unplugged.Id, again.Id);
        Assert.Equal(again.Id, Assert.Single(Listed(platform, unplugged, again)).Id.Value);
    }

    [Fact]
    public void Pump_RemappedPad_ReadsItsInfoAgain()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var first = VirtualGamepad.Attach("First pad", 0x0001);
        using var second = VirtualGamepad.Attach("Second pad", 0x0002);
        _ = platform.PumpEvents();

        // A mapping carries a name and a type, which replace the device's own.
        Assert.NotEqual(0, Sdl.PInvoke.SetGamepadMapping(first.Id, "0,Remapped pad,a:b0,b:b1,type:ps4,"));
        _ = platform.PumpEvents();

        GamepadInfo[] listed = Listed(platform, first, second);
        Assert.Equal(["Remapped pad", "Second pad"], listed.Select(info => info.Name));
        Assert.Equal([GamepadType.Ps4, GamepadType.Standard], listed.Select(info => info.Type));
    }

    [Fact]
    public void Gamepads_BetweenEvents_SameListNoAllocation()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = Create();
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);

        // A real controller that is plugged in is listed by this pump too, so it doesn't change the list later.
        _ = platform.PumpEvents();
        IReadOnlyList<GamepadInfo> list = platform.Gamepads;
        int same = CountSame(platform, list, 1); // warm-up: first-call costs

        long before = GC.GetAllocatedBytesForCurrentThread();
        same += CountSame(platform, list, 1000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1001, same);
        Assert.Equal(pad.Id, Assert.Single(Listed(platform, pad)).Id.Value);
    }

    // Opening counts in SDL, so a second open would leave the gamepad open after the one close.
    [Fact]
    public void Added_AlreadyOpen_Ignored()
    {
        using HeldSubsystem subsystem = new(SdlInitFlags.Gamepad);
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);
        using SdlGamepads gamepads = new(default);
        gamepads.Added(pad.Id);
        IReadOnlyList<GamepadInfo> list = gamepads.Gamepads;

        gamepads.Added(pad.Id);

        Assert.Same(list, gamepads.Gamepads);
        GamepadInfo info = Assert.Single(list);
        _ = Assert.Throws<NotSupportedException>(() => ((IList<GamepadInfo>)list)[0] = info with { Name = "Written" });
        gamepads.Removed(pad.Id);
        Assert.False(IsOpen(pad));
        Assert.Empty(gamepads.Gamepads);
    }

    [Fact]
    public void Added_OpenFails_WarnsAndAddsNothing()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using HeldSubsystem subsystem = new(SdlInitFlags.Gamepad);
        using SdlGamepads gamepads = new(logger.CreateCategory("Platform"));
        const uint Missing = 4_000_000_000;

        gamepads.Added(Missing);

        Assert.Empty(gamepads.Gamepads);
        string sdlError = Sdl.PInvoke.GetError()!;
        logger.Flush();
        var records = new MemoryLogRecord[16];
        MemoryLogRecord record = Assert.Single(records.Take(sink.CopyTo(records, new byte[4096])));
        Assert.Equal(LogLevel.Warning, record.Level);
        string message = Encoding.UTF8.GetString(record.Message.Span);
        Assert.Contains("4000000000", message, StringComparison.Ordinal);
        Assert.NotEmpty(sdlError);
        Assert.EndsWith("SDL_OpenGamepad failed: " + sdlError, message, StringComparison.Ordinal);
    }

    [Fact]
    public void RemovedAndRemapped_UnknownId_Ignored()
    {
        using HeldSubsystem subsystem = new(SdlInitFlags.Gamepad);
        using var pad = VirtualGamepad.Attach("Pad", 0x0001);
        using SdlGamepads gamepads = new(default);
        gamepads.Added(pad.Id);
        IReadOnlyList<GamepadInfo> list = gamepads.Gamepads;

        gamepads.Removed(pad.Id + 1);
        gamepads.Remapped(pad.Id + 1);

        Assert.Same(list, gamepads.Gamepads);
        Assert.True(IsOpen(pad));
    }

    [Fact]
    public void Dispose_ClosesEveryPadAndEmptiesTheList()
    {
        using HeldSubsystem subsystem = new(SdlInitFlags.Gamepad);
        using var first = VirtualGamepad.Attach("First pad", 0x0001);
        using var second = VirtualGamepad.Attach("Second pad", 0x0002);
        SdlGamepads gamepads = new(default);
        gamepads.Added(first.Id);
        gamepads.Added(second.Id);
        Assert.True(IsOpen(first) && IsOpen(second));

        gamepads.Dispose();
        gamepads.Dispose();

        Assert.False(IsOpen(first) || IsOpen(second));
        Assert.Empty(gamepads.Gamepads);
    }

    // SDL answers a null handle as it answers a device it knows nothing about: no name, no ids, no properties.
    [Fact]
    public void ReadInfo_NothingKnown_EmptyNameAndDefaults()
    {
        using HeldSubsystem subsystem = new(SdlInitFlags.Gamepad);

        Assert.Equal(new GamepadInfo { Id = new GamepadId(5), Name = string.Empty }, SdlGamepads.ReadInfo(default, 5));
    }

    // The last type the engine knows, the first it doesn't, and one whose low byte is a known type's.
    [Theory]
    [InlineData(SdlGamepadType.Gamecube, GamepadType.Gamecube)]
    [InlineData(SdlGamepadType.Count, GamepadType.Unknown)]
    [InlineData((SdlGamepadType)257, GamepadType.Unknown)]
    public void ToType_NewerThanTheEngine_IsUnknown(SdlGamepadType type, GamepadType expected) =>
        Assert.Equal(expected, SdlGamepads.ToType(type));

    private static SdlPlatform Create() =>
        SdlPlatform.Create(new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = HeadlessMode.NoSurface }).Value;

    private static GamepadInfo[] Listed(SdlPlatform platform, params VirtualGamepad[] pads) =>
        [.. platform.Gamepads.Where(info => pads.Any(pad => pad.Id == info.Id.Value))];

    private static bool IsOpen(VirtualGamepad pad) => !Sdl.PInvoke.GetGamepadFromID(pad.Id).IsNull();

    // Pumps and reads the list once per frame; returns how often it was the given one.
    private static int CountSame(SdlPlatform platform, IReadOnlyList<GamepadInfo> list, int frames)
    {
        int same = 0;
        for (int i = 0; i < frames; i++)
        {
            _ = platform.PumpEvents();
            same += ReferenceEquals(list, platform.Gamepads) ? 1 : 0;
        }

        return same;
    }
}
