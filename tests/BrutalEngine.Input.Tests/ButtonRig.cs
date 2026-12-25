using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// A service over a map, with its input and its reads as short texts. A binding is its modifiers, then its control, then its
/// processors: <c>key:Lctrl key:S scale=0.5,1</c>. A composite is its kind, then its parts in the order of
/// <see cref="CompositePart"/>: <c>axis1d=key:A,key:D</c>. A frame is key events: <c>+W</c> for a press, <c>-W</c> for a
/// release and <c>~W</c> for a repeat, with the keycode the event reports after a slash: <c>+W/w</c>. <c>move=3,4</c> is the
/// mouse's motion, <c>wheel=0,1</c> a turn of the wheel, and <c>+mouse:Left</c> a press of a mouse button. <c>text:é</c> is
/// text, and an event of the window has the name of its kind: <c>WindowFocusLost</c>. It is one of window 7.
/// </summary>
internal sealed class ButtonRig(InputMap map, IReadOnlyList<string>? initialContexts = null, ILogSink? sink = null, WindowId window = default)
{
    public InputService Service { get; } = new(new()
    {
        Map = map,
        InitialContexts = initialContexts,
        Window = window,
        Logger = sink is null ? null : new(new() { Sinks = [sink] }),
    });

    /// <summary>The operation of the last <c>listen</c>. Null before the first.</summary>
    public RebindOperation? Rebind { get; private set; }

    /// <summary>The names of the contexts in the stack, the bottom first, with spaces between them.</summary>
    public string Stack => string.Join(
        ' ', Enumerable.Range(0, Service.ContextDepth).Select(depth => Service.GetName(Service.GetContextAt(depth))));

    /// <summary>
    /// The five reads of a button in the frame's view as one text: <c>held</c> or <c>idle</c>, then <c>+2</c> for two press
    /// edges, then the magnitude, unless it is the usual 1 or 0, then <c>-</c> for a release edge. For an axis, its value:
    /// <c>0.5</c> or <c>0 -1</c>.
    /// </summary>
    public string this[string action] => Read(Service.Frame, action);

    /// <summary>What an action reads in the view of the fixed steps, in the same form.</summary>
    public string Fixed(string action) => Read(Service.Fixed, action);

    public static InputActionDefinition Button(string name, params string[] bindings) =>
        new() { Name = name, Kind = ActionKind.Button, Bindings = [.. bindings.Select(Binding)] };

    /// <summary>An axis action: 2D when its first binding is a 2D composite.</summary>
    public static InputActionDefinition Axis(string name, params string[] bindings)
    {
        InputBinding[] parsed = [.. bindings.Select(Binding)];
        bool is2D = parsed[0].Composite is CompositeKind.Axis2D or CompositeKind.Vector2;
        return new() { Name = name, Kind = is2D ? ActionKind.Axis2D : ActionKind.Axis1D, Bindings = parsed };
    }

    /// <summary>A map with one context and a button action for each name.</summary>
    public static InputMap Map(params (string Name, string[] Bindings)[] buttons) =>
        Map([.. buttons.Select(button => Button(button.Name, button.Bindings))]);

    /// <summary>A map with one context.</summary>
    public static InputMap Map(params InputActionDefinition[] actions) => MapOf(Context("game", actions));

    public static InputMap MapOf(params InputContextDefinition[] contexts) =>
        InputMap.Create(new() { Name = "map", Contexts = contexts }).Value;

    public static InputContextDefinition Context(string name, params InputActionDefinition[] actions) =>
        new() { Name = name, Actions = actions };

    /// <summary>A context that leaves its controls to the contexts below it.</summary>
    public static InputContextDefinition SeeThrough(string name, params InputActionDefinition[] actions) =>
        Context(name, [.. actions.Select(action => action with { PassThrough = true })]);

    /// <summary>
    /// A map from its text: contexts with <c>|</c> between them, each with its name, then <c>text</c> or <c>modal</c> for one
    /// that is, then its actions. <c>game: jump key:Space or key:Up; run key:W | menu modal: ^ok key:Space</c>. An action with
    /// <c>^</c> passes its controls through, and one with <c>~</c> counts key repeats. One that reads the mouse's motion,
    /// position or wheel, or a composite, is an axis.
    /// </summary>
    public static InputMap Parse(string contexts) => MapOf([.. contexts.Split('|').Select(ParseContext)]);

    /// <summary>The events of a frame. Those of the window's kinds are window 7's when no window is given.</summary>
    public static InputBatch Keys(string events, WindowId window = default)
    {
        InputBatch batch = new InputBatch(64).In(window);
        foreach (string text in events.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (text.StartsWith("text:", StringComparison.Ordinal) || text.StartsWith("Window", StringComparison.Ordinal))
            {
                _ = text[0] == 't' ? batch.Text(text[5..]) : batch.In(window == default ? new(7) : window).Add(Enum.Parse<PlatformEventKind>(text)).In(window);
                continue;
            }

            if (text.Split('=', ',') is [string kind, string x, string y])
            {
                (float amountX, float amountY) = (float.Parse(x, CultureInfo.InvariantCulture), float.Parse(y, CultureInfo.InvariantCulture));
                _ = kind == "move" ? batch.Motion(amountX, amountY, 10 * amountX, 10 * amountY) : batch.Wheel(amountX, amountY);
                continue;
            }

            if (text[1..].Split("mouse:") is ["", string name])
            {
                MouseButton button = Enum.Parse<MouseButton>(name);
                _ = text[0] == '-' ? batch.Up(button) : batch.Down(button);
                continue;
            }

            string[] key = text[1..].Split('/');
            Scancode scancode = Enum.Parse<Scancode>(key[0]);
            uint keycode = key.Length > 1 ? key[1][0] : 0u;
            _ = text[0] == '-' ? batch.Up(scancode, keycode) : batch.Down(scancode, keycode, isRepeat: text[0] == '~');
        }

        return batch;
    }

    public static string Read(InputView view, ButtonAction action)
    {
        bool isPressed = view.IsPressed(action);
        int presses = view.GetPressCount(action);
        Assert.Equal(presses > 0, view.WasPressed(action));
        return Text(isPressed, presses, view.GetMagnitude(action), view.WasReleased(action));
    }

    public static string Text(bool isPressed, int presses, float magnitude, bool wasReleased) =>
        (isPressed ? "held" : "idle")
        + (presses != 0 ? $" +{presses}" : "")
        + (magnitude != (isPressed ? 1f : 0f) ? $" {Text(magnitude)}" : "")
        + (wasReleased ? " -" : "");

    public static string Text(Vector2 value) => $"{Text(value.X)} {Text(value.Y)}";

    // Adding 0 makes 0 of a negative zero, which is the same number.
    public static string Text(float value) => (value + 0f).ToString(CultureInfo.InvariantCulture);

    public void Frame(string keys = "") => Frame(Keys(keys));

    public void Frame(InputBatch batch) => Service.BeginFrame(batch.Events, TimeSpan.Zero);

    /// <summary>Makes calls, each followed by what the action must read after it. A call is one of <see cref="Call"/>.</summary>
    public void AssertFrames(string action, params string[] framesAndReads)
    {
        for (int i = 0; i < framesAndReads.Length; i += 2)
        {
            Call(framesAndReads[i]);
            Assert.Equal((i, framesAndReads[i + 1]), (i, this[action]));
        }
    }

    /// <summary>
    /// Makes calls, each followed by what the action must read after it in the frame's view and in that of the fixed steps:
    /// <c>held +1 | idle</c>. A call is <c>step</c>, <c>rebase</c>, <c>push menu</c>, <c>pop menu</c>, or a frame's events.
    /// <c>listen jump key:W</c> starts a rebind of the action's first binding that ignores the controls after it, and
    /// <c>listen move 0 Up</c> one of that slot. <c>listen-keycode</c> takes keys by their keycode. <c>cancel</c> cancels it, and
    /// <c>apply keep</c>, <c>apply unbind</c> or <c>apply swap</c> applies it.
    /// <c>set move 0 Up key:W</c> binds a slot to a control, and <c>none</c> unbinds it.
    /// <c>reset move 0 Up</c> takes that back, and <c>reset</c> alone every change. <c>map game: jump key:W</c> sets another map.
    /// </summary>
    public void AssertBothViews(string action, params string[] callsAndReads)
    {
        for (int i = 0; i < callsAndReads.Length; i += 2)
        {
            Call(callsAndReads[i]);
            Assert.Equal((i, callsAndReads[i + 1]), (i, $"{this[action]} | {Fixed(action)}"));
        }
    }

    public void Call(string call)
    {
        string[] words = call.Split(' ');
        switch (words[0])
        {
            case "push":
                Service.PushContext(Service.GetContext(words[1]));
                break;
            case "pop":
                Service.PopContext(Service.GetContext(words[1]));
                break;
            case "step":
                Service.BeginFixedStep();
                break;
            case "rebase":
                Service.Rebase();
                break;
            case "listen" or "listen-keycode":
                string[] target = [.. words[1..].TakeWhile(word => !word.Contains(':'))];
                Rebind = Service.StartRebind(new()
                {
                    Slot = RebindTests.Slot(Service, target.Length == 1 ? $"{target[0]} 0" : string.Join(' ', target)),
                    KeyMode = words[0] == "listen" ? RebindKeyMode.Scancode : RebindKeyMode.Keycode,
                    ExcludedControls = [.. words[(target.Length + 1)..].Select(Control)],
                });
                break;
            case "cancel":
                Rebind!.Cancel();
                break;
            case "apply":
                Rebind!.Apply(words[1] switch
                {
                    "keep" => RebindResolution.KeepConflicts,
                    "unbind" => RebindResolution.UnbindConflicts,
                    _ => RebindResolution.Swap,
                });
                break;
            case "set":
                BindingSlot slot = RebindTests.Slot(Service, string.Join(' ', words[1..^1]));
                Service.SetBinding(slot, words[^1] == "none" ? default : Control(words[^1]));
                break;
            case "reset" when words.Length == 1:
                Service.ResetBindings();
                break;
            case "reset":
                Service.ResetBinding(RebindTests.Slot(Service, string.Join(' ', words[1..])));
                break;
            case "map":
                Service.SetMap(Parse(call[4..]));
                break;
            default:
                Frame(call);
                break;
        }
    }

    /// <summary>Makes a call on a thread of its own, which the service has to refuse.</summary>
    public static void AssertRefusedOnAnotherThread(Action call)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(call));
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        _ = Assert.IsType<WrongThreadException>(failure);
    }

    public static InputBinding Binding(string text)
    {
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] controls = [.. words.TakeWhile(word => !Enum.TryParse<ProcessorKind>(word.Split('=')[0], ignoreCase: true, out _))];
        InputBinding binding = new()
        {
            Modifiers = [.. controls[..^1].Select(Control)],
            Processors = Processors(string.Join(' ', words[controls.Length..])),
        };
        string[] source = controls[^1].Split('=', ',');
        if (source.Length == 1)
        {
            return binding with { Control = Control(source[0]) };
        }

        CompositeKind kind = Enum.Parse<CompositeKind>(source[0], ignoreCase: true);
        CompositePart first = kind switch
        {
            CompositeKind.Axis1D => CompositePart.Negative,
            CompositeKind.Axis2D => CompositePart.Up,
            _ => CompositePart.X,
        };
        return binding with { Composite = kind, Parts = [.. source[1..].Select((part, i) => new CompositeControl((CompositePart)((int)first + i), Control(part)))] };
    }

    /// <summary>Processors from their text: <c>scale=0.5,1 invert=1,0 deadzone=0.25,0.75 normalize</c>.</summary>
    public static InputProcessor[] Processors(string text) => [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word =>
    {
        string[] parts = word.Split('=', ',');
        float[] arguments = [.. parts[1..].Select(argument => float.Parse(argument, CultureInfo.InvariantCulture)), 0f, 0f];
        return InputProcessor.Unchecked(Enum.Parse<ProcessorKind>(parts[0], ignoreCase: true), arguments[0], arguments[1]);
    })];

    private static InputContextDefinition ParseContext(string text)
    {
        int colon = text.IndexOf(':', StringComparison.Ordinal);
        string[] words = text[..colon].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new()
        {
            Name = words[0],
            TextEntry = words.Contains("text"),
            BlocksLowerContexts = words.Contains("modal"),
            Actions = [.. text[(colon + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseAction)],
        };
    }

    private static InputActionDefinition ParseAction(string text)
    {
        string[] words = text.TrimStart('^', '~').Split(' ', 2);
        string[] bindings = words[1].Split(" or ");
        InputBinding first = Binding(bindings[0]);
        bool isAxis = first.Composite != CompositeKind.None
            || first.Control.Kind is ControlKind.MouseDelta or ControlKind.MousePosition or ControlKind.MouseWheel;
        string flags = text[..^text.TrimStart('^', '~').Length];
        return (isAxis ? Axis(words[0], bindings) : Button(words[0], bindings)) with { PassThrough = flags.Contains('^'), KeyRepeat = flags.Contains('~') };
    }

    private string Read(InputView view, string action)
    {
        Assert.True(Service.TryGetAction(action, out ActionId id));
        return id.Kind switch
        {
            ActionKind.Button => Read(view, Service.GetButton(action)),
            ActionKind.Axis1D => Text(view.GetValue(Service.GetAxis1D(action))),
            _ => Text(view.GetValue(Service.GetAxis2D(action))),
        };
    }

    private static InputControl Control(string text)
    {
        Assert.True(InputControl.TryParse(text, out InputControl control), text);
        return control;
    }
}
