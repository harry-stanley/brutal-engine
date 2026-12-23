using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.SdlApi;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

/// <summary>
/// One of SDL's virtual joysticks, so the gamepad rows use SDL's real events and calls with no hardware. Attaching needs
/// SDL's joystick subsystem running; SDL queues the added events at once. Dispose detaches it, if it still is attached.
/// </summary>
internal sealed unsafe class VirtualGamepad : IDisposable
{
    // USB's vendor id for test and open-source devices, which no real controller SDL knows uses.
    public const ushort TestVendor = 0x1209;

    // What SDL passes to the callback to find this object; freed once the device is detached.
    private GCHandle _self;

    private VirtualGamepad() => _self = GCHandle.Alloc(this);

    /// <summary>SDL's joystick id, which <see cref="GamepadInfo.Id"/> carries.</summary>
    public uint Id { get; private set; }

    /// <summary>
    /// The motor strengths SDL sent, in order. SDL doesn't send the strengths a device already has again. It has room
    /// for the allocation row's calls, so recording one allocates nothing.
    /// </summary>
    public List<(ushort Low, ushort High)> Rumbles { get; } = new(4096);

    /// <summary>Makes the device refuse the rumbles SDL sends, which it still records.</summary>
    public bool RefusesRumble { get; set; }

    /// <summary>Attaches a device with every gamepad axis and button.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="product">Its USB product id.</param>
    /// <param name="vendor">Its USB vendor id, from which SDL also tells known models apart.</param>
    /// <param name="rumble">Whether it has rumble motors.</param>
    /// <param name="type">Its joystick type: SDL doesn't treat a wheel, for example, as a gamepad.</param>
    public static VirtualGamepad Attach(
        string name, ushort product, ushort vendor = TestVendor, bool rumble = true, SdlJoystickType type = SdlJoystickType.Gamepad)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(name + "\0");
        VirtualGamepad pad = new();

        // Sound: SDL copies the description and its name before the call returns. The callback is a static function, and
        // its user data is a handle that lives until the device is detached.
        fixed (byte* text = utf8)
        {
            SdlVirtualJoystickDesc description = new()
            {
                version = (uint)sizeof(SdlVirtualJoystickDesc),
                type = (ushort)type,
                vendor_id = vendor,
                product_id = product,
                naxes = 6,
                nbuttons = 26,
                name = text,
                userdata = (void*)GCHandle.ToIntPtr(pad._self),
                Rumble = rumble ? &OnRumble : null,
            };
            pad.Id = Sdl.PInvoke.AttachVirtualJoystick(&description);
            Assert.True(pad.Id != 0, Sdl.PInvoke.GetError());
            return pad;
        }
    }

    /// <summary>
    /// Presses or releases a button. SDL queues the event when it next pumps, once the gamepad is open. The guide button's
    /// release comes later: SDL holds that one back for a moment.
    /// </summary>
    public void SetButton(GamepadButton button, bool down) =>
        Check(Sdl.PInvoke.SetJoystickVirtualButton(Sdl.PInvoke.GetJoystickFromID(Id), (int)button, down ? (byte)1 : (byte)0));

    /// <summary>
    /// Moves an axis to one of SDL's joystick values; for a trigger, the lowest one is released. SDL queues the event when it
    /// next pumps, once the gamepad is open; the first change of an axis makes it queue every axis.
    /// </summary>
    public void SetAxis(GamepadAxis axis, short value) =>
        Check(Sdl.PInvoke.SetJoystickVirtualAxis(Sdl.PInvoke.GetJoystickFromID(Id), (int)axis, value));

    /// <summary>Unplugs it: SDL queues the removed events at once. A second call does nothing.</summary>
    public void Dispose()
    {
        if (_self.IsAllocated)
        {
            _ = Sdl.PInvoke.DetachVirtualJoystick(Id);
            _self.Free();
        }
    }

    // Reads SDL's message only for a failure, because reading it allocates.
    private static void Check(byte status)
    {
        if (status == 0)
        {
            Assert.Fail(Sdl.PInvoke.GetError());
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnRumble(void* userdata, ushort low, ushort high)
    {
        var pad = (VirtualGamepad)GCHandle.FromIntPtr((nint)userdata).Target!;
        pad.Rumbles.Add((low, high));
        return pad.RefusesRumble ? (byte)0 : (byte)1;
    }
}

/// <summary>
/// A reference on one of SDL's subsystems, as another module beside the platform would hold it. Dispose releases it,
/// and stops SDL when nothing else is running, so later tests start from a stopped SDL.
/// </summary>
internal sealed class HeldSubsystem : IDisposable
{
    private readonly SdlInitFlags _subsystem;

    public HeldSubsystem(SdlInitFlags subsystem)
    {
        _subsystem = subsystem;
        Assert.True(Sdl.PInvoke.InitSubSystem(subsystem) != 0, Sdl.PInvoke.GetError());
    }

    public void Dispose()
    {
        Sdl.PInvoke.QuitSubSystem(_subsystem);
        if (Sdl.PInvoke.WasInit(0) == 0)
        {
            Sdl.PInvoke.Quit();
        }
    }
}
