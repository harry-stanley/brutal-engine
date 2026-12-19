using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class InputBindingTests
{
    private const string ControlProperty = nameof(InputBinding.Control);
    private const string CompositeProperty = nameof(InputBinding.Composite);
    private const string PartsProperty = nameof(InputBinding.Parts);
    private const string ModifiersProperty = nameof(InputBinding.Modifiers);
    private const string ProcessorsProperty = nameof(InputBinding.Processors);

    [Fact]
    public void Defaults()
    {
        InputBinding binding = new();

        Assert.Equal(default(InputControl), binding.Control);
        Assert.Equal(CompositeKind.None, binding.Composite);
        Assert.NotNull(binding.Parts);
        Assert.Empty(binding.Parts);
        Assert.NotNull(binding.Modifiers);
        Assert.Empty(binding.Modifiers);
    }

    [Fact]
    public void Processors_DefaultEmpty()
    {
        InputBinding binding = new() { Control = InputControl.ForKey(Scancode.Space) };

        Assert.NotNull(binding.Processors);
        Assert.Empty(binding.Processors);
    }

    [Theory]
    [InlineData(ControlProperty)]
    [InlineData(CompositeProperty)]
    [InlineData(PartsProperty)]
    [InlineData(ModifiersProperty)]
    [InlineData(ProcessorsProperty)]
    public void With_KeepsOtherProperties(string property)
    {
        // Every property starts at a value other than its default, so a with expression that resets one shows.
        InputBinding original = Full();
        IReadOnlyList<CompositeControl> originalParts = original.Parts;
        IReadOnlyList<InputControl> originalModifiers = original.Modifiers;
        IReadOnlyList<InputProcessor> originalProcessors = original.Processors;
        var control = InputControl.ForMouseButton(MouseButton.Right);
        const CompositeKind composite = CompositeKind.Axis1D;
        CompositeControl[] parts =
        [
            new(CompositePart.Negative, InputControl.ForKey(Scancode.Left)),
            new(CompositePart.Positive, InputControl.ForKey(Scancode.Right)),
        ];
        InputControl[] modifiers = [InputControl.ForKey(Scancode.Lalt)];
        InputProcessor[] processors = [InputProcessor.Invert(true, false)];

        InputBinding changed = property switch
        {
            ControlProperty => original with { Control = control },
            CompositeProperty => original with { Composite = composite },
            PartsProperty => original with { Parts = parts },
            ModifiersProperty => original with { Modifiers = modifiers },
            ProcessorsProperty => original with { Processors = processors },
            _ => throw new ArgumentOutOfRangeException(nameof(property)),
        };

        Assert.Equal(property == ControlProperty ? control : original.Control, changed.Control);
        Assert.Equal(property == CompositeProperty ? composite : original.Composite, changed.Composite);
        Assert.Same(property == PartsProperty ? parts : original.Parts, changed.Parts);
        Assert.Same(property == ModifiersProperty ? modifiers : original.Modifiers, changed.Modifiers);
        Assert.Same(property == ProcessorsProperty ? processors : original.Processors, changed.Processors);
        Assert.NotEqual(original, changed);
        Assert.NotSame(original, changed);

        // The original is unchanged.
        InputBinding again = Full();
        Assert.Equal(again.Control, original.Control);
        Assert.Equal(again.Composite, original.Composite);
        Assert.Same(originalParts, original.Parts);
        Assert.Same(originalModifiers, original.Modifiers);
        Assert.Same(originalProcessors, original.Processors);
    }

    [Fact]
    public void Equality_SameListInstances_Equal()
    {
        InputBinding a = Full();
        InputBinding b = new()
        {
            Control = a.Control,
            Composite = a.Composite,
            Parts = a.Parts,
            Modifiers = a.Modifiers,
            Processors = a.Processors,
        };

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Equality_EqualListsInOtherInstances_NotEqual()
    {
        // The compiler's record equality compares the lists by reference, not by their items.
        InputBinding a = Full();

        InputBinding otherParts = a with { Parts = [.. a.Parts] };
        InputBinding otherModifiers = a with { Modifiers = [.. a.Modifiers] };
        InputBinding otherProcessors = a with { Processors = [.. a.Processors] };

        Assert.Equal(a.Parts, otherParts.Parts);
        Assert.NotEqual(a, otherParts);
        Assert.Equal(a.Modifiers, otherModifiers.Modifiers);
        Assert.NotEqual(a, otherModifiers);
        Assert.Equal(a.Processors, otherProcessors.Processors);
        Assert.NotEqual(a, otherProcessors);
    }

    [Fact]
    public void Lists_TakenAsGiven()
    {
        List<InputControl> modifiers = [InputControl.ForKey(Scancode.Lshift)];
        InputBinding binding = new() { Control = InputControl.ForKey(Scancode.A), Modifiers = modifiers };

        modifiers.Add(InputControl.ForKey(Scancode.Lctrl));

        Assert.Same(modifiers, binding.Modifiers);
        Assert.Equal(2, binding.Modifiers.Count);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        InputBinding binding = Full();
        InputBinding other = Full() with { Control = InputControl.ForKey(Scancode.B) };

        // An equal copy, so equality goes on past Control to compare every list.
        InputBinding copy = binding with { };
        object boxed = other;
        _ = Exercise(binding, other, copy, boxed, 1);

        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(binding, other, copy, boxed, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every member of a created binding except ToString and with, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(InputBinding binding, InputBinding other, InputBinding copy, object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += binding.Control.Code + (long)binding.Composite;
            checksum += binding.Parts.Count + binding.Modifiers.Count + binding.Processors.Count;
            checksum += binding.GetHashCode();
            checksum += binding.Equals(other) ? 1 : 0;
            checksum += binding.Equals(copy) ? 1 : 0;
            checksum += binding.Equals(boxed) ? 1 : 0;
            checksum += binding == other ? 1 : 0;
            checksum += binding == copy ? 1 : 0;
            checksum += binding != other ? 1 : 0;
            checksum += binding != copy ? 1 : 0;
        }

        return checksum;
    }

    // A binding whose every property differs from its default.
    private static InputBinding Full() => new()
    {
        Control = InputControl.ForKey(Scancode.A),
        Composite = CompositeKind.Axis2D,
        Parts =
        [
            new(CompositePart.Up, InputControl.ForKey(Scancode.W)),
            new(CompositePart.Down, InputControl.ForKey(Scancode.S)),
            new(CompositePart.Left, InputControl.ForKey(Scancode.A)),
            new(CompositePart.Right, InputControl.ForKey(Scancode.D)),
        ],
        Modifiers = [InputControl.ForKey(Scancode.Lctrl), InputControl.ForKey(Scancode.Lshift)],
        Processors = [InputProcessor.Deadzone(0.25f, 0.75f), InputProcessor.Scale(2f, 3f)],
    };
}
