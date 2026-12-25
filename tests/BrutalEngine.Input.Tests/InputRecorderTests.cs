using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ApplyUserBindingsTests;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// Recording: the start, and what is refused there. Each recording is compared with one of a RecordingWriter that is fed by hand,
// and has to be one that InputRecording.Read takes. InputRecorderTests.Frames.cs has the frames and the end.
public sealed partial class InputRecorderTests
{
    private const int Smallest = 64 * 1024;
    private const string Contexts = "game: jump key:Space; run key:W; scroll mouse-wheel:Y | menu: ok key:F1";

    // A frame whose edges, motion and text are still there at the next call. It would also end a rebind that listens.
    private const string Pending = "+W/w +Space -Space text:hi move=1,2; skip";

    private static readonly InputMap _map = Parse(Contexts);

    // 257 actions more, whose names are 60 characters long, so 600 changes are over 64 KiB as JSON.
    private static readonly string[] _names = [.. Enumerable.Range(1000, 257).Select(i => new string('a', 56) + i)];
    private static readonly InputMap _large = Map([Button("jump", "key:Space"), Button("run", "key:W"), .. _names.Select(name => Button(name, "key:A"))]);

    // The calls before the start, and the state that has to be in the recording.
    private static readonly Dictionary<string, Start> _starts = new()
    {
        [""] = new(),
        ["push menu"] = new(Contexts: "game menu"),
        ["pop game; push menu; push game"] = new(Contexts: "menu game"),
        ["pop game"] = new(Contexts: ""),
        ["+W/w; +Sleep"] = new(Keys: "W/w Sleep"),
        ["+Space/x +A/a; -A"] = new(Keys: "Space/x"),
        ["+mouse:Left +mouse:X2"] = new(Buttons: MouseButtons.Left | MouseButtons.X2),
        ["move=1.5,-2"] = new(X: 15, Y: -20),
        ["WindowMouseEntered"] = new(IsInWindow: true),
        ["WindowFocusLost"] = new(IsFocused: false),
        ["set jump 0 key:E; set run 1 none"] = new(Bindings: "jump 0 key:E; run 1 none"),

        // The entries that the map couldn't take drive nothing.
        ["load jump 0 key:E & gone 0 key:F & run 0 ?pad:A"] = new(Bindings: "jump 0 key:E"),

        // Nor does what is pending: edges that no step has had, wheel amounts and half a notch.
        ["+W -W wheel=0,1.5 text:hi"] = new(),
        ["skip"] = new(),
    };

    public static TheoryData<string> StartCalls => [.. _starts.Keys];

    [Theory]
    [MemberData(nameof(StartCalls))]
    public void StartState_IsStored(string calls)
    {
        // The map before it had the contexts in another order, so a context's number in the service isn't its place in the map.
        ButtonRig rig = new(Parse("menu: ok key:F1 | game: jump key:Space"), ["game"]);
        rig.Service.SetMap(_map);
        _ = Do(rig, calls);

        InputRecorder recorder = rig.Service.StartRecording(new());

        Assert.Equal(ByHand(_map, _starts[calls]).ToRecording().ToBytes(), BytesOf(recorder));
        Assert.Equal((true, false, 0L), (recorder.IsRecording, recorder.IsTruncated, recorder.FrameCount));
    }

    [Fact]
    public void StartState_HasTheTextCapacity()
    {
        InputService service = new(new() { Map = _map, TextCapacityBytes = 1024 });

        byte[] bytes = BytesOf(service.StartRecording(new()));

        Assert.Equal(ByHand(_map, new(), textCapacity: 1024).ToRecording().ToBytes(), bytes);
    }

    [Fact]
    public void StartState_AtTheLimits_Fits()
    {
        // As many changes as a file can have. The entry that is kept beside them isn't stored and doesn't count.
        ButtonRig rig = new(_large);
        _ = rig.Service.ApplyUserBindings(new("map", [.. Changes(4096).Entries, .. Bindings("gone 0 key:F").Entries]));
        Assert.Equal(4097, rig.Service.GetUserBindings().Entries.Length);
        InputRecorder first = rig.Service.StartRecording(new());
        byte[] bytes = BytesOf(first);
        Assert.Equal(ByHand(_large, new(), changes: Changes(4096)).ToRecording().ToBytes(), bytes);
        first.Stop();

        // The buffer can be as small as the start itself. One byte less is refused, with both sizes.
        InputRecorder exact = rig.Service.StartRecording(new() { CapacityBytes = bytes.Length });
        Assert.Equal(bytes, BytesOf(exact));
        exact.Stop();
        ArgumentException e = Assert.Throws<ArgumentException>(() => rig.Service.StartRecording(new() { CapacityBytes = bytes.Length - 1 }));
        Assert.Equal("options", e.ParamName);
        Assert.Contains(Invariant($"{bytes.Length - 1} bytes"), e.Message, StringComparison.Ordinal);
        Assert.Contains(Invariant($" {bytes.Length} "), e.Message, StringComparison.Ordinal);
        Assert.True(rig.Service.StartRecording(new()).IsRecording);
    }

    [Fact]
    public void StartRecording_Rebases()
    {
        // What the frame and no step yet had is forgotten: the press, and one and a half notches.
        ButtonRig rig = new(_map);
        rig.Frame("+W +Space -Space wheel=0,1.5");

        _ = rig.Service.StartRecording(new());

        Assert.Equal("idle idle 0", $"{rig["run"]} {rig["jump"]} {rig["scroll"]}");
        Assert.True(rig.Service.IsKeyDown(Scancode.W));
        rig.AssertBothViews("run", "step", "idle | idle", "~W", "idle | idle", "-W", "idle | idle", "+W", "held +1 | idle", "step", "held +1 | held +1");
        Assert.Equal("idle 0", $"{rig.Fixed("jump")} {rig.Fixed("scroll")}");
    }

    [Theory]
    [InlineData(Pending, Smallest - 1, typeof(ArgumentOutOfRangeException), "from 65,536 to 1,073,741,824")]
    [InlineData(Pending, (1024 * 1024 * 1024) + 1, typeof(ArgumentOutOfRangeException), "from 65,536 to 1,073,741,824")]
    [InlineData(Pending, int.MinValue, typeof(ArgumentOutOfRangeException), "from 65,536 to 1,073,741,824")]
    [InlineData("start; " + Pending, Smallest, typeof(InvalidOperationException), "the last recorder still records")]
    [InlineData(Pending + "; listen jump", Smallest, typeof(InvalidOperationException), "a rebind")]
    [InlineData("listen jump; +F2; " + Pending, Smallest, typeof(InvalidOperationException), "a rebind")]
    [InlineData("many 4097; " + Pending, 16 * 1024 * 1024, typeof(InvalidOperationException), "4097 overrides, expected at most 4096")]
    [InlineData("many 600; " + Pending, Smallest, typeof(ArgumentException), "65536 bytes")]

    // Two at once, so the order: the options, a recorder, a rebind, too many changes, too small a buffer.
    [InlineData("start; " + Pending, Smallest - 1, typeof(ArgumentOutOfRangeException), "from 65,536 to 1,073,741,824")]
    [InlineData("start; " + Pending + "; listen jump", Smallest, typeof(InvalidOperationException), "the last recorder still records")]
    [InlineData("many 4097; " + Pending + "; listen jump", Smallest, typeof(InvalidOperationException), "a rebind")]
    [InlineData("many 4097; " + Pending, Smallest, typeof(InvalidOperationException), "4097 overrides, expected at most 4096")]
    public void Refusals_ChangeNothing(string calls, int capacity, Type exception, string message)
    {
        ButtonRig rig = new(_large);
        ButtonRig other = new(_large);
        InputRecorder? recorder = Do(rig, calls);
        InputRecorder? otherRecorder = Do(other, calls);

        Exception? thrown = Record.Exception(() => rig.Service.StartRecording(new() { CapacityBytes = capacity }));

        Assert.IsType(exception, thrown);
        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
        Assert.Equal(thrown is ArgumentException ? "options" : null, (thrown as ArgumentException)?.ParamName);
        foreach (string next in (string[])["", "step", "-W @1; step"])
        {
            _ = Do(rig, next);
            _ = Do(other, next);
            Assert.Equal((next, StateOf(other)), (next, StateOf(rig)));
        }

        // The recorder that records still does, and nothing else has started.
        if (recorder is not null)
        {
            Assert.Equal(BytesOf(otherRecorder!), BytesOf(recorder));
            Assert.True(recorder.IsRecording);
        }

        recorder?.Stop();
        rig.Rebind?.Cancel();
        rig.Service.ResetBindings();
        Assert.True(rig.Service.StartRecording(new()).IsRecording);
    }

    [Fact]
    public void NullOptions_Throw()
    {
        ButtonRig rig = new(_map);
        _ = rig.Service.StartRecording(new());

        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => rig.Service.StartRecording(null!)).ParamName);
        Assert.Equal(16 * 1024 * 1024, new InputRecorderOptions().CapacityBytes);

        // The largest buffer isn't refused, and isn't allocated here.
        new InputRecorderOptions() { CapacityBytes = 1024 * 1024 * 1024 }.Validate();
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("+F2; apply keep")]
    public void RebindThatHasEnded_IsNoReasonToRefuse(string end)
    {
        ButtonRig rig = new(_map);
        _ = Do(rig, "listen jump; " + end);

        Assert.True(rig.Service.StartRecording(new()).IsRecording);
    }

    [Theory]
    [InlineData("InputService.StartRecording")]
    [InlineData("InputRecorder.IsRecording")]
    [InlineData("InputRecorder.IsTruncated")]
    [InlineData("InputRecorder.FrameCount")]
    [InlineData("InputRecorder.Stop")]
    [InlineData("InputRecorder.ToRecording")]
    public void Members_OtherThread_Throw(string member)
    {
        ButtonRig rig = new(_map);
        InputRecorder recorder = rig.Service.StartRecording(new());
        WrongThreadException? thrown = null;

        AssertRefusedOnAnotherThread(() =>
        {
            try
            {
                _ = member switch
                {
                    "InputService.StartRecording" => rig.Service.StartRecording(null!),
                    "InputRecorder.IsRecording" => recorder.IsRecording,
                    "InputRecorder.IsTruncated" => recorder.IsTruncated,
                    "InputRecorder.FrameCount" => recorder.FrameCount,
                    "InputRecorder.ToRecording" => (object)recorder.ToRecording(),
                    _ => Stop(recorder),
                };
            }
            catch (WrongThreadException e)
            {
                thrown = e;
                throw;
            }
        });

        Assert.Equal(member, thrown?.ApiName);
        Assert.True(recorder.IsRecording);
    }

    private static object? Stop(InputRecorder recorder)
    {
        recorder.Stop();
        return null;
    }

    // The recording so far, which can be read back.
    internal static byte[] BytesOf(InputRecorder recorder)
    {
        byte[] bytes = recorder.ToRecording().ToBytes();
        Assert.Equal(bytes, InputRecording.Read(bytes).Value.ToBytes());
        return bytes;
    }

    // Changes of a player that all fit _large, each of another slot.
    private static UserBindings Changes(int count) => new("map", [.. Enumerable.Range(0, count)
        .Select(i => new UserBindingsEntry(new(_names[i / 16], i % 16, CompositePart.None, InputControl.ForKey(Scancode.B)), null))]);

    // What a game can see of a service, the counters included.
    private static string StateOf(ButtonRig rig) => string.Join(
        " | ",
        [
            rig["jump"], rig["run"], rig.Fixed("jump"), rig.Fixed("run"), rig.Stack, rig.Service.Mouse, rig.Rebind?.State,
            rig.Service.IsKeyDown(Scancode.W), System.Text.Encoding.UTF8.GetString(rig.Service.Text), rig.Service.FrameCount,
            rig.Service.FixedStepCount, Text(rig.Service.GetUserBindings()),
        ]);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // A writer with this state at its start.
    private static RecordingWriter ByHand(
        InputMap map, Start start, int capacity = 16 * 1024 * 1024, int textCapacity = 8192, UserBindings? changes = null) => new(capacity, new()
        {
            MapHash = map.ContentHash,
            Contexts = start.Contexts.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            BindingsJson = (changes ?? Bindings(start.Bindings)).ToJson(),
            IsFocused = start.IsFocused,
            IsInWindow = start.IsInWindow,
            TextCapacityBytes = textCapacity,
            MousePosition = new(start.X, start.Y),
            HeldKeys = [.. start.Keys.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(key => key.Split('/'))
                .Select(key => new HeldKey(Enum.Parse<Scancode>(key[0]), new Keycode(key.Length > 1 ? key[1][0] : 0u)))],
            HeldButtons = start.Buttons,
        });

    // Keys are in the order of their scancodes: W/w is one with the keycode of its press.
    private sealed record Start(
        string Contexts = "game",
        string Keys = "",
        MouseButtons Buttons = MouseButtons.None,
        string Bindings = "",
        float X = 0,
        float Y = 0,
        bool IsFocused = true,
        bool IsInWindow = false);
}
