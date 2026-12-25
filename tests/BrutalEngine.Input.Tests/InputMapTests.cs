using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class InputMapTests
{
    private static readonly InputControl _space = InputControl.ForKey(Scancode.Space);
    private static readonly InputControl _shift = InputControl.ForKey(Scancode.Lshift);
    private static readonly InputControl _ctrl = InputControl.ForKey(Scancode.Lctrl);
    private static readonly InputControl _minus = InputControl.ForKey(Scancode.A);
    private static readonly InputControl _plus = InputControl.ForKey(Scancode.D);

    [Fact]
    public void Create_Valid_Properties()
    {
        Lists lists = new();
        InputMapDefinition definition = lists.Definition();

        InputMap map = InputMap.Create(definition).Value;

        Assert.Equal("player", map.Name);
        Assert.Equal(4, map.ActionCount);
        Assert.NotSame(definition, map.Definition);
        Assert.Equal("player", map.Definition.Name);
        lists.AssertCopied(map.Definition);
    }

    [Fact]
    public void Create_NoActions_ActionCountZero()
    {
        InputMap map = InputMap.Create(new() { Name = "empty", Contexts = [new() { Name = "gameplay" }] }).Value;

        Assert.Equal("empty", map.Name);
        Assert.Equal(0, map.ActionCount);
        InputContextDefinition context = Assert.Single(map.Definition.Contexts);
        Assert.Equal("gameplay", context.Name);
        Assert.Empty(context.Actions);
    }

    [Fact]
    public void Create_SameDefinitionTwice_EqualContentNewLists()
    {
        InputMapDefinition definition = new Lists().Definition();

        InputMap first = InputMap.Create(definition).Value;
        InputMap second = InputMap.Create(definition).Value;

        Assert.NotSame(first, second);
        Assert.NotSame(first.Definition.Contexts, second.Definition.Contexts);
        Assert.Equal(first.ActionCount, second.ActionCount);
        Assert.Equal(first.Definition.Contexts[1].Name, second.Definition.Contexts[1].Name);
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        InputMap map = InputMap.Create(new Lists().Definition()).Value;
        _ = Exercise(map, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(map, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1000L * ("player".Length + 4 + 2 + 32), checksum);
    }

    [Theory]
    [InlineData(nameof(Lists.Contexts))]
    [InlineData(nameof(Lists.Actions))]
    [InlineData(nameof(Lists.ActionProcessors))]
    [InlineData(nameof(Lists.Bindings))]
    [InlineData(nameof(Lists.Parts))]
    [InlineData(nameof(Lists.Modifiers))]
    [InlineData(nameof(Lists.BindingProcessors))]
    public void Create_CopiesLists(string list)
    {
        Lists lists = new();
        InputMap map = InputMap.Create(lists.Definition()).Value;

        lists.Change(list);

        Lists unchanged = new();
        unchanged.AssertCopied(map.Definition);
        Assert.Equal(4, map.ActionCount);
    }

    [Theory]
    [InlineData(nameof(Lists.Contexts))]
    [InlineData(nameof(Lists.Actions))]
    [InlineData(nameof(Lists.ActionProcessors))]
    [InlineData(nameof(Lists.Bindings))]
    [InlineData(nameof(Lists.Parts))]
    [InlineData(nameof(Lists.Modifiers))]
    [InlineData(nameof(Lists.BindingProcessors))]
    public void Definition_WriteThroughListCast_Throws(string list)
    {
        InputMapDefinition definition = InputMap.Create(new Lists().Definition()).Value.Definition;
        InputContextDefinition gameplay = definition.Contexts[1];
        InputActionDefinition move = gameplay.Actions[1];
        InputBinding composite = move.Bindings[1];

        switch (list)
        {
            case nameof(Lists.Contexts):
                AssertWriteThrows(definition.Contexts);
                break;
            case nameof(Lists.Actions):
                AssertWriteThrows(gameplay.Actions);
                break;
            case nameof(Lists.ActionProcessors):
                AssertWriteThrows(move.Processors);
                break;
            case nameof(Lists.Bindings):
                AssertWriteThrows(move.Bindings);
                break;
            case nameof(Lists.Parts):
                AssertWriteThrows(composite.Parts);
                break;
            case nameof(Lists.Modifiers):
                AssertWriteThrows(composite.Modifiers);
                break;
            default:
                AssertWriteThrows(composite.Processors);
                break;
        }
    }

    [Theory]
    [InlineData(nameof(Lists.Contexts))]
    [InlineData(nameof(Lists.Actions))]
    [InlineData(nameof(Lists.ActionProcessors))]
    [InlineData(nameof(Lists.Bindings))]
    [InlineData(nameof(Lists.Parts))]
    [InlineData(nameof(Lists.Modifiers))]
    [InlineData(nameof(Lists.BindingProcessors))]
    public void Definition_ListSyncRoot_IsNotAnArray(string list)
    {
        // Array.AsReadOnly's wrapper refuses a write through IList<T>, yet its SyncRoot is the array it wraps.
        InputMapDefinition definition = InputMap.Create(new Lists().Definition()).Value.Definition;
        InputActionDefinition move = definition.Contexts[1].Actions[1];
        InputBinding composite = move.Bindings[1];
        object exposed = list switch
        {
            nameof(Lists.Contexts) => definition.Contexts,
            nameof(Lists.Actions) => definition.Contexts[1].Actions,
            nameof(Lists.ActionProcessors) => move.Processors,
            nameof(Lists.Bindings) => move.Bindings,
            nameof(Lists.Parts) => composite.Parts,
            nameof(Lists.Modifiers) => composite.Modifiers,
            _ => composite.Processors,
        };

        object root = ((ICollection)exposed).SyncRoot;

        Assert.IsNotAssignableFrom<Array>(root);
    }

    [Theory]
    [InlineData("definition")]
    [InlineData("definition.Name")]
    [InlineData("definition.Contexts")]
    [InlineData("definition.Contexts[1]")]
    [InlineData("definition.Contexts[1].Name")]
    [InlineData("definition.Contexts[1].Actions")]
    [InlineData("definition.Contexts[1].Actions[1]")]
    [InlineData("definition.Contexts[1].Actions[1].Name")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings[1]")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings[1].Parts")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings[1].Modifiers")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings[1].Processors")]
    [InlineData("definition.Contexts[1].Actions[1].Processors")]
    public void Create_Nulls_Throw(string path)
    {
        InputMapDefinition? definition = path == "definition" ? null : WithNull(path);

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => InputMap.Create(definition!));

        Assert.Equal("definition", exception.ParamName);
        if (path != "definition")
        {
            Assert.Contains(path + " is null", exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("definition.Contexts[1]")]
    [InlineData("definition.Contexts[1].Actions[1].Bindings[1].Parts")]
    public void Create_NullAndBrokenRule_Throws(string path)
    {
        // A null is misuse and throws before any rule runs: here the map name is invalid as well.
        InputMapDefinition definition = WithNull(path) with { Name = "Player" };

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => InputMap.Create(definition));

        Assert.Equal("definition", exception.ParamName);
        Assert.Contains(path + " is null", exception.Message, StringComparison.Ordinal);
    }

    // The names of the first two maps make up their last bytes. The third is too large and breaks a rule, which counts first.
    [Theory]
    [InlineData("1 MiB", null)]
    [InlineData("1 MiB and a byte", "input map 'nnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnnn': 1048577 bytes of canonical JSON, expected at most 1048576")]
    [InlineData("a bad name too", "input map 'N': name 'N' doesn't match [a-z0-9][a-z0-9._-]{0,63}")]
    [InlineData("many processors", "input map 'player': 1223594 bytes of canonical JSON, expected at most 1048576")]
    public void Create_TooLargeForJson_Fails(string map, string? message)
    {
        InputMapDefinition definition = map switch
        {
            "1 MiB" => Buttons(new string('n', 33)),
            "1 MiB and a byte" => Buttons(new string('n', 34)),
            "a bad name too" => ManyProcessors() with { Name = "N" },
            _ => ManyProcessors(),
        };

        Result<InputMap> result = InputMap.Create(definition);

        if (message is null)
        {
            Assert.Equal(1_048_576, result.Value.ToJson().Length);
            Assert.Equal(result.Value.ContentHash, InputMap.FromJson(result.Value.ToJson()).Value.ContentHash);
            return;
        }

        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    [Fact]
    public void FromJson_ShortFileOfATooLargeMap_Fails()
    {
        // The two maps at the limit again, without their line breaks and spaces: no string in them has one.
        string name = new('n', 33);
        string fits = string.Concat(Encoding.UTF8.GetString(InputMap.Create(Buttons(name)).Value.ToJson()).Where(c => !char.IsWhiteSpace(c)));
        string tooLarge = fits.Replace(name, name + "n", StringComparison.Ordinal);
        Assert.InRange(tooLarge.Length, 1, 400_000);

        Assert.True(InputMap.FromJson(Encoding.UTF8.GetBytes(fits)).IsSuccess);
        EngineError error = InputMap.FromJson(Encoding.UTF8.GetBytes(tooLarge)).Error;

        Assert.Equal(ErrorKind.InvalidData, error.Kind);
        Assert.Equal($"input map '{name}n': 1048577 bytes of canonical JSON, expected at most 1048576", error.Message);
    }

    [Fact]
    public void ContentHash_IsThatOfTheCanonicalJson()
    {
        // What the note's section 9 says of it: -0 is 0, a processor has all its arguments, and which characters are escaped.
        InputMap map = InputMap.Create(new()
        {
            Name = "m",
            Contexts =
            [
                new()
                {
                    Name = "c",
                    Actions =
                    [
                        new()
                        {
                            Name = "a",
                            Kind = ActionKind.Button,
                            Bindings =
                            [
                                new()
                                {
                                    Control = InputControl.ForMouseWheelStep(AxisComponent.X, false),
                                    Modifiers = [Keycode('é'), Keycode(0x1F600), Keycode('"'), Keycode('\\')],
                                    Processors = [InputProcessor.Scale(-0f, 1f)],
                                },
                            ],
                        },
                    ],
                },
            ],
        }).Value;

        const string Canonical = """
            {
              "version": 1,
              "name": "m",
              "contexts": [
                {
                  "name": "c",
                  "actions": [
                    {
                      "name": "a",
                      "kind": "button",
                      "bindings": [
                        {
                          "control": "mouse-wheel:X\u002B",
                          "modifiers": [
                            "keycode:\u00E9",
                            "keycode:\uD83D\uDE00",
                            "keycode:\u0022",
                            "keycode:\\"
                          ],
                          "processors": [
                            {
                              "kind": "scale",
                              "x": 0,
                              "y": 1
                            }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """;
        Assert.Equal(Canonical, Encoding.UTF8.GetString(map.ToJson()));
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical)), map.ContentHash);

        static InputControl Keycode(uint code) => InputControl.ForKeycode(new(code));
    }

    // Writes the list's second element over its first through IList<T>. IsReadOnly isn't asserted: an array reports
    // true there, yet its indexer still writes.
    private static void AssertWriteThrows<T>(IReadOnlyList<T> list)
    {
        T first = list[0];
        T second = list[1];
        Assert.NotEqual(first, second);
        var writable = (IList<T>)list;

        Assert.Throws<NotSupportedException>(() => writable[0] = second);

        Assert.Equal(first, list[0]);
    }

    // Reads every member of the map that doesn't allocate, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(InputMap map, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            checksum += map.Name.Length + map.ActionCount + map.Definition.Contexts.Count + map.ContentHash.Length;
        }

        return checksum;
    }

    // A valid two-context definition with the given member set to null. Each null sits after a valid element of its
    // list, so a check that stops after the first element fails.
    private static InputMapDefinition WithNull(string path)
    {
        const string Context1 = "definition.Contexts[1]";
        const string Action1 = Context1 + ".Actions[1]";
        const string Binding1 = Action1 + ".Bindings[1]";
        InputBinding binding = path switch
        {
            Binding1 + ".Parts" => Binding() with { Parts = null! },
            Binding1 + ".Modifiers" => Binding() with { Modifiers = null! },
            Binding1 + ".Processors" => Binding() with { Processors = null! },
            _ => Binding(),
        };
        IReadOnlyList<InputBinding> bindings = path switch
        {
            Action1 + ".Bindings" => null!,
            Binding1 => [Binding(), null!],
            _ => [Binding(), binding],
        };
        InputActionDefinition action = path switch
        {
            Action1 + ".Name" => Action(null!, bindings),
            Action1 + ".Processors" => Action("fire", bindings) with { Processors = null! },
            _ => Action("fire", bindings),
        };
        IReadOnlyList<InputActionDefinition> actions = path switch
        {
            Context1 + ".Actions" => null!,
            Action1 => [Action("jump", [Binding()]), null!],
            _ => [Action("jump", [Binding()]), action],
        };
        InputContextDefinition context = new() { Name = path == Context1 + ".Name" ? null! : "gameplay", Actions = actions };
        IReadOnlyList<InputContextDefinition> contexts = path switch
        {
            "definition.Contexts" => null!,
            Context1 => [new() { Name = "menu" }, null!],
            _ => [new() { Name = "menu" }, context],
        };
        return new() { Name = path == "definition.Name" ? null! : "player", Contexts = contexts };
    }

    // 952 buttons on the key W. With a name of 33 characters, the canonical JSON is 1 MiB to the byte, as worked out outside
    // the engine.
    private static InputMapDefinition Buttons(string name)
    {
        InputBinding binding = new() { Control = InputControl.ForKey(Scancode.W) };
        return new()
        {
            Name = name,
            Contexts = [new() { Name = "c", Actions = [.. Enumerable.Range(0, 951).Select(i => Button($"a{i}", 16)), Button("z", 7)] }],
        };

        InputActionDefinition Button(string action, int bindings) =>
            new() { Name = action, Kind = ActionKind.Button, Bindings = [.. Enumerable.Repeat(binding, bindings)] };
    }

    // Only 64 actions, of about 18 KB each.
    private static InputMapDefinition ManyProcessors()
    {
        InputBinding binding = new()
        {
            Control = InputControl.ForMouseWheel(AxisComponent.Y),
            Processors = [.. Enumerable.Repeat(InputProcessor.Deadzone(0f, 1f), 8)],
        };
        return new()
        {
            Name = "player",
            Contexts =
            [
                new()
                {
                    Name = "c",
                    Actions =
                    [
                        .. Enumerable.Range(0, 64).Select(i => new InputActionDefinition
                        {
                            Name = $"a{i}",
                            Kind = ActionKind.Axis1D,
                            Bindings = [.. Enumerable.Repeat(binding, 16)],
                        }),
                    ],
                },
            ],
        };
    }

    private static InputBinding Binding() => new()
    {
        Composite = CompositeKind.Axis1D,
        Parts = [new(CompositePart.Negative, _minus), new(CompositePart.Positive, _plus)],
        Modifiers = [_shift],
        Processors = [InputProcessor.Scale(2f, 1f)],
    };

    private static InputActionDefinition Action(string name, IReadOnlyList<InputBinding> bindings) =>
        new() { Name = name, Kind = ActionKind.Axis1D, Bindings = bindings };

    // A definition whose every list is a List<T> the test changes after the map is created, and whose every other
    // property differs from its default, so a copy that drops one shows.
    private sealed class Lists
    {
        public List<InputContextDefinition> Contexts { get; } = [];

        public List<InputActionDefinition> Actions { get; } = [];

        public List<InputProcessor> ActionProcessors { get; } = [InputProcessor.Deadzone(0.1f, 0.9f), InputProcessor.Normalize()];

        public List<InputBinding> Bindings { get; } = [];

        public List<CompositeControl> Parts { get; } = [new(CompositePart.Negative, _minus), new(CompositePart.Positive, _plus)];

        public List<InputControl> Modifiers { get; } = [_shift, _ctrl];

        public List<InputProcessor> BindingProcessors { get; } = [InputProcessor.Scale(2f, 3f), InputProcessor.Invert(true, false)];

        public InputMapDefinition Definition()
        {
            Bindings.Add(new() { Control = _space, Modifiers = [_ctrl] });
            Bindings.Add(new()
            {
                Composite = CompositeKind.Axis1D,
                Parts = Parts,
                Modifiers = Modifiers,
                Processors = BindingProcessors,
            });
            Actions.Add(new() { Name = "jump", Kind = ActionKind.Button, KeyRepeat = true });
            Actions.Add(new()
            {
                Name = "move",
                Kind = ActionKind.Axis1D,
                Bindings = Bindings,
                Processors = ActionProcessors,
                PassThrough = true,
                PressThreshold = 0.25f,
            });
            Contexts.Add(new()
            {
                Name = "menu",
                Actions = [new() { Name = "back", Kind = ActionKind.Button }, new() { Name = "select", Kind = ActionKind.Button }],
            });
            Contexts.Add(new() { Name = "gameplay", Actions = Actions, TextEntry = true, BlocksLowerContexts = true });
            return new() { Name = "player", Contexts = Contexts };
        }

        public void Change(string list)
        {
            switch (list)
            {
                case nameof(Contexts):
                    Contexts.Clear();
                    break;
                case nameof(Actions):
                    Actions[1] = Actions[0];
                    Actions.Add(new() { Name = "extra", Kind = ActionKind.Button });
                    break;
                case nameof(ActionProcessors):
                    ActionProcessors.Reverse();
                    ActionProcessors.Add(InputProcessor.Normalize());
                    break;
                case nameof(Bindings):
                    Bindings.RemoveAt(1);
                    break;
                case nameof(Parts):
                    Parts.Reverse();
                    Parts.Add(new(CompositePart.Up, _space));
                    break;
                case nameof(Modifiers):
                    Modifiers.Clear();
                    break;
                default:
                    BindingProcessors[0] = InputProcessor.Normalize();
                    break;
            }
        }

        // Asserts a map's definition holds what Definition built, item by item, in lists other than this instance's.
        public void AssertCopied(InputMapDefinition copy)
        {
            Assert.Equal("player", copy.Name);
            Assert.NotSame(Contexts, copy.Contexts);
            Assert.Equal(2, copy.Contexts.Count);

            InputContextDefinition menu = copy.Contexts[0];
            Assert.Equal("menu", menu.Name);
            Assert.Equal(["back", "select"], [menu.Actions[0].Name, menu.Actions[1].Name]);
            Assert.False(menu.TextEntry);
            Assert.False(menu.BlocksLowerContexts);

            InputContextDefinition gameplay = copy.Contexts[1];
            Assert.Equal("gameplay", gameplay.Name);
            Assert.True(gameplay.TextEntry);
            Assert.True(gameplay.BlocksLowerContexts);
            Assert.NotSame(Actions, gameplay.Actions);
            Assert.Equal(2, gameplay.Actions.Count);
            Assert.Equal("jump", gameplay.Actions[0].Name);
            Assert.Equal(ActionKind.Button, gameplay.Actions[0].Kind);
            Assert.True(gameplay.Actions[0].KeyRepeat);

            InputActionDefinition move = gameplay.Actions[1];
            Assert.Equal("move", move.Name);
            Assert.Equal(ActionKind.Axis1D, move.Kind);
            Assert.True(move.PassThrough);
            Assert.Equal(0.25f, move.PressThreshold);
            Assert.False(move.KeyRepeat);
            Assert.NotSame(ActionProcessors, move.Processors);
            Assert.Equal([InputProcessor.Deadzone(0.1f, 0.9f), InputProcessor.Normalize()], move.Processors);
            Assert.NotSame(Bindings, move.Bindings);
            Assert.Equal(2, move.Bindings.Count);

            InputBinding simple = move.Bindings[0];
            Assert.Equal(_space, simple.Control);
            Assert.Equal(CompositeKind.None, simple.Composite);
            Assert.Equal([_ctrl], simple.Modifiers);

            InputBinding composite = move.Bindings[1];
            Assert.Equal(default, composite.Control);
            Assert.Equal(CompositeKind.Axis1D, composite.Composite);
            Assert.NotSame(Parts, composite.Parts);
            Assert.Equal([new(CompositePart.Negative, _minus), new(CompositePart.Positive, _plus)], composite.Parts);
            Assert.NotSame(Modifiers, composite.Modifiers);
            Assert.Equal([_shift, _ctrl], composite.Modifiers);
            Assert.NotSame(BindingProcessors, composite.Processors);
            Assert.Equal([InputProcessor.Scale(2f, 3f), InputProcessor.Invert(true, false)], composite.Processors);
        }
    }
}
