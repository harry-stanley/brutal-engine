using System;
using System.Collections.Generic;
using System.Linq;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class InputServiceTests
{
    [Fact]
    public void SetMap_KeepsEveryId()
    {
        InputMap first = Map("first", _onFoot, _driving);
        InputMap second = Map(
            "second",
            [("steer", ActionKind.Axis1D), ("crouch", ActionKind.Button)],
            [("jump", ActionKind.Button), ("lean", ActionKind.Axis1D), ("move", ActionKind.Axis2D)]);
        InputService service = new(new() { Map = first });
        var ids = _onFoot.Concat(_driving).ToDictionary(a => a.Name, a => Get(service, a.Kind, a.Name));

        // Reorders steer, jump and move, adds crouch and lean, and drops look, throttle and horn.
        service.SetMap(second);

        Assert.Same(second, service.Map);
        AssertHasIds(service, ids);
        ids.Add("crouch", service.GetButton("crouch").Id);
        ids.Add("lean", service.GetAxis1D("lean").Id);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], ids.Values.Select(id => (int)id.Slot));

        // The same map again, then the first one: look, throttle and horn come back, crouch and lean are dropped.
        service.SetMap(second);
        AssertHasIds(service, ids);
        service.SetMap(first);

        Assert.Same(first, service.Map);
        AssertHasIds(service, ids);
    }

    [Fact]
    public void SetMap_Null_ThrowsAndKeepsMap()
    {
        InputService service = Player();
        InputMap map = service.Map;

        Assert.Equal("map", Assert.Throws<ArgumentNullException>(() => service.SetMap(null!)).ParamName);

        Assert.Same(map, service.Map);
    }

    // Maps of up to 10 of 12 names, in any order over two contexts, where one name in 20 has another kind than usual. The
    // model is the id each name had when it was first seen.
    [Fact]
    public void SetMap_RandomSequences_KeepIds()
    {
        Gen<(int Name, int Other)[]> genActions = Gen.Select(Gen.Int[0, 11], Gen.Int[0, 19]).Array[0, 10];
        var genMap = Gen.Select(genActions, Gen.Int[0, 10], (picks, cut) =>
        {
            (string, ActionKind)[] actions =
                [.. picks.DistinctBy(p => p.Name).Select(p => ($"action{p.Name}", (ActionKind)((p.Name + (p.Other == 0 ? 1 : 0)) % 3)))];
            return Map("random", [.. actions.Take(cut)], [.. actions.Skip(cut)]);
        });

        genMap.Array[1, 8].Sample(maps =>
        {
            InputService service = new(new() { Map = maps[0] });
            InputMap current = maps[0];
            Dictionary<string, ActionId> model = [];
            foreach (InputMap map in maps)
            {
                InputActionDefinition[] actions = [.. map.Definition.Contexts.SelectMany(c => c.Actions)];
                bool refused = actions.Any(a => model.TryGetValue(a.Name, out ActionId id) && id.Kind != a.Kind);
                if (refused)
                {
                    _ = Assert.Throws<InvalidOperationException>(() => service.SetMap(map));
                }
                else
                {
                    service.SetMap(map);
                    current = map;
                    foreach (InputActionDefinition action in actions.Where(a => !model.ContainsKey(a.Name)))
                    {
                        ActionId id = Get(service, action.Kind, action.Name);
                        Assert.DoesNotContain(id, model.Values);
                        model.Add(action.Name, id);
                    }
                }

                Assert.Same(current, service.Map);
                AssertHasIds(service, model);
                string[] unseen = [.. Enumerable.Range(0, 12).Select(i => $"action{i}").Except(model.Keys)];
                Assert.All(unseen, name => Assert.False(service.TryGetAction(name, out _)));
            }
        });
    }

    [Fact]
    public void SetMap_KindChanged_ThrowsAndChangesNothing()
    {
        InputMap first = Map("first", _onFoot);
        InputService service = new(new() { Map = first });
        Dictionary<string, ActionId> ids = _onFoot.ToDictionary(a => a.Name, a => Get(service, a.Kind, a.Name));

        // The changed kind comes after two new names and before a third.
        InputMap changed = Map(
            "changed",
            [("crouch", ActionKind.Button), ("jump", ActionKind.Button), ("lean", ActionKind.Axis1D)],
            [("move", ActionKind.Axis1D), ("horn", ActionKind.Button)]);
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => service.SetMap(changed));

        Assert.Equal(
            "Input map 'changed': action 'move' is of kind Axis1D, but an earlier map of the service has it as Axis2D, the kind its ids keep.",
            e.Message);
        Assert.Same(first, service.Map);
        AssertHasIds(service, ids);
        Assert.All(["crouch", "lean", "horn"], name => Assert.False(service.TryGetAction(name, out _)));

        // The refused map's names are still free: lean gets the next slot, with another kind.
        InputMap good = Map("good", [("lean", ActionKind.Axis2D)]);
        service.SetMap(good);
        Assert.Same(good, service.Map);
        Assert.Equal(3, service.GetAxis2D("lean").Id.Slot);

        // The current map lacks jump, but its kind still holds.
        InputMap back = Map("back", [("jump", ActionKind.Axis2D)]);
        Assert.Contains("'jump'", Assert.Throws<InvalidOperationException>(() => service.SetMap(back)).Message, StringComparison.Ordinal);
        AssertHasIds(service, ids);
    }

    [Fact]
    public void SetMap_TooManyNames_ThrowsAndChangesNothing()
    {
        // 15 maps of 4,096 names and one of 4,095: 65,535 names, one short of full.
        InputService service = new(new() { Map = Numbered(0, 4096) });
        for (int first = 4096; first < 65_535; first += 4096)
        {
            service.SetMap(Numbered(first, Math.Min(4096, 65_535 - first)));
        }

        InputMap last = service.Map;
        AssertRefused(Map("two", [("y", ActionKind.Button), ("z", ActionKind.Axis1D)]), "z", last);
        Assert.False(service.TryGetAction("y", out _));

        // Names the service has don't count again, so a map with one new name fits.
        InputMap full = Map("full", [("n0", ActionKind.Button), ("y", ActionKind.Axis2D), ("n65534", ActionKind.Button)]);
        service.SetMap(full);
        ActionId y = service.GetAxis2D("y").Id;
        Assert.Equal(65_535, y.Slot);
        AssertRefused(Map("one", [("n0", ActionKind.Button), ("z", ActionKind.Axis1D)]), "z", full);

        // The full service still finds every name, and takes a map without a new one.
        service.SetMap(last);
        Assert.Same(last, service.Map);
        AssertHasIds(service, new() { ["y"] = y });
        Assert.All(Enumerable.Range(0, 65_535), i => Assert.Equal(i, service.GetButton($"n{i}").Id.Slot));
        Assert.Equal("n65534", service.GetName(service.GetButton("n65534").Id));

        void AssertRefused(InputMap map, string name, InputMap current)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => service.SetMap(map));
            Assert.Contains($"map '{map.Name}': action '{name}' would be the service's 65,537th", e.Message, StringComparison.Ordinal);
            Assert.Same(current, service.Map);
            Assert.False(service.TryGetAction(name, out _));
        }
    }

    private static InputMap Numbered(int first, int count) =>
        Map($"from-{first}", [.. Enumerable.Range(first, count).Select(i => ($"n{i}", ActionKind.Button))]);

    // Each name still resolves to its id, by its typed lookup too, and each id to its name.
    private static void AssertHasIds(InputService service, Dictionary<string, ActionId> ids)
    {
        foreach ((string name, ActionId id) in ids)
        {
            Assert.Equal(id, Get(service, id.Kind, name));
            Assert.True(service.TryGetAction(name, out ActionId action));
            Assert.Equal(id, action);
            Assert.Equal(name, service.GetName(id));
        }
    }

    private static object? Rebase(InputService service)
    {
        service.Rebase();
        return null;
    }

    private static object? SetMap(InputService service, InputMap map)
    {
        service.SetMap(map);
        return null;
    }
}
