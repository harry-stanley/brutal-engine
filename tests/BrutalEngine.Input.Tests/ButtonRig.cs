using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// A service over button actions, with its input and its reads as short texts. A binding is its modifiers, then its
/// control: <c>key:Lctrl key:S</c>. A frame is key events: <c>+W</c> for a press and <c>-W</c> for a release, with the
/// keycode the event reports after a slash: <c>+W/w</c>.
/// </summary>
internal sealed class ButtonRig(InputMap map)
{
    public InputService Service { get; } = new(new() { Map = map });

    /// <summary>
    /// The five reads of an action as one text: <c>held</c> or <c>idle</c>, then <c>+2</c> for two press edges in the
    /// frame, then <c>-</c> for a release edge.
    /// </summary>
    public string this[string action] => Read(Service.Frame, Service.GetButton(action));

    /// <summary>A map with one context and a button action for each name.</summary>
    public static InputMap Map(params (string Name, string[] Bindings)[] actions) =>
        InputMap.Create(new()
        {
            Name = "buttons",
            Contexts =
            [
                new()
                {
                    Name = "game",
                    Actions =
                    [
                        .. actions.Select(action => new InputActionDefinition
                        {
                            Name = action.Name,
                            Kind = ActionKind.Button,
                            Bindings = [.. action.Bindings.Select(Binding)],
                        }),
                    ],
                },
            ],
        }).Value;

    public static InputBatch Keys(string events)
    {
        InputBatch batch = new(64);
        foreach (string text in events.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] key = text[1..].Split('/');
            Scancode scancode = Enum.Parse<Scancode>(key[0]);
            uint keycode = key.Length > 1 ? key[1][0] : 0u;
            _ = text[0] == '+' ? batch.Down(scancode, keycode) : batch.Up(scancode, keycode);
        }

        return batch;
    }

    public static string Read(InputView view, ButtonAction action)
    {
        bool isPressed = view.IsPressed(action);
        int presses = view.GetPressCount(action);
        Assert.Equal(presses > 0, view.WasPressed(action));
        Assert.Equal(isPressed ? 1f : 0f, view.GetMagnitude(action));
        return (isPressed ? "held" : "idle") + (presses != 0 ? $" +{presses}" : "") + (view.WasReleased(action) ? " -" : "");
    }

    public void Frame(string keys = "") => Frame(Keys(keys));

    public void Frame(InputBatch batch) => Service.BeginFrame(batch.Events, TimeSpan.Zero);

    /// <summary>Runs frames of key events, each followed by what the action must read after it.</summary>
    public void AssertFrames(string action, params string[] framesAndReads)
    {
        for (int i = 0; i < framesAndReads.Length; i += 2)
        {
            Frame(framesAndReads[i]);
            Assert.Equal((i, framesAndReads[i + 1]), (i, this[action]));
        }
    }

    private static InputBinding Binding(string text)
    {
        InputControl[] controls = [.. text.Split(' ').Select(control =>
        {
            Assert.True(InputControl.TryParse(control, out InputControl parsed), control);
            return parsed;
        })];
        return new() { Control = controls[^1], Modifiers = controls[..^1] };
    }
}
