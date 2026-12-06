using System.Collections.Generic;
using Brutal.ImGuiApi;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class KeyInputTests
{
    // Each modifier bit on its own (both sides), mixed sides, and the bits that aren't ImGui modifiers (locks, mode,
    // level 5): the ImGui modifiers they must set, in ImGui's order Ctrl, Shift, Alt, Super.
    public static TheoryData<KeyModifiers, bool, bool, bool, bool> ModifierRows => new()
    {
        { KeyModifiers.LeftControl, true, false, false, false },
        { KeyModifiers.RightControl, true, false, false, false },
        { KeyModifiers.LeftShift, false, true, false, false },
        { KeyModifiers.RightShift, false, true, false, false },
        { KeyModifiers.LeftAlt, false, false, true, false },
        { KeyModifiers.RightAlt, false, false, true, false },
        { KeyModifiers.LeftGui, false, false, false, true },
        { KeyModifiers.RightGui, false, false, false, true },
        { KeyModifiers.LeftControl | KeyModifiers.RightShift | KeyModifiers.LeftAlt | KeyModifiers.RightGui, true, true, true, true },
        { KeyModifiers.RightControl | KeyModifiers.LeftShift | KeyModifiers.RightAlt | KeyModifiers.LeftGui, true, true, true, true },
        { KeyModifiers.Num | KeyModifiers.Caps | KeyModifiers.Scroll | KeyModifiers.Mode | KeyModifiers.Level5, false, false, false, false },
    };

    [Theory]
    [MemberData(nameof(ModifierRows))]
    public void Modifiers_SentBeforeKey(KeyModifiers modifiers, bool ctrl, bool shift, bool alt, bool super)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.EnqueueKey(true, Scancode.C, new Keycode('c'), modifiers);
        fixture.Frame(overlay);

        // ImGui queues only modifiers that change, so the held ones come first, in order, then the key.
        Assert.Equal(Expected(ctrl, shift, alt, super, down: true), OverlayFixture.KeyTrail(overlay));
        Assert.Equal((ctrl, shift, alt, super), Modifiers(overlay));
        Assert.True(OverlayFixture.IsKeyDown(overlay, ImGuiKey.C));

        // The release with nothing held: the modifiers go up first, then the key.
        fixture.EnqueueKey(false, Scancode.C, new Keycode('c'));
        fixture.Frame(overlay);

        Assert.Equal(Expected(ctrl, shift, alt, super, down: false), OverlayFixture.KeyTrail(overlay));
        Assert.Equal((false, false, false, false), Modifiers(overlay));
        Assert.False(OverlayFixture.IsKeyDown(overlay, ImGuiKey.C));
    }

    [Theory]
    [MemberData(nameof(ModifierRows))]
    public void Release_ModifiersStillHeld_SendsOnlyTheKey(KeyModifiers modifiers, bool ctrl, bool shift, bool alt, bool super)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.EnqueueKey(true, Scancode.C, new Keycode('c'), modifiers);
        fixture.Frame(overlay);

        // C goes up while the same modifiers stay held: no modifier changes, so only the key is queued.
        fixture.EnqueueKey(false, Scancode.C, new Keycode('c'), modifiers);
        fixture.Frame(overlay);

        Assert.Equal([(ImGuiKey.C, false)], OverlayFixture.KeyTrail(overlay));
        Assert.Equal((ctrl, shift, alt, super), Modifiers(overlay));
        Assert.False(OverlayFixture.IsKeyDown(overlay, ImGuiKey.C));
    }

    [Fact]
    public void Modifiers_ComeFromEachEventNotTheKey()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        // Shift goes down as its own key, then a letter arrives with Control only: ImGui follows each event's modifiers.
        fixture.EnqueueKey(true, Scancode.Lshift, Keycode.FromScancode(Scancode.Lshift), KeyModifiers.LeftShift);
        fixture.Frame(overlay);
        fixture.EnqueueKey(true, Scancode.V, new Keycode('v'), KeyModifiers.LeftControl);
        fixture.Frame(overlay);

        Assert.Equal([(ImGuiKey.Mod_Ctrl, true), (ImGuiKey.Mod_Shift, false), (ImGuiKey.V, true)], OverlayFixture.KeyTrail(overlay));
        Assert.Equal((true, false, false, false), Modifiers(overlay));
        Assert.Equal([ImGuiKey.LeftShift, ImGuiKey.V], OverlayFixture.KeysDown(overlay));
    }

    [Fact]
    public void Repeat_IsPassedOn()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        // The first press happened in a batch the overlay never saw, so the repeat is the first ImGui hears of the key.
        fixture.EnqueueKey(true, Scancode.Down, Keycode.FromScancode(Scancode.Down), KeyModifiers.LeftAlt, repeat: true);
        fixture.Frame(overlay);

        Assert.Equal([(ImGuiKey.Mod_Alt, true), (ImGuiKey.DownArrow, true)], OverlayFixture.KeyTrail(overlay));
        Assert.True(OverlayFixture.IsKeyDown(overlay, ImGuiKey.DownArrow));
    }

    [Theory]
    [InlineData(Scancode.N2, 0xE9u)]
    [InlineData(Scancode.Mute, 0x4000007Fu)]
    [InlineData(Scancode.Unknown, 0u)]
    public void UnmappedKey_IsSkipped(Scancode scancode, uint keycode)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.EnqueueKey(true, Scancode.F5, Keycode.FromScancode(Scancode.F5));
        fixture.Frame(overlay);

        // The modifiers are still sent (Shift changes), the key isn't: only F5, pressed before, stays down.
        fixture.EnqueueKey(true, scancode, new Keycode(keycode), KeyModifiers.RightShift);
        fixture.Frame(overlay);

        Assert.Equal([(ImGuiKey.Mod_Shift, true)], OverlayFixture.KeyTrail(overlay));
        Assert.Equal([ImGuiKey.F5], OverlayFixture.KeysDown(overlay));

        fixture.EnqueueKey(false, scancode, new Keycode(keycode));
        fixture.Frame(overlay);

        Assert.Equal([(ImGuiKey.Mod_Shift, false)], OverlayFixture.KeyTrail(overlay));
        Assert.Equal([ImGuiKey.F5], OverlayFixture.KeysDown(overlay));
    }

    private static (ImGuiKey, bool)[] Expected(bool ctrl, bool shift, bool alt, bool super, bool down)
    {
        var trail = new List<(ImGuiKey, bool)>();
        foreach ((bool held, ImGuiKey key) in ((bool, ImGuiKey)[])[(ctrl, ImGuiKey.Mod_Ctrl), (shift, ImGuiKey.Mod_Shift), (alt, ImGuiKey.Mod_Alt), (super, ImGuiKey.Mod_Super)])
        {
            if (held)
            {
                trail.Add((key, down));
            }
        }

        trail.Add((ImGuiKey.C, down));
        return [.. trail];
    }

    private static (bool Ctrl, bool Shift, bool Alt, bool Super) Modifiers(Overlay overlay) =>
        OverlayFixture.ReadIO(overlay, io => ((bool)io.KeyCtrl, (bool)io.KeyShift, (bool)io.KeyAlt, (bool)io.KeySuper));
}
