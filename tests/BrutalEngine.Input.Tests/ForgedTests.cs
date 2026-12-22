using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

// Forged writes a control's and a processor's bytes, so it relies on their layouts: with a factory's kind and arguments,
// it makes the factory's value. Every byte differs, so a moved field shows.
public sealed class ForgedTests
{
    [Fact]
    public void Control_FactoryValue_EqualsFactory()
    {
        Assert.Equal(InputControl.ForKeycode(new Keycode(0x04030501)), Forged.Control(ControlKind.Keycode, 0x04030501));
        Assert.Equal(8, Unsafe.SizeOf<InputControl>());
    }

    [Fact]
    public void Processor_FactoryValue_EqualsFactory()
    {
        Assert.Equal(InputProcessor.Scale(2.5f, -0.75f), Forged.Processor(ProcessorKind.Scale, 2.5f, -0.75f));
        Assert.Equal(12, Unsafe.SizeOf<InputProcessor>());
    }
}
