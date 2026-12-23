using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class UserBindingsTests
{
    [Fact]
    public void OverrideDefaultAndEquality()
    {
        var space = InputControl.ForKey(Scancode.Space);
        BindingOverride jump = new("jump", 1, CompositePart.Up, space);

        Assert.Equal("", default(BindingOverride).Action);
        Assert.Equal(new BindingOverride("", 0, CompositePart.None, default), default);
        Assert.Equal(new BindingOverride(null!, 0, CompositePart.None, default), default);
        Assert.Equal(default, jump with { Action = "", Binding = 0, Part = CompositePart.None, Control = default });

        // An equal name from another string, and one difference at a time.
        Assert.Equal(new BindingOverride(new string("jump"), 1, CompositePart.Up, space), jump);
        Assert.NotEqual(jump with { Action = "Jump" }, jump);
        Assert.NotEqual(jump with { Binding = 2 }, jump);
        Assert.NotEqual(jump with { Part = CompositePart.Down }, jump);
        Assert.NotEqual(jump with { Control = default }, jump);

        (string action, int binding, CompositePart part, InputControl control) = jump;
        Assert.Equal(("jump", 1, CompositePart.Up, space), (action, binding, part, control));
    }

    [Fact]
    public void Lists_AreReadOnly()
    {
        UserBindings bindings = UserBindingsJsonTests.AssertRead(
            """
            {"version": 1, "map": "player", "overrides": [
              {"action": "jump", "binding": 0, "control": null}, {"action": "fire", "binding": 0, "control": null}]}
            """);

        InputMapJsonReadTests.AssertReadOnly(bindings.Overrides);
    }
}
