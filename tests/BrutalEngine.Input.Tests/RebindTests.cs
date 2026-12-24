using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class RebindTests
{
    private const string Jump = "jump 0";

    private static readonly InputControl _j = InputControl.ForKey(Scancode.J);

    // The actions are in the second context, which isn't in the stack, as those of a game are for its settings menu. "full" has
    // the 16 bindings an action can have, "room" one less, and "bare" and "still" none.
    private static readonly InputMap _map = MapOf(Context("menu", Button("ok", "key:Return")), Context("game",
    [
        .. Parse("game: jump key:Space or mouse:Left; turn axis1d=key:Q,keycode:e; move axis2d=key:W,key:S,key:A,key:D;"
            + "look vector2=mouse-delta:X,mouse-delta:Y; throttle mouse-wheel:Y or key:T or mouse-wheel:Y+; pan mouse-position:X")
            .Definition.Contexts[0].Actions,
        Button("full", Letters(16)),
        Button("room", Letters(15)),
        Button("bare"),
        new() { Name = "still", Kind = ActionKind.Axis1D },
    ]));

    // A slot, what else the request has, and what the message says.
    public static TheoryData<string, string, string> InvalidRequests => new()
    {
        { "jump -1", "", "Slot names binding -1, expected 0 to 2 for action 'jump'" },
        { "jump 3", "", "Slot names binding 3, expected 0 to 2 for action 'jump'" },
        { "jump 2147483647", "", "Slot names binding 2147483647, expected 0 to 2" },
        { "bare 1", "", "Slot names binding 1, expected 0 to 0 for action 'bare'" },
        { "room 16", "", "Slot names binding 16, expected 0 to 15 for action 'room'" },
        { "full 16", "", "Slot names binding 16, expected 0 to 15 for action 'full'" },

        // A new binding of an axis isn't offered.
        { "throttle 4", "", "Slot names binding 4, expected 0 to 2 for action 'throttle'" },
        { "move -1", "", "Slot names binding -1, expected 0 to 0 for action 'move'" },
        { "still 1", "", "Slot names binding 1, and action 'still' of kind Axis1D has none" },

        // A part that the binding doesn't have.
        { "jump 0 Up", "", "Slot names part Up, expected None for binding 0 of action 'jump'" },
        { "jump 2 Positive", "", "Slot names part Positive, expected None for binding 2 of action 'jump'" },
        { "turn 0", "", "Slot names part None, expected Negative or Positive for binding 0 of action 'turn'" },
        { "turn 0 Up", "", "Slot names part Up, expected Negative or Positive" },
        { "turn 0 99", "", "Slot names part 99, expected Negative or Positive" },
        { "move 0 Negative", "", "Slot names part Negative, expected Up or Down or Left or Right" },

        // Nothing that can be pressed fits.
        { "look 0 X", "", "Slot holds 'mouse-delta:X' in the map" },
        { "look 0 Y", "", "Slot holds 'mouse-delta:Y' in the map" },
        { "throttle 0", "", "Slot holds 'mouse-wheel:Y' in the map" },
        { "pan 0", "", "Slot holds 'mouse-position:X' in the map" },
        { "throttle 3", "", "Slot names a binding of action 'throttle' of kind Axis1D that the map doesn't have" },
        { "move 1", "", "Slot names a binding of action 'move' of kind Axis2D that the map doesn't have" },
        { "still 0", "", "Slot names a binding of action 'still' of kind Axis1D that the map doesn't have" },
        { "throttle 3 X", "", "Slot names a binding of action 'throttle' of kind Axis1D that the map doesn't have, and only a Button action can get one" },
        { "move 1 Up", "", "Slot names a binding of action 'move' of kind Axis2D that the map doesn't have" },

        { "default", "", "The action id is default(ActionId)" },
        { "foreign", "", "The action id was given out by another input service" },
        { "old", "", "Slot names action 'old', which input map 'map' lacks" },

        { Jump, "mode 2", "KeyMode is 2, expected Scancode or Keycode" },
        { Jump, "mode 255", "KeyMode is 255, expected Scancode or Keycode" },
        { Jump, "cancel null", "RebindRequest.CancelControls must not be null" },
        { Jump, "excluded null", "RebindRequest.ExcludedControls must not be null" },
        { Jump, "cancel key:A none mouse-delta:X", "CancelControls[1] is 'none', expected a key, a mouse button or a wheel step" },
        { Jump, "cancel mouse-wheel:Y", "CancelControls[0] is 'mouse-wheel:Y'" },
        { Jump, "excluded mouse:Left mouse-position:Y", "ExcludedControls[1] is 'mouse-position:Y'" },

        // The slot is checked before the lists.
        { "jump 3", "cancel mouse-wheel:Y", "Slot names binding 3" },
    };

    [Fact]
    public void Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 5:
        // public enum RebindKeyMode : byte { Scancode = 0, Keycode }
        // public enum RebindState : byte { Listening = 0, Completed, Cancelled, Applied }
        Assert.Equal([("Scancode", 0), ("Keycode", 1)], Enum.GetValues<RebindKeyMode>().Select(mode => (mode.ToString(), (int)mode)));
        Assert.Equal(
            [("Listening", 0), ("Completed", 1), ("Cancelled", 2), ("Applied", 3)],
            Enum.GetValues<RebindState>().Select(state => (state.ToString(), (int)state)));
        Assert.Equal(
            (typeof(byte), typeof(byte)), (Enum.GetUnderlyingType(typeof(RebindKeyMode)), Enum.GetUnderlyingType(typeof(RebindState))));

        ActionId jump = new ButtonRig(_map).Service.GetButton("jump").Id;
        RebindRequest request = new() { Slot = new(jump, 1, CompositePart.None) };
        Assert.Equal((jump, 1, CompositePart.None), (request.Slot.Action, request.Slot.Binding, request.Slot.Part));
        Assert.Equal(new BindingSlot(default, 0, CompositePart.None), default);
        Assert.Equal(RebindKeyMode.Scancode, request.KeyMode);
        Assert.Equal([InputControl.ForKey(Scancode.Escape)], request.CancelControls);
        Assert.Empty(request.ExcludedControls);
    }

    [Theory]
    [InlineData("jump 0")]
    [InlineData("jump 1")]
    [InlineData("jump 2")]
    [InlineData("bare 0")]
    [InlineData("room 15")]
    [InlineData("full 15")]
    [InlineData("turn 0 Negative")]
    [InlineData("turn 0 Positive")]
    [InlineData("move 0 Up")]
    [InlineData("move 0 Right")]
    [InlineData("throttle 1")]
    [InlineData("throttle 2")]
    public void StartRebind_SlotForAPress_Listens(string slot)
    {
        InputService service = new ButtonRig(_map).Service;
        RebindRequest request = new()
        {
            Slot = Slot(service, slot),
            KeyMode = RebindKeyMode.Keycode,
            CancelControls = [_j, Control("mouse:Right"), Control("keycode:a"), Control("mouse-wheel:Y-")],
            ExcludedControls = [Control("key:F1")],
        };

        RebindOperation operation = service.StartRebind(request);

        Assert.Equal((RebindState.Listening, default), (operation.State, operation.Control));
        Assert.Equal((request.Slot, RebindKeyMode.Keycode), (operation.Request.Slot, operation.Request.KeyMode));
        Assert.Equal(request.CancelControls, operation.Request.CancelControls);
        Assert.Equal(request.ExcludedControls, operation.Request.ExcludedControls);
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void InvalidRequests_ThrowAndStartNothing(string slot, string setting, string message)
    {
        InputService service = new ButtonRig(Parse("game: old key:O")).Service;
        ActionId old = service.GetButton("old").Id;
        service.SetMap(_map);
        BindingSlot target = slot switch
        {
            "default" => default,
            "foreign" => Slot(new ButtonRig(_map).Service, Jump),
            "old" => new(old, 0, CompositePart.None),
            _ => Slot(service, slot),
        };
        RebindRequest request = With(new() { Slot = target }, setting);
        AssertRefused();

        // The last operation is as it was, whether it has completed or listens, and that it listens isn't what is reported.
        RebindOperation last = service.StartRebind(Request(service, Jump));
        AssertRefused();
        Assert.Equal(RebindState.Listening, last.State);
        last.Press(_j);
        AssertRefused();
        Assert.Equal((RebindState.Completed, _j), (last.State, last.Control));

        void AssertRefused()
        {
            CultureInfo culture = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("") { NumberFormat = { NegativeSign = "~" } };
            try
            {
                ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => service.StartRebind(request));
                Assert.Contains(message, e.Message, StringComparison.Ordinal);
                Assert.Equal(("request", setting.EndsWith("null", StringComparison.Ordinal)), (e.ParamName, e is ArgumentNullException));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }
    }

    [Fact]
    public void Request_KeepsCopiesOfTheLists()
    {
        InputService service = new ButtonRig(_map).Service;
        List<InputControl> cancel = [_j];
        List<InputControl> excluded = [Control("key:K")];
        RebindRequest request = Request(service, Jump) with { CancelControls = cancel, ExcludedControls = excluded };

        RebindRequest kept = service.StartRebind(request).Request;
        cancel[0] = Control("key:L");
        excluded.Clear();

        Assert.Equal([_j], kept.CancelControls);
        Assert.Equal([Control("key:K")], kept.ExcludedControls);
        foreach (IReadOnlyList<InputControl> list in new[] { kept.CancelControls, kept.ExcludedControls })
        {
            InputControl first = list[0];
            _ = Assert.Throws<NotSupportedException>(() => ((IList<InputControl>)list)[0] = default);
            Assert.Equal(first, list[0]);
        }

        // What is checked is the copy: this list is right when it is read, and wrong when it is read again.
        InputService other = new ButtonRig(_map).Service;
        RebindRequest changing = Request(other, Jump) with { CancelControls = new ChangingList(), ExcludedControls = new ChangingList() };
        kept = other.StartRebind(changing).Request;
        Assert.Equal([_j], kept.CancelControls);
        Assert.Equal([_j], kept.ExcludedControls);
    }

    [Fact]
    public void StartRebind_WhileListening_Throws()
    {
        InputService service = new ButtonRig(_map).Service;
        RebindOperation first = service.StartRebind(Request(service, Jump));

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => service.StartRebind(Request(service, "turn 0 Positive")));

        Assert.Contains("still listening", e.Message, StringComparison.Ordinal);
        Assert.Equal((RebindState.Listening, "jump"), (first.State, service.GetName(first.Request.Slot.Action)));
        first.Cancel();
        Assert.Equal(RebindState.Listening, service.StartRebind(Request(service, "turn 0 Positive")).State);
    }

    [Fact]
    public void StartRebind_AfterCompleted_Replaces()
    {
        InputService service = new ButtonRig(_map).Service;
        RebindOperation first = service.StartRebind(Request(service, Jump));
        first.Press(_j);
        Assert.Equal((RebindState.Completed, _j), (first.State, first.Control));

        RebindOperation second = service.StartRebind(Request(service, "jump 1"));

        Assert.Equal((RebindState.Cancelled, default), (first.State, first.Control));
        Assert.Equal((RebindState.Listening, 1), (second.State, second.Request.Slot.Binding));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetMap_Cancels(bool isCompleted)
    {
        InputService service = new ButtonRig(_map).Service;
        RebindOperation operation = service.StartRebind(Request(service, Jump));
        if (isCompleted)
        {
            operation.Press(_j);
        }

        // A map that is refused changes nothing: it has the action with another kind.
        (RebindState, InputControl) before = (operation.State, operation.Control);
        _ = Assert.Throws<InvalidOperationException>(() => service.SetMap(Parse("game: jump mouse-delta:X")));
        Assert.Equal(before, (operation.State, operation.Control));

        service.SetMap(_map);

        Assert.Equal((RebindState.Cancelled, default), (operation.State, operation.Control));
        Assert.Equal(RebindState.Listening, service.StartRebind(Request(service, Jump)).State);
    }

    [Fact]
    public void Cancel_Twice_DoesNothing()
    {
        ButtonRig rig = new(_map);
        InputService service = rig.Service;
        RebindOperation first = service.StartRebind(Request(service, Jump));
        first.Cancel();
        Assert.Equal((RebindState.Cancelled, default), (first.State, first.Control));

        // It doesn't reach the next one, which still listens and completes.
        RebindOperation second = service.StartRebind(Request(service, Jump));
        first.Cancel();
        _ = Assert.Throws<InvalidOperationException>(() => service.StartRebind(Request(service, Jump)));
        rig.Frame("+J");
        Assert.Equal((RebindState.Cancelled, default), (first.State, first.Control));
        Assert.Equal((RebindState.Completed, _j), (second.State, second.Control));

        // Nor does one that had completed.
        RebindOperation third = service.StartRebind(Request(service, Jump));
        second.Cancel();
        _ = Assert.Throws<InvalidOperationException>(() => service.StartRebind(Request(service, Jump)));
        rig.Frame("-J +J");
        Assert.Equal((RebindState.Cancelled, default), (second.State, second.Control));
        Assert.Equal((RebindState.Completed, _j), (third.State, third.Control));

        third.Cancel();
        third.Cancel();
        Assert.Equal((RebindState.Cancelled, default), (third.State, third.Control));
    }

    [Theory]
    [InlineData("Request")]
    [InlineData("State")]
    [InlineData("Control")]
    [InlineData("Conflicts")]
    [InlineData("Cancel")]
    [InlineData("Apply")]
    public void Members_OtherThread_Throw(string member)
    {
        InputService service = new ButtonRig(_map).Service;
        RebindOperation operation = service.StartRebind(Request(service, Jump));
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(() => _ = member switch
        {
            "Request" => operation.Request,
            "State" => operation.State,
            "Control" => (object)operation.Control,
            "Conflicts" => operation.Conflicts,
            "Cancel" => Run(operation.Cancel),
            _ => Run(() => operation.Apply((RebindResolution)99)),
        }));
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Equal($"RebindOperation.{member}", Assert.IsType<WrongThreadException>(failure).ApiName);
        Assert.Equal(RebindState.Listening, operation.State);
    }

    private static object? Run(Action call)
    {
        call();
        return null;
    }

    private static string[] Letters(int count) => [.. Enumerable.Range((int)Scancode.A, count).Select(key => $"key:{(Scancode)key}")];

    private static InputControl Control(string text) => InputControl.TryParse(text, out InputControl control) ? control : default;

    // An action, a binding and a part, unless it is None: "turn 0 Positive".
    internal static BindingSlot Slot(InputService service, string text)
    {
        string[] words = text.Split(' ');
        Assert.True(service.TryGetAction(words[0], out ActionId action));
        CompositePart part = words.Length > 2 ? Enum.Parse<CompositePart>(words[2]) : CompositePart.None;
        return new(action, int.Parse(words[1], CultureInfo.InvariantCulture), part);
    }

    private static RebindRequest Request(InputService service, string slot, string setting = "") =>
        With(new() { Slot = Slot(service, slot) }, setting);

    // One setting: "mode 1", or a list and its controls, "cancel key:A none".
    private static RebindRequest With(RebindRequest request, string setting)
    {
        string[] words = setting.Split(' ');
        IReadOnlyList<InputControl> controls = words[^1] == "null" ? null! : [.. words[1..].Select(Control)];
        return words[0] switch
        {
            "mode" => request with { KeyMode = (RebindKeyMode)byte.Parse(words[1], CultureInfo.InvariantCulture) },
            "cancel" => request with { CancelControls = controls },
            "excluded" => request with { ExcludedControls = controls },
            _ => request,
        };
    }

    // The J key for whoever reads it first, and a mouse axis after that.
    private sealed class ChangingList : IReadOnlyList<InputControl>
    {
        private int _reads;

        public int Count => 1;

        public InputControl this[int index] => _reads++ == 0 ? _j : InputControl.ForMouseDelta(AxisComponent.X);

        public IEnumerator<InputControl> GetEnumerator()
        {
            yield return this[0];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
