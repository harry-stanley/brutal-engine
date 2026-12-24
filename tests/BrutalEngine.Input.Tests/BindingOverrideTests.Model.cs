using System;
using System.Collections.Generic;
using System.Linq;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class BindingOverrideTests
{
    // An action of each kind. From map to map it has other controls, modifiers, composites and numbers of bindings, or is missing.
    private static readonly InputMap[] _maps =
    [
        Parse("game: fire key:Space or key:Lctrl key:S; steer mouse-wheel:Y; move axis2d=key:W,key:S,key:A,key:D or vector2=mouse-delta:X,mouse-delta:Y"),
        Parse("game: fire key:Up; move vector2=mouse-position:X,mouse-position:Y"),
        Parse("menu: ok key:Return | game: steer axis1d=key:A,key:D or mouse-delta:X; fire key:W key:J or key:K or key:L"),
        Parse("game: steer mouse-position:X or axis1d=key:A,key:D; move vector2=mouse-wheel:X,mouse-wheel:Y or axis2d=key:W,key:S,key:A,key:D"),
    ];

    // Changes, resets and other maps. The model has the changes by slot, puts them on the map's own bindings, and has the rules
    // for a slot and its control in its own words.
    [Fact]
    public void RandomChanges_MatchModel()
    {
        string[] slots =
        [
            "fire 0", "fire 1", "fire 2", "fire 3", "steer 0", "steer 1", "steer 2", "steer 0 Negative", "steer 0 Positive", "steer 1 Negative",
            "move 0", "move 0 Up", "move 0 X", "move 1 Up", "move 1 X", "move 1 Y", "move 2",
        ];
        string[] controls = ["key:W", "key:Lctrl", "mouse:Left", "mouse-wheel:Y", "mouse-delta:X", "mouse-position:Y", "none"];
        (int refused, int kept, int added, int gaps, int dropped) = (0, 0, 0, 0, 0);

        Gen.Select(Gen.Int[0, 11], Gen.Int[0, slots.Length - 1], Gen.Int[0, controls.Length - 1], Gen.Int[0, _maps.Length - 1]).Array[1, 30].Sample(calls =>
        {
            RecordingSink sink = new();
            ButtonRig rig = new(_maps[0], sink: sink);
            InputActionDefinition[] map = ActionsOf(_maps[0].Definition);
            Dictionary<(string Action, int Binding, string Part), string> changes = [];
            int lines = 0;
            foreach ((int kind, int slot, int control, int next) in calls)
            {
                string[] words = [.. slots[slot].Split(' '), "None"];
                (string Action, int Binding, string Part) key = (words[0], words[1][0] - '0', words[2]);
                if (kind < 6)
                {
                    if (Has(key) && Takes(key, controls[control]))
                    {
                        rig.Call($"set {slots[slot]} {controls[control]}");
                        changes[key] = controls[control];
                    }
                    else
                    {
                        _ = Assert.Throws<ArgumentException>(() => rig.Call($"set {slots[slot]} {controls[control]}"));
                        refused++;
                    }
                }
                else if (kind < 9)
                {
                    if (Has(key))
                    {
                        rig.Call($"reset {slots[slot]}");
                        _ = changes.Remove(key);
                    }
                    else
                    {
                        _ = Assert.Throws<ArgumentException>(() => rig.Call($"reset {slots[slot]}"));
                    }
                }
                else if (kind == 9 && control == 0)
                {
                    rig.Call("reset");
                    changes.Clear();
                }
                else
                {
                    rig.Service.SetMap(_maps[next]);
                    map = ActionsOf(_maps[next].Definition);
                    int before = changes.Count;
                    changes = changes.Where(change => Takes(change.Key, change.Value)).ToDictionary();
                    kept += changes.Count;
                    added += changes.Keys.Count(change => change.Binding >= Own(change.Action)!.Bindings.Count);
                    dropped += before - changes.Count;
                    lines += before > changes.Count ? 1 : 0;
                }

                string[] expected = [.. map.SelectMany(action => Enumerable.Range(0, CountOf(action)).SelectMany(i => Lines(action, i, changes)))];
                Assert.Equal(expected, ActionsOf(rig.Service.Bindings).SelectMany(action => Enumerable.Range(0, action.Bindings.Count).SelectMany(i => Lines(action, i, []))));
                Assert.Equal(lines, sink.Entries.Count);
                gaps += map.Count(action => Enumerable.Range(action.Bindings.Count, CountOf(action) - action.Bindings.Count).Any(i => !changes.ContainsKey((action.Name, i, "None"))));
            }

            InputActionDefinition? Own(string action) => map.FirstOrDefault(own => own.Name == action);

            int CountOf(InputActionDefinition action) =>
                Math.Max(action.Bindings.Count, changes.Keys.Where(change => change.Action == action.Name).Select(change => change.Binding + 1).DefaultIfEmpty().Max());

            // A binding in use or the next one to add, and a part of it.
            bool Has((string Action, int Binding, string Part) slot) =>
                Own(slot.Action) is { } own && slot.Binding < CountOf(own) + (own.Kind == ActionKind.Axis2D ? 0 : 1) && PartsOf(own, slot.Binding).Any(part => part.Name == slot.Part);

            // Whether a change fits the map, at any index.
            bool Takes((string Action, int Binding, string Part) slot, string control)
            {
                if (Own(slot.Action) is not { } own || (own.Kind == ActionKind.Axis2D && slot.Binding >= own.Bindings.Count))
                {
                    return false;
                }

                (string? part, string? before) = PartsOf(own, slot.Binding).FirstOrDefault(part => part.Name == slot.Part);
                bool isModifier = slot.Binding < own.Bindings.Count && own.Bindings[slot.Binding].Modifiers.Any(modifier => modifier.ToString() == control);
                bool takesAll = own.Kind == ActionKind.Axis1D && part == "None";
                string sort = part is "X" or "Y" ? SortOf(before!) : "button";
                return part is not null && !isModifier && (control == "none" || takesAll || SortOf(control) == sort);
            }
        }, iter: 2000, threads: 1);

        Assert.True(
            Math.Min(Math.Min(refused, kept), Math.Min(Math.Min(added, gaps), dropped)) > 500,
            $"{refused} refused, {kept} kept by a map, {added} of them past its bindings, {gaps} gaps, {dropped} dropped");
    }

    private static InputActionDefinition[] ActionsOf(InputMapDefinition map) => [.. map.Contexts.SelectMany(context => context.Actions)];

    private static (string Name, string Control)[] PartsOf(InputActionDefinition action, int binding) =>
        binding >= action.Bindings.Count ? [("None", "none")]
        : action.Bindings[binding].Composite == CompositeKind.None ? [("None", action.Bindings[binding].Control.ToString())]
        : [.. action.Bindings[binding].Parts.Select(part => (part.Part.ToString(), part.Control.ToString()))];

    // The slots of a binding, each with its control, or with the change's.
    private static IEnumerable<string> Lines(InputActionDefinition action, int binding, Dictionary<(string, int, string), string> changes)
    {
        string modifiers = binding < action.Bindings.Count ? string.Join(' ', action.Bindings[binding].Modifiers) : "";
        return PartsOf(action, binding)
            .Select(part => $"{action.Name} {binding} {part.Name}: {modifiers} {changes.GetValueOrDefault((action.Name, binding, part.Name), part.Control)}");
    }

    private static string SortOf(string control) =>
        control.StartsWith("mouse-position:", StringComparison.Ordinal) ? "place" : control.StartsWith("mouse-", StringComparison.Ordinal) ? "amount" : "button";
}
