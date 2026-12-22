using System.Runtime.CompilerServices;

namespace BrutalEngine.Input.Tests;

// Controls and processors that no factory makes, built from their raw bytes. ForgedTests pins the layouts this relies on.
internal static class Forged
{
    // InputControl declares its code first (offset 0) and its kind second (offset 4); every supported target is
    // little-endian.
    public static InputControl Control(ControlKind kind, uint code)
    {
        ulong raw = code | ((ulong)kind << 32);
        return Unsafe.As<ulong, InputControl>(ref raw);
    }

    public static InputProcessor Processor(ProcessorKind kind, float x, float y)
    {
        RawProcessor raw = new(x, y, kind);
        return Unsafe.As<RawProcessor, InputProcessor>(ref raw);
    }

    // InputProcessor's fields, in its order.
    private readonly record struct RawProcessor(float X, float Y, ProcessorKind Kind);
}
