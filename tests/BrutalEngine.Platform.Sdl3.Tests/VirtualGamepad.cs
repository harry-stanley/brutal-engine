using System;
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

    private VirtualGamepad(uint id) => Id = id;

    /// <summary>SDL's joystick id, which <see cref="GamepadInfo.Id"/> carries.</summary>
    public uint Id { get; }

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

        // Sound: SDL copies the description and its name before the call returns. The callback is a static function.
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
                Rumble = rumble ? &OnRumble : null,
            };
            uint id = Sdl.PInvoke.AttachVirtualJoystick(&description);
            Assert.True(id != 0, Sdl.PInvoke.GetError());
            return new VirtualGamepad(id);
        }
    }

    /// <summary>Unplugs it: SDL queues the removed events at once. A second call does nothing.</summary>
    public void Dispose() => _ = Sdl.PInvoke.DetachVirtualJoystick(Id);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OnRumble(void* userdata, ushort low, ushort high) => 1;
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
