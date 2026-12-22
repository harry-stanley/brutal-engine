using System;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class KeyRepeatTests
{
    /// <summary>The bindings of an action with KeyRepeat, then its frames, each with what it reads after it.</summary>
    public static TheoryData<string[], string[]> Cases => new()
    {
        { ["key:Down"], ["+Down", "held +1", "~Down", "held +1", "~Down ~Down", "held +2", "", "held", "-Down", "idle -"] },
        { ["key:Down"], ["+Down ~Down -Down", "idle +2 -", "~Down", "idle", "+Down", "held +1"] },
        { ["key:Down"], ["+Down +Up", "held +1", "~Up", "held"] },

        // By the keycode of the press, whatever the repeat reports.
        { ["keycode:w"], ["+W/w", "held +1", "~W/w", "held +1", "~W/z", "held +1"] },
        { ["keycode:w"], ["+W/z", "idle", "~W/w", "idle"] },

        // Two bindings with the key, and one that names it twice.
        { ["key:W", "keycode:w"], ["+W/w", "held +1", "~W/w", "held +1"] },
        { ["key:W", "key:W"], ["+W", "held +1", "~W", "held +1"] },
        { ["key:W key:W"], ["+W", "held +1", "~W", "held +1"] },

        // With its modifier only, and never for the modifier.
        { ["key:Lctrl key:S"], ["+S", "idle", "~S", "idle", "+Lctrl", "held +1", "~S", "held +1", "~Lctrl", "held", "-Lctrl ~S", "idle -"] },
        { ["key:Return", "key:Lctrl key:S"], ["+Return +S", "held +1", "~S", "held", "~Return", "held +1"] },

        // A key that wouldn't press the action by itself.
        { ["key:Up", "key:W scale=0.25,1"], ["+Up +W", "held +1", "~W", "held", "~Up", "held +1", "-Up ~W", "idle 0.25 -"] },
        { ["mouse:Left", "key:W"], ["+W", "held +1", "~W", "held +1"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Repeats_AddPresses(string[] bindings, string[] framesAndReads) =>
        new ButtonRig(Map(Button("menu", bindings) with { KeyRepeat = true })).AssertFrames("menu", framesAndReads);

    [Fact]
    public void Repeats_OnlyForActionsThatAskForThem()
    {
        InputActionDefinition once = Button("once", "key:Down");
        ButtonRig rig = new(Map(once, once with { Name = "menu", KeyRepeat = true }, once with { Name = "list", KeyRepeat = true }));

        rig.Frame("+Down");
        rig.Frame("~Down");

        Assert.Equal(("held", "held +1", "held +1"), (rig["once"], rig["menu"], rig["list"]));
    }

    // Masked by a new map, or released by the service: the OS goes on repeating the key.
    [Fact]
    public void Repeats_OfAKeyThatDoesNotCount_AddNothing()
    {
        InputMap map = Map(Button("menu", "key:Down", "keycode:s") with { KeyRepeat = true });
        ButtonRig rig = new(map);
        rig.Frame("+Down/s");

        rig.Service.SetMap(map);
        rig.AssertFrames("menu", "~Down/s", "idle", "-Down +Down/s ~Down/s", "held +2");

        rig.Frame(new InputBatch().In(new(1)).Add(PlatformEventKind.WindowRestored).Down(Scancode.Down, 's', isRepeat: true));
        Assert.Equal("idle -", rig["menu"]);
    }

    [Fact]
    public void RepeatsAndNotches_DoNotAllocate()
    {
        ButtonRig rig = new(Map(Button("menu", "key:Down", "keycode:s", "mouse-wheel:Y-") with { KeyRepeat = true }, Button("zoom", "mouse-wheel:X+")));
        ButtonAction menu = rig.Service.GetButton("menu");
        ButtonAction zoom = rig.Service.GetButton("zoom");
        InputBatch batch = Keys("+Down/s ~Down/s ~Down/s -Down").Wheel(0.5f, -3).Wheel(0.5f, 0.25f);
        _ = Exercise(1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // One press, two repeats and three notches for the first, and one notch from two halves for the second.
        Assert.Equal(1000 * ((6 * 10) + 1), checksum);

        long Exercise(int frames)
        {
            long sum = 0;
            for (int i = 0; i < frames; i++)
            {
                rig.Service.BeginFrame(batch.Events, TimeSpan.Zero);
                sum += (rig.Service.Frame.GetPressCount(menu) * 10) + rig.Service.Frame.GetPressCount(zoom);
            }

            return sum;
        }
    }
}
