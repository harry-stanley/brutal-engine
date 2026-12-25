using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Input.Tests.Recording;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ApplyUserBindingsTests;
using static BrutalEngine.Input.Tests.ButtonRig;
using static BrutalEngine.Input.Tests.InputRecorderTests;

namespace BrutalEngine.Input.Tests;

// InputReplayer: the state that a replay starts from, what Create refuses, and the events of the frames.
public sealed partial class ReplayTests
{
    private const string Game =
        "game: ~jump key:Space or keycode:x; run key:W; move axis2d=key:W,key:S,key:A,key:D;"
        + " aim vector2=mouse-position:X,mouse-position:Y; scroll mouse-wheel:Y; next mouse-wheel:Y+";

    private const string Contexts = Game + " | menu: ok key:Space; point vector2=mouse-position:X,mouse-position:Y | chat text: send key:Return";

    // What a service has done before the replay. Every part of the first one has to go: pending edges, half a notch and a skip,
    // and an entry that the map can't take. A rebind that has been applied doesn't stand in the way. In the second one no key can
    // be held.
    private const string Used =
        "listen run; +F2; apply keep; load run 0 key:Q & gone 0 key:F; push menu; push chat; WindowMouseEntered +S/s +W/q +mouse:Right +Q +Q text:x wheel=0,1.5 move=7,8; skip";

    private const string Unfocused = "WindowFocusLost";

    private static readonly InputMap _map = Parse(Contexts);

    // The service has had this one before, which has the contexts in another order, and one more.
    private static readonly InputMap _earlier = Parse("gone: old key:F2 | chat: send key:Return | menu: ok key:Space | game: jump key:Space");

    private static readonly string[] _actions = ["jump", "run", "move", "aim", "scroll", "next", "ok", "point", "send"];

    [Theory]
    [InlineData("")]
    [InlineData("push menu")]
    [InlineData("pop game; push chat; push game; push menu")]
    [InlineData("pop game")]
    [InlineData("+W/w +Space/x +Sleep")]
    [InlineData("+mouse:Left +mouse:X2")]
    [InlineData("move=1.5,-2")]
    [InlineData("WindowMouseEntered")]
    [InlineData("WindowFocusLost")]
    [InlineData("set jump 0 key:E; set jump 2 mouse:Left; set run 0 none; set move 0 Up key:Q; set move 0 Down key:Z")]
    [InlineData("load jump 0 key:E & gone 0 key:F & run 0 ?pad:A")]
    [InlineData("push menu; push chat; set jump 0 key:E; WindowMouseEntered +W/w +Space/x +E +E/x +mouse:Right move=3,4 wheel=0,0.5 text:hi")]
    public void RecordingAfterCreate_StartsTheSame(string calls)
    {
        foreach (string before in (string[])["", Used, Unfocused])
        {
            ButtonRig recorded = Rig();
            _ = Do(recorded, calls);
            byte[] bytes = BytesOf(recorded.Service.StartRecording(new()));
            InputRecording recording = InputRecording.Read(bytes).Value;
            ButtonRig rig = Rig();
            _ = Do(rig, before);
            (long Frames, long Steps, long Cuts) counts = (rig.Service.FrameCount, rig.Service.FixedStepCount, rig.Service.TruncatedTextCount);

            Assert.True(InputReplayer.Create(rig.Service, recording).IsSuccess);

            Assert.Equal(ReadsOf(recorded), ReadsOf(rig));
            Assert.Equal(recording.Start.BindingsJson, rig.Service.GetUserBindings().ToJson());
            Assert.Equal(counts, (rig.Service.FrameCount, rig.Service.FixedStepCount, rig.Service.TruncatedTextCount));

            // Everything, the keycodes of held keys too.
            InputRecorder again = rig.Service.StartRecording(new());
            Assert.Equal(bytes, BytesOf(again));

            // What is held drives nothing until it goes down again, half a notch isn't one, and nothing is let go by a skip.
            foreach (string next in (string[])["wheel=0,0.5 ~W ~E", "step", "-W -Space -E +W +Space/x +Q +E move=1,1", "step", "WindowFocusGained +W", "step"])
            {
                recorded.Call(next);
                rig.Call(next);
                Assert.Equal((next, ReadsOf(recorded)), (next, ReadsOf(rig)));
            }
        }
    }

    // A recording as text: its differences from one that fits, with "; " between them.
    [Theory]
    [InlineData("map", "", "InvalidData: input recording: recorded with a different input map than 'map'")]
    [InlineData("text 1024", "", "InvalidData: input recording: recorded with InputOptions.TextCapacityBytes 1024, and the service has 8192")]
    [InlineData("text 8193", "", "InvalidData: input recording: recorded with InputOptions.TextCapacityBytes 8193, and the service has 8192")]
    [InlineData("contexts game nowhere", "", "InvalidData: input recording: context 'nowhere' isn't in input map 'map'")]
    [InlineData("contexts gone game", "", "InvalidData: input recording: context 'gone' isn't in input map 'map'")]
    [InlineData("contexts nowhere gone", "", "InvalidData: input recording: context 'nowhere' isn't in input map 'map'")]
    [InlineData("of other", "", "InvalidData: input recording: its changed bindings are those of input map 'other', and the service has 'map'")]
    [InlineData("bind run 0 key:E & old 0 key:E", "", "InvalidData: input recording: changed binding 'old' binding 0: the map has no such action")]
    [InlineData("bind move 0 Up mouse-delta:X", "", "InvalidData: input recording: changed binding 'move' binding 0 part Up: Binding 0 of action 'move' can't have 'mouse-delta:X': MouseDelta control, expected a button-like control for an Axis2D part")]
    [InlineData("bind run 0 key:E & jump 0 key:E & run 0 key:Q", "", "InvalidData: input recording: changed binding 'run' binding 0: a change before it has the same slot")]
    [InlineData("bind run 0 key:E & jump 1 ?pad:A", "", "Unsupported: input recording: changed binding 'jump' binding 1: 'pad:A' isn't a control that this version knows, recorded by a newer engine")]
    [InlineData("bind jump 1 ?pad:\n0123456789012345678901234567890123456789", "", "Unsupported: input recording: changed binding 'jump' binding 1: 'pad:\\u000A01234567890123456789012345678901234...' isn't a control that this version knows, recorded by a newer engine")]
    [InlineData("", "listen jump", "Can't start a replay during a rebind: apply or cancel it first.")]
    [InlineData("", "listen jump; +F2", "Can't start a replay during a rebind: apply or cancel it first.")]
    [InlineData("", "start", "Can't start a replay: a recorder still records. Stop it first.")]

    // Two at once, so the first of them counts.
    [InlineData("map; text 1024", "", "InvalidData: input recording: recorded with a different input map than 'map'")]
    [InlineData("text 1024; contexts gone", "", "InvalidData: input recording: recorded with InputOptions.TextCapacityBytes 1024, and the service has 8192")]
    [InlineData("contexts gone; of other", "", "InvalidData: input recording: context 'gone' isn't in input map 'map'")]
    [InlineData("of other; bind old 0 key:E", "", "InvalidData: input recording: its changed bindings are those of input map 'other', and the service has 'map'")]
    [InlineData("bind old 0 ?pad:A", "", "InvalidData: input recording: changed binding 'old' binding 0: the map has no such action")]
    [InlineData("bind jump 0 ?pad:A & old 0 key:E", "", "Unsupported: input recording: changed binding 'jump' binding 0: 'pad:A' isn't a control that this version knows, recorded by a newer engine")]
    [InlineData("bind run 0 key:E & run 0 ?pad:A", "", "InvalidData: input recording: changed binding 'run' binding 0: a change before it has the same slot")]
    [InlineData("bind old 0 key:E", "listen jump", "InvalidData: input recording: changed binding 'old' binding 0: the map has no such action")]
    [InlineData("map", "start", "InvalidData: input recording: recorded with a different input map than 'map'")]
    [InlineData("", "start; listen jump", "Can't start a replay during a rebind: apply or cancel it first.")]
    public void Mismatch_ChangesNothing(string recording, string calls, string expected)
    {
        // The rebind comes last, because a key of the others would end it.
        string all = calls.Contains("listen", StringComparison.Ordinal) ? $"{Used}; {calls}" : $"{calls}; {Used}";
        (ButtonRig rig, ButtonRig other) = (Rig(), Rig());
        (InputRecorder? recorder, InputRecorder? otherRecorder) = (Do(rig, all), Do(other, all));
        InputRecording refused = Recording(recording);

        Result<InputReplayer> result = default;
        Exception? thrown = Record.Exception(() => { result = InputReplayer.Create(rig.Service, refused); });

        Assert.Equal(expected, thrown?.Message ?? result.Error.ToString());
        Assert.Equal(expected.StartsWith("Can't", StringComparison.Ordinal), thrown is InvalidOperationException);
        foreach (string next in (string[])["same", "", "step", "-W -S text:y wheel=0,0.5", "step"])
        {
            if (next != "same")
            {
                rig.Call(next);
                other.Call(next);
            }

            Assert.Equal((next, ReadsOf(other), other.Rebind?.State), (next, ReadsOf(rig), rig.Rebind?.State));
            Assert.Equal(Text(other.Service.GetUserBindings()), Text(rig.Service.GetUserBindings()));
        }

        Assert.Equal(recorder?.IsRecording, otherRecorder?.IsRecording);
        if (recorder is not null)
        {
            Assert.Equal(BytesOf(otherRecorder!), BytesOf(recorder));
            recorder.Stop();
        }

        // One that fits works then, also after a rebind that is over.
        rig.Rebind?.Cancel();
        Assert.True(InputReplayer.Create(rig.Service, Recording("")).IsSuccess);
    }

    // Each frame is the window its events are in, then the events: i for the recorded service's input window, o for another one
    // and n for none. 0 stands for a service without an input window.
    [Theory]
    [InlineData(7u, 7u)]
    [InlineData(7u, 1u)]
    [InlineData(1u, uint.MaxValue)]
    [InlineData(7u, 0u)]
    [InlineData(0u, 7u)]
    [InlineData(0u, 0u)]
    public void Windows_AreMapped(uint recordedWindow, uint window)
    {
        string[] frames =
        [
            "i +W/w +Space/x +mouse:Left +mouse:Right text:a move=1,2 wheel=0,1 WindowMouseEntered", "o -W -mouse:Left", "o +S +mouse:X1", "o text:b",
            "o move=3,4", "o wheel=0,1", "o ~Space", "o WindowMouseLeft", "o WindowFocusLost", "o WindowRestored", "o WindowFocusGained",
            "n +D text:c move=5,6 wheel=0,-1 ~Space", "n -mouse:Right", "i WindowMouseLeft", "o WindowMouseEntered", "i WindowFocusLost",
            "n +A", "i WindowFocusGained", "i +A", "i WindowRestored",
        ];
        ButtonRig recorded = Rig(new(recordedWindow));
        InputRecorder recorder = recorded.Service.StartRecording(new());
        List<string> reads = [];
        foreach (string frame in frames)
        {
            recorded.Frame(Keys(frame[2..], frame[0] switch { 'i' => new(recordedWindow == 0 ? 7 : recordedWindow), 'o' => new(5), _ => default }));
            reads.Add(ReadsOf(recorded));
        }

        InputRecording recording = recorder.ToRecording();
        ButtonRig rig = Rig(new(window));
        InputReplayer replayer = InputReplayer.Create(rig.Service, recording).Value;
        for (int i = 0; i < frames.Length; i++)
        {
            PlatformEventBatch batch = replayer.NextFrame().Events;
            rig.Service.BeginFrame(batch, TimeSpan.Zero);

            Assert.Equal((frames[i], reads[i]), (frames[i], ReadsOf(rig)));

            // With an input window, the ids say which events are its own. The other one is the smallest there can be.
            if (window != 0)
            {
                bool isOther = recordedWindow != 0 && frames[i][0] == 'o';
                Assert.Equal(frames[i].Split(' ').Length - 1, batch.Events.Length);
                Assert.All(batch.Events.ToArray(), e => Assert.Equal((frames[i], isOther ? (window == 1 ? 2u : 1u) : window), (frames[i], e.Window.Value)));
            }
        }
    }

    // Written again from what is read, a recording has the same bytes: every field of the start and of each kind of event.
    [Theory]
    [InlineData("empty")]
    [InlineData("start state")]
    [InlineData("16 contexts")]
    [InlineData("all keys held")]
    [InlineData("many bindings")]
    [InlineData("window kinds")]
    [InlineData("input kinds")]
    [InlineData("three frames")]
    [InlineData("most events")]
    [InlineData("most text")]
    public void WrittenRecordings_AreRebuilt(string name)
    {
        WindowId window = new(9);
        InputRecording recording = name == "most text" ? MostText() : RecordingWriterTests.Written(name);
        RecordingStart start = recording.Start;
        RecordingWriter writer = new(8 * 1024 * 1024, in start);
        ReplayEvents events = new(recording.Frames, window);
        RecordingFrames frames = recording.Frames;
        while (frames.MoveNext())
        {
            Assert.True(writer.TryAddFrame(events.BatchOf(in frames), frames.FrameDelta, window, frames.BatchesSkipped));
            Assert.True(writer.TrySetFixedSteps(frames.FixedSteps));
        }

        Assert.Equal(recording.ToBytes(), writer.ToRecording().ToBytes());
    }

    // No read shows it, but a key that is up has no keycode.
    [Fact]
    public void RestoredDevices_ForgetOldKeycodes()
    {
        DeviceRig rig = new(default);
        rig.Frame(new InputBatch().Down(Scancode.W, 'w'));
        Assert.Equal('w', rig.Devices.KeycodeOf(Scancode.W).Value);

        rig.Devices.Restore(Recording("").Start);

        Assert.Equal(default, rig.Devices.KeycodeOf(Scancode.W));
    }

    [Fact]
    public void Create_NullOrOtherThread_Throws()
    {
        InputService service = Rig().Service;
        InputRecording recording = Recording("");

        Assert.Equal("input", Assert.Throws<ArgumentNullException>(() => InputReplayer.Create(null!, null!)).ParamName);
        Assert.Equal("recording", Assert.Throws<ArgumentNullException>(() => InputReplayer.Create(service, null!)).ParamName);
        AssertRefusedOnAnotherThread(() => InputReplayer.Create(service, null!));
        AssertRefusedOnAnotherThread(() => InputReplayer.Create(service, recording));
    }

    private static ButtonRig Rig(WindowId window = default)
    {
        ButtonRig rig = new(_earlier, ["game"], window: window);
        rig.Service.SetMap(_map);
        return rig;
    }

    // As much text as a frame can have, in one event. The frame before it has the most events, so neither has both.
    private static InputRecording MostText()
    {
        RecordingWriter writer = new(4 * 1024 * 1024, new() { MapHash = _map.ContentHash, BindingsJson = Bindings("").ToJson(), TextCapacityBytes = 8192 });
        InputBatch keys = new();
        for (int i = 0; i < 1000; i++)
        {
            _ = keys.Down(Scancode.W);
        }

        PlatformEventBuffer text = new(64, 1024 * 1024);
        text.AddText(new(9), 5, Encoding.UTF8.GetBytes(new string('é', 512 * 1024)));
        Assert.True(writer.TryAddFrame(keys.Events, TimeSpan.Zero, default, false));
        Assert.True(writer.TryAddFrame(text.AsBatch(), TimeSpan.Zero, default, false));
        return writer.ToRecording();
    }

    // A recording without a frame that a new service can replay, but for the differences in the text.
    private static InputRecording Recording(string differences)
    {
        var parts = differences.Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split(' ', 2)).ToDictionary(part => part[0], part => part[^1]);
        string bindings = parts.GetValueOrDefault("bind", "").Replace(" & ", "; ", StringComparison.Ordinal);
        return InputRecording.Read(new RecordingWriter(64 * 1024, new()
        {
            MapHash = (parts.ContainsKey("map") ? Parse(Game) : _map).ContentHash,
            Contexts = parts.GetValueOrDefault("contexts", "game").Split(' '),
            BindingsJson = Bindings(bindings, parts.GetValueOrDefault("of", "map")).ToJson(),
            IsFocused = true,
            TextCapacityBytes = int.Parse(parts.GetValueOrDefault("text", "8192"), System.Globalization.CultureInfo.InvariantCulture),
        }).ToRecording().ToBytes()).Value;
    }

    private static string Invariant(MouseSnapshot mouse) => FormattableString.Invariant($"{mouse.Position} {mouse.Buttons} {mouse.IsInWindow}");

    // What a game reads: both views of every action, the raw state, the text and the stack.
    private static string ReadsOf(ButtonRig rig) => string.Join(
        " | ",
        [
            .. _actions.Select(action => $"{action} {rig[action]} / {rig.Fixed(action)}"),
            rig.Stack, Invariant(rig.Service.Mouse), string.Join(' ', Enumerable.Range(1, 511).Select(key => (Scancode)key).Where(rig.Service.IsKeyDown)),
            Encoding.UTF8.GetString(rig.Service.Text), rig.Service.WantsTextInput,
        ]);
}
