using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class CompositeControlTests
{
    [Fact]
    public void Fields_AndEquality()
    {
        var key = InputControl.ForKey(Scancode.A);
        CompositeControl part = new(CompositePart.Left, key);

        Assert.Equal(CompositePart.Left, part.Part);
        Assert.Equal(key, part.Control);
        (CompositePart deconstructedPart, InputControl deconstructedControl) = part;
        Assert.Equal(CompositePart.Left, deconstructedPart);
        Assert.Equal(key, deconstructedControl);

        // Equal by value: another instance with the same part and control.
        CompositeControl same = new(CompositePart.Left, InputControl.ForKey(Scancode.A));
        Assert.True(part.Equals(same));
        Assert.True(part.Equals((object)same));
        Assert.True(part == same);
        Assert.False(part != same);
        Assert.Equal(part.GetHashCode(), same.GetHashCode());

        // Unequal when only the part or only the control differs.
        CompositeControl otherPart = new(CompositePart.Right, key);
        CompositeControl otherControl = new(CompositePart.Left, InputControl.ForKey(Scancode.D));
        Assert.False(part.Equals(otherPart));
        Assert.False(part == otherPart);
        Assert.True(part != otherPart);
        Assert.False(part.Equals(otherControl));
        Assert.False(part == otherControl);
        Assert.True(part != otherControl);

        // default is no part and the unbound control.
        CompositeControl none = default;
        Assert.Equal(CompositePart.None, none.Part);
        Assert.Equal(default(InputControl), none.Control);
        Assert.Equal(new CompositeControl(CompositePart.None, default), none);
    }

    [Fact]
    public void With_ChangesOnlyTheNamedField()
    {
        CompositeControl part = new(CompositePart.Up, InputControl.ForKey(Scancode.W));

        CompositeControl down = part with { Part = CompositePart.Down };
        CompositeControl arrow = part with { Control = InputControl.ForKey(Scancode.Up) };

        Assert.Equal(new CompositeControl(CompositePart.Down, InputControl.ForKey(Scancode.W)), down);
        Assert.Equal(new CompositeControl(CompositePart.Up, InputControl.ForKey(Scancode.Up)), arrow);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = new CompositeControl(CompositePart.Y, InputControl.ForMouseDelta(AxisComponent.Y));
        _ = Exercise(boxed, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxed, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every member except ToString, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            var part = (CompositePart)(i % 9);
            var control = InputControl.ForMouseDelta((AxisComponent)(i & 1));
            CompositeControl composite = new(part, control);

            checksum += (long)composite.Part + composite.Control.Code;
            (CompositePart deconstructedPart, InputControl deconstructedControl) = composite;
            checksum += (long)deconstructedPart + (long)deconstructedControl.Kind;
            CompositeControl changed = composite with { Part = CompositePart.X };
            checksum += (long)changed.Part;
            checksum += composite.GetHashCode();
            checksum += composite.Equals(changed) ? 1 : 0;
            checksum += composite.Equals(boxed) ? 1 : 0;
            checksum += composite == changed ? 1 : 0;
            checksum += composite != changed ? 1 : 0;
        }

        return checksum;
    }
}
