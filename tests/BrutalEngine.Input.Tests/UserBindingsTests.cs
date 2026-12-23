using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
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

    [Fact]
    public void ReadFromSeveralThreads()
    {
        const int Threads = 8;
        var timeout = TimeSpan.FromSeconds(30);
        BindingOverride[] expected = [.. Enumerable.Range(0, 100).Select(i => new BindingOverride("jump", i, CompositePart.None, default))];
        UserBindings bindings = new("player", [.. expected.Select(item => new UserBindingsEntry(item, null))]);
        byte[] json = bindings.ToJson();
        ConcurrentQueue<Exception> failures = [];
        using Barrier start = new(Threads);
        Thread[] threads = [.. Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
        {
            if (Record.Exception(Read) is { } failure)
            {
                failures.Enqueue(failure);
            }
        }))];

        Array.ForEach(threads, thread => thread.Start());

        Assert.All(threads, thread => Assert.True(thread.Join(timeout)));
        Assert.Empty(failures);

        void Read()
        {
            Assert.True(start.SignalAndWait(timeout));
            for (int i = 0; i < 200; i++)
            {
                // A new array on each call, which the caller may change.
                byte[] written = bindings.ToJson();
                Assert.Equal(json, written);
                Assert.NotSame(json, written);
                Array.Clear(written);
                Assert.Equal("player", bindings.MapName);
                Assert.Equal(expected, bindings.Overrides);
            }
        }
    }
}
