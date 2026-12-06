using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Tests.Input;

/// <summary>
/// ImGui content that makes the overlay's ImGui want input: a raw window at (10, 10), 200 × 120 content units, with a
/// button or a text field, drawn through the overlay's scope in the frame the last <c>BeginFrame</c> started.
/// </summary>
internal static class Widgets
{
    /// <summary>A point inside the window and below its title bar: the mouse there hovers the window.</summary>
    public const float Inside = 100f;

    /// <summary>A point outside the window, inside the fake window's 800 × 600 display.</summary>
    public const float Outside = 500f;

    /// <summary>Draws the window with <paramref name="content"/> in it.</summary>
    public static void Window(Overlay overlay, Action? content = null) => OverlayFixture.Draw(overlay, () =>
    {
        ImGui.SetNextWindowPos(new float2(10f, 10f));
        ImGui.SetNextWindowSize(new float2(200f, 120f));
        _ = ImGui.Begin("capture"u8);
        content?.Invoke();
        ImGui.End();
    });

    /// <summary>
    /// Holds a button down with the mouse, so ImGui's active item is set: draws the button, moves the mouse onto its
    /// centre, then presses the left button there (ImGui activates only an item it already found hovered), drawing the
    /// button in each frame, and starts the frame that reads the result.
    /// </summary>
    public static void HoldButton(OverlayFixture fixture, Overlay overlay)
    {
        float2 centre = default;
        Window(overlay, () =>
        {
            _ = ImGui.Button("hold"u8, new float2(80f, 30f));
            centre = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2f;
        });
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, centre.X, centre.Y));
        fixture.Frame(overlay);
        Window(overlay, () => ImGui.Button("hold"u8, new float2(80f, 30f)));
        fixture.Platform.Enqueue(TestEvents.Button(fixture.FakeWindow.Id, MouseButton.Left, true, centre.X, centre.Y));
        fixture.Frame(overlay);
        Window(overlay, () => ImGui.Button("hold"u8, new float2(80f, 30f)));
        fixture.Frame(overlay);
    }

    /// <summary>
    /// Activates a text field without the mouse: asks for keyboard focus on it, draws it until ImGui activates it, then
    /// starts the frame that reads the result. The field stays active while <see cref="TextField"/> draws it each frame.
    /// </summary>
    public static void ActivateTextField(OverlayFixture fixture, Overlay overlay, ImInputString buffer)
    {
        Window(overlay, () =>
        {
            ImGui.SetKeyboardFocusHere();
            _ = ImGui.InputText("##text"u8, buffer);
        });
        fixture.Frame(overlay);
        TextField(overlay, buffer);
        fixture.Frame(overlay);
    }

    /// <summary>Draws the window with the text field, keeping it active once it is.</summary>
    public static void TextField(Overlay overlay, ImInputString buffer) => Window(overlay, () => ImGui.InputText("##text"u8, buffer));
}
