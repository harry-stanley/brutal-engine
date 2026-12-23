using System;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class InputContextIdTests
{
    private static readonly InputMap _map = MapOf(Context("game"), Context("menu"));

    [Fact]
    public void Ids_IdentifyOneContextOfOneService()
    {
        InputService service = new ButtonRig(_map).Service;
        InputContextId game = service.GetContext("game");

        Assert.Equal((true, false), (default(InputContextId).IsDefault, game.IsDefault));
        Assert.Equal((0, 1), (game.Slot, service.GetContext("menu").Slot));
        Assert.Equal(game, service.GetContext("game"));
        Assert.NotEqual(game, service.GetContext("menu"));
        Assert.NotEqual(game, new ButtonRig(_map).Service.GetContext("game"));
        Assert.Equal("menu", service.GetName(service.GetContext("menu")));
    }

    [Theory]
    [InlineData("hub", "Input map 'map' has no context 'hub'.")]
    [InlineData("Menu", "Input map 'map' has no context 'Menu'.")]
    [InlineData("", "Input map 'map' has no context ''.")]
    [InlineData("a\nb", "Input map 'map' has no context 'a\\u000Ab'.")]
    [InlineData(null, "null")]
    public void GetContext_Unknown_Throws(string? name, string message)
    {
        ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => new ButtonRig(_map).Service.GetContext(name!));

        Assert.Equal((name is null ? typeof(ArgumentNullException) : typeof(ArgumentException), "name"), (e.GetType(), e.ParamName));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GetName_DefaultOrForeignId_Throws()
    {
        InputService service = new ButtonRig(_map).Service;
        InputContextId foreign = new ButtonRig(_map).Service.GetContext("menu");

        ArgumentException noContext = Assert.Throws<ArgumentException>(() => service.GetName(default(InputContextId)));
        ArgumentException notOurs = Assert.Throws<ArgumentException>(() => service.GetName(foreign));

        Assert.Equal(("context", "context"), (noContext.ParamName, notOurs.ParamName));
        Assert.Contains("default(InputContextId), which identifies no context", noContext.Message, StringComparison.Ordinal);
        Assert.Contains("given out by another input service", notOurs.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SetMap_TooManyContexts_ThrowsAndChangesNothing()
    {
        // 1,023 maps of 64 contexts and one of 63: 65,535 names, one short of full.
        InputService service = new ButtonRig(Numbered(0, 64)).Service;
        for (int first = 64; first < 65_535; first += 64)
        {
            service.SetMap(Numbered(first, Math.Min(64, 65_535 - first)));
        }

        InputMap last = service.Map;
        AssertRefused(Numbers("y", "z"));

        // Names the service has don't count again, so a map with one new name fits.
        service.SetMap(Numbers("n0", "y"));
        Assert.Equal((65_535, "y"), (service.GetContext("y").Slot, service.GetName(service.GetContext("y"))));
        Assert.Equal((0, 65_534), (service.GetContext("n0").Slot, service.GetContext("n65534").Slot));
        last = service.Map;
        AssertRefused(Numbers("n0", "z"));

        static InputMap Numbered(int first, int count) => Numbers([.. Enumerable.Range(first, count).Select(i => $"n{i}")]);

        static InputMap Numbers(params string[] names) => MapOf([.. names.Select(name => Context(name, Button($"{name}.fire")))]);

        void AssertRefused(InputMap map)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => service.SetMap(map));
            Assert.Contains("Input map 'map' would take the service past 65,536 different context names", e.Message, StringComparison.Ordinal);
            Assert.Same(last, service.Map);
            Assert.False(service.TryGetAction("z.fire", out _));
            _ = Assert.Throws<ArgumentException>(() => service.GetContext("z"));
        }
    }
}
