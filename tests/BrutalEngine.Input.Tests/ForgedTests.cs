using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

// Forged writes a control's bytes, so it relies on its layout: with a factory's kind and code, it makes the factory's
// value. Every byte differs, so a moved field shows.
public sealed class ForgedTests
{
    [Fact]
    public void Control_FactoryValue_EqualsFactory()
    {
        Assert.Equal(InputControl.ForKeycode(new Keycode(0x04030501)), Forged.Control(ControlKind.Keycode, 0x04030501));
        Assert.Equal(8, Unsafe.SizeOf<InputControl>());
    }
}
