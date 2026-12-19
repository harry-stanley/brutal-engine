using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class MapDefinitionTests
{
    [Fact]
    public void Defaults()
    {
        InputActionDefinition action = new() { Name = "jump", Kind = ActionKind.Axis1D };
        InputContextDefinition context = new() { Name = "gameplay" };
        InputMapDefinition map = new() { Name = "game" };

        Assert.Equal("jump", action.Name);
        Assert.Equal(ActionKind.Axis1D, action.Kind);
        Assert.NotNull(action.Bindings);
        Assert.Empty(action.Bindings);
        Assert.NotNull(action.Processors);
        Assert.Empty(action.Processors);
        Assert.False(action.PassThrough);
        Assert.Equal(0.5f, action.PressThreshold);
        Assert.False(action.KeyRepeat);

        Assert.Equal("gameplay", context.Name);
        Assert.NotNull(context.Actions);
        Assert.Empty(context.Actions);
        Assert.False(context.TextEntry);
        Assert.False(context.BlocksLowerContexts);

        Assert.Equal("game", map.Name);
        Assert.NotNull(map.Contexts);
        Assert.Empty(map.Contexts);
    }

    [Theory]
    [InlineData("Action." + nameof(InputActionDefinition.Name))]
    [InlineData("Action." + nameof(InputActionDefinition.Kind))]
    [InlineData("Action." + nameof(InputActionDefinition.Bindings))]
    [InlineData("Action." + nameof(InputActionDefinition.Processors))]
    [InlineData("Action." + nameof(InputActionDefinition.PassThrough))]
    [InlineData("Action." + nameof(InputActionDefinition.PressThreshold))]
    [InlineData("Action." + nameof(InputActionDefinition.KeyRepeat))]
    [InlineData("Context." + nameof(InputContextDefinition.Name))]
    [InlineData("Context." + nameof(InputContextDefinition.Actions))]
    [InlineData("Context." + nameof(InputContextDefinition.TextEntry))]
    [InlineData("Context." + nameof(InputContextDefinition.BlocksLowerContexts))]
    [InlineData("Map." + nameof(InputMapDefinition.Name))]
    [InlineData("Map." + nameof(InputMapDefinition.Contexts))]
    public void With_KeepsOtherProperties(string property)
    {
        // Every property of each original starts at a value other than its default, so a with expression that resets
        // one shows.
        int dot = property.IndexOf('.', StringComparison.Ordinal);
        string record = property[..dot];
        string name = property[(dot + 1)..];
        switch (record)
        {
            case "Action":
                ActionWith(name);
                break;
            case "Context":
                ContextWith(name);
                break;
            default:
                MapWith(name);
                break;
        }
    }

    [Fact]
    public void Equality_EqualListsInOtherInstances_NotEqual()
    {
        // The compiler's record equality compares the lists by reference, not by their items.
        InputActionDefinition action = FullAction();
        InputContextDefinition context = FullContext();
        InputMapDefinition map = FullMap();

        Assert.Equal(action, action with { });
        Assert.NotEqual(action, action with { Bindings = [.. action.Bindings] });
        Assert.NotEqual(action, action with { Processors = [.. action.Processors] });
        Assert.Equal(context, context with { });
        Assert.NotEqual(context, context with { Actions = [.. context.Actions] });
        Assert.Equal(map, map with { });
        Assert.NotEqual(map, map with { Contexts = [.. map.Contexts] });
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        InputActionDefinition action = FullAction();
        InputContextDefinition context = FullContext();
        InputMapDefinition map = FullMap();

        // Equal copies, so equality goes on past the first property to compare every one; and definitions that differ
        // only in their last property.
        Definitions copies = new(action with { }, context with { }, map with { });
        Definitions others = new(
            action with { KeyRepeat = false }, context with { BlocksLowerContexts = false }, map with { Contexts = [] });
        Definitions definitions = new(action, context, map);
        _ = Exercise(definitions, copies, others, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(definitions, copies, others, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every member of each created definition except ToString and with, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(Definitions definitions, Definitions copies, Definitions others, int rounds)
    {
        InputActionDefinition action = definitions.Action;
        InputContextDefinition context = definitions.Context;
        InputMapDefinition map = definitions.Map;
        object boxedAction = copies.Action;
        object boxedContext = copies.Context;
        object boxedMap = copies.Map;
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += action.Name.Length + (long)action.Kind + action.Bindings.Count + action.Processors.Count;
            checksum += (action.PassThrough ? 1 : 0) + (long)(action.PressThreshold * 100f) + (action.KeyRepeat ? 1 : 0);
            checksum += action.GetHashCode();
            checksum += action.Equals(copies.Action) ? 1 : 0;
            checksum += action.Equals(others.Action) ? 1 : 0;
            checksum += action.Equals(boxedAction) ? 1 : 0;
            checksum += action == copies.Action ? 1 : 0;
            checksum += action != others.Action ? 1 : 0;

            checksum += context.Name.Length + context.Actions.Count;
            checksum += (context.TextEntry ? 1 : 0) + (context.BlocksLowerContexts ? 1 : 0);
            checksum += context.GetHashCode();
            checksum += context.Equals(copies.Context) ? 1 : 0;
            checksum += context.Equals(others.Context) ? 1 : 0;
            checksum += context.Equals(boxedContext) ? 1 : 0;
            checksum += context == copies.Context ? 1 : 0;
            checksum += context != others.Context ? 1 : 0;

            checksum += map.Name.Length + map.Contexts.Count;
            checksum += map.GetHashCode();
            checksum += map.Equals(copies.Map) ? 1 : 0;
            checksum += map.Equals(others.Map) ? 1 : 0;
            checksum += map.Equals(boxedMap) ? 1 : 0;
            checksum += map == copies.Map ? 1 : 0;
            checksum += map != others.Map ? 1 : 0;
        }

        return checksum;
    }

    private static void ActionWith(string name)
    {
        InputActionDefinition original = FullAction();
        IReadOnlyList<InputBinding> originalBindings = original.Bindings;
        IReadOnlyList<InputProcessor> originalProcessors = original.Processors;
        InputBinding[] bindings = [new() { Control = InputControl.ForKey(Scancode.E) }];
        InputProcessor[] processors = [InputProcessor.Normalize()];

        InputActionDefinition changed = name switch
        {
            nameof(InputActionDefinition.Name) => original with { Name = "fire" },
            nameof(InputActionDefinition.Kind) => original with { Kind = ActionKind.Axis1D },
            nameof(InputActionDefinition.Bindings) => original with { Bindings = bindings },
            nameof(InputActionDefinition.Processors) => original with { Processors = processors },
            nameof(InputActionDefinition.PassThrough) => original with { PassThrough = false },
            nameof(InputActionDefinition.PressThreshold) => original with { PressThreshold = 0.75f },
            nameof(InputActionDefinition.KeyRepeat) => original with { KeyRepeat = false },
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        Assert.Equal(name == nameof(InputActionDefinition.Name) ? "fire" : original.Name, changed.Name);
        Assert.Equal(name == nameof(InputActionDefinition.Kind) ? ActionKind.Axis1D : original.Kind, changed.Kind);
        Assert.Same(name == nameof(InputActionDefinition.Bindings) ? bindings : original.Bindings, changed.Bindings);
        Assert.Same(name == nameof(InputActionDefinition.Processors) ? processors : original.Processors, changed.Processors);
        Assert.Equal(name != nameof(InputActionDefinition.PassThrough), changed.PassThrough);
        Assert.Equal(name == nameof(InputActionDefinition.PressThreshold) ? 0.75f : original.PressThreshold, changed.PressThreshold);
        Assert.Equal(name != nameof(InputActionDefinition.KeyRepeat), changed.KeyRepeat);
        Assert.NotEqual(original, changed);
        Assert.NotSame(original, changed);

        // The original is unchanged.
        InputActionDefinition again = FullAction();
        Assert.Equal(again.Name, original.Name);
        Assert.Equal(again.Kind, original.Kind);
        Assert.Same(originalBindings, original.Bindings);
        Assert.Same(originalProcessors, original.Processors);
        Assert.Equal(again.PassThrough, original.PassThrough);
        Assert.Equal(again.PressThreshold, original.PressThreshold);
        Assert.Equal(again.KeyRepeat, original.KeyRepeat);
    }

    private static void ContextWith(string name)
    {
        InputContextDefinition original = FullContext();
        IReadOnlyList<InputActionDefinition> originalActions = original.Actions;
        InputActionDefinition[] actions = [new() { Name = "pause", Kind = ActionKind.Button }];

        InputContextDefinition changed = name switch
        {
            nameof(InputContextDefinition.Name) => original with { Name = "menu" },
            nameof(InputContextDefinition.Actions) => original with { Actions = actions },
            nameof(InputContextDefinition.TextEntry) => original with { TextEntry = false },
            nameof(InputContextDefinition.BlocksLowerContexts) => original with { BlocksLowerContexts = false },
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        Assert.Equal(name == nameof(InputContextDefinition.Name) ? "menu" : original.Name, changed.Name);
        Assert.Same(name == nameof(InputContextDefinition.Actions) ? actions : original.Actions, changed.Actions);
        Assert.Equal(name != nameof(InputContextDefinition.TextEntry), changed.TextEntry);
        Assert.Equal(name != nameof(InputContextDefinition.BlocksLowerContexts), changed.BlocksLowerContexts);
        Assert.NotEqual(original, changed);
        Assert.NotSame(original, changed);

        // The original is unchanged.
        InputContextDefinition again = FullContext();
        Assert.Equal(again.Name, original.Name);
        Assert.Same(originalActions, original.Actions);
        Assert.Equal(again.TextEntry, original.TextEntry);
        Assert.Equal(again.BlocksLowerContexts, original.BlocksLowerContexts);
    }

    private static void MapWith(string name)
    {
        InputMapDefinition original = FullMap();
        IReadOnlyList<InputContextDefinition> originalContexts = original.Contexts;
        InputContextDefinition[] contexts = [new() { Name = "menu" }];

        InputMapDefinition changed = name switch
        {
            nameof(InputMapDefinition.Name) => original with { Name = "editor" },
            nameof(InputMapDefinition.Contexts) => original with { Contexts = contexts },
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        Assert.Equal(name == nameof(InputMapDefinition.Name) ? "editor" : original.Name, changed.Name);
        Assert.Same(name == nameof(InputMapDefinition.Contexts) ? contexts : original.Contexts, changed.Contexts);
        Assert.NotEqual(original, changed);
        Assert.NotSame(original, changed);

        // The original is unchanged.
        Assert.Equal(FullMap().Name, original.Name);
        Assert.Same(originalContexts, original.Contexts);
    }

    // Definitions whose every property differs from its default.
    private static InputActionDefinition FullAction() => new()
    {
        Name = "move",
        Kind = ActionKind.Axis2D,
        Bindings =
        [
            new()
            {
                Composite = CompositeKind.Axis2D,
                Parts =
                [
                    new(CompositePart.Up, InputControl.ForKey(Scancode.W)),
                    new(CompositePart.Down, InputControl.ForKey(Scancode.S)),
                    new(CompositePart.Left, InputControl.ForKey(Scancode.A)),
                    new(CompositePart.Right, InputControl.ForKey(Scancode.D)),
                ],
            },
        ],
        Processors = [InputProcessor.Normalize(), InputProcessor.Invert(false, true)],
        PassThrough = true,
        PressThreshold = 0.25f,
        KeyRepeat = true,
    };

    private static InputContextDefinition FullContext() => new()
    {
        Name = "gameplay",
        Actions = [FullAction()],
        TextEntry = true,
        BlocksLowerContexts = true,
    };

    private static InputMapDefinition FullMap() => new() { Name = "game", Contexts = [FullContext()] };

    // The three definitions one allocation window exercises.
    private sealed record Definitions(InputActionDefinition Action, InputContextDefinition Context, InputMapDefinition Map);
}
