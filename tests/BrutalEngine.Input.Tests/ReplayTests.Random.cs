using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;
using static BrutalEngine.Input.Tests.InputRecorderTests;

namespace BrutalEngine.Input.Tests;

// Whole sessions, recorded in one service and replayed into another. A session is what the service is given and what the game
// calls: a frame is a time in ticks and events, after "o" those of a window that isn't the input window.
public sealed partial class ReplayTests
{
    // The committed recording is what this session gives when it starts to record at "start". It was made once, on linux-x64,
    // from InputRecorder.ToRecording().ToBytes(), and its reads are those of the service that recorded it: a line for "start" and
    // one for each call after it.
    private const string Session =
        "@5 +W/w +Space/x move=3,4; step; push menu; set jump 0 key:E; set aim 0 X mouse-position:Y; @7 +mouse:Left WindowMouseEntered; skip; start;"
        + " @166667 ~W ~Space/x; step; @166667 -W +W/w +E; step; step; pop menu; @1 -Space +Space/x wheel=0,0.5; @2 wheel=0,0.5 move=-1.5,2; step;"
        + " push chat; @166666 text:né text:€😀 +Return/r; step; @o3 +S/s text:no move=9,9; pop chat; step; @4 -E +E ~E; step; skip; @5 +A/a move=1,1;"
        + " step; reset jump 0; @6 +D/d -A +Space/x; step; @7 WindowFocusLost; @8 +S/s; step; @9 WindowFocusGained +S/s +mouse:X2; step; rebase; @10 -S;"
        + " @11 +S/s wheel=1,-1.5; step; step; step; push menu; @12 WindowRestored WindowMouseLeft move=0.25,-0.1; step; @9223372036854775807; step";

    private static readonly string[] _events =
    [
        "+W/w", "+W/w", "-W", "~W", "+S/s", "-S", "+A/a", "-A", "+D/d", "-D", "+Space/x", "+Space/x", "-Space", "~Space/x", "+E/x", "-E", "+Return",
        "+W -W", "-Space +Space", "+mouse:Left", "-mouse:Left", "+mouse:X2", "-mouse:X2", "move=1,2", "move=-3,0.5", "wheel=0,0.5", "wheel=0,-1",
        "wheel=1,1.5", "text:hé", "text:x", "WindowFocusLost", "WindowFocusGained", "WindowRestored", "WindowMouseEntered", "WindowMouseLeft",
    ];

    // Some are refused where they come, in the recorded run and in the replay.
    private static readonly string[] _calls =
    [
        "step", "step", "step", "step", "step", "skip", "push menu", "push chat", "push game", "pop", "pop", "set jump 0 key:E", "set jump 2 mouse:Left",
        "set run 0 none", "set aim 0 X mouse-position:Y", "set next 0 mouse-wheel:Y-", "reset jump 0", "reset", "rebase", "same map",
        "listen run", "cancel", "apply keep", "apply swap",
    ];

    [Theory]
    [InlineData(0, 7u, 7u)]
    [InlineData(5, 7u, 1u)]
    [InlineData(20, 7u, 0u)]
    [InlineData(20, 0u, 7u)]
    [InlineData(35, 0u, 0u)]
    public void RandomSession_ReadsTheSame(int start, uint recordedWindow, uint window)
    {
        Gen<string> genFrame = Gen.Select(Gen.Int[0, 9], Gen.Int[0, 100_000], Gen.Int[0, _events.Length - 1].Array[0, 5])
            .Select((other, ticks, events) => $"@{(other == 0 ? "o" : "")}{ticks} {string.Join(' ', events.Select(i => _events[i]))}".TrimEnd());
        var genCall = Gen.Frequency((10, genFrame), (11, Gen.Int[0, _calls.Length - 1].Select(i => _calls[i])));
        int startsWithHeldKeys = 0;
        int skips = 0;
        int othersFrames = 0;

        genCall.Array[start, start + 40].Sample(calls =>
        {
            ButtonRig recorded = Rig(new(recordedWindow));
            foreach (string call in calls[..start])
            {
                _ = Make(recorded, call);
            }

            // Only an operation that has started since then is one of the replay's too.
            recorded.Rebind?.Cancel();
            RebindOperation? before = recorded.Rebind;
            startsWithHeldKeys += recorded.Service.IsKeyDown(Scancode.W) ? 1 : 0;
            InputRecorder recorder = recorded.Service.StartRecording(new());
            List<string> reads = [];
            foreach (string call in calls[start..])
            {
                reads.Add(IsAboutRebindFrom(before, recorded, call) ? "" : Make(recorded, call) + ReadsOf(recorded));
                skips += call == "skip" ? 1 : 0;
                othersFrames += call.StartsWith("@o", StringComparison.Ordinal) ? 1 : 0;
            }

            // A recorder that starts at once records the same again, unless events are left out.
            InputRecording recording = InputRecording.Read(BytesOf(recorder)).Value;
            ButtonRig rig = Rig(new(window));
            using InputReplayer replayer = InputReplayer.Create(rig.Service, recording).Value;
            InputRecorder again = rig.Service.StartRecording(new());
            Assert.Equal(reads, Replay(rig, replayer, calls[start..]));
            Assert.True(replayer.IsFinished);
            if (window != 0 || recordedWindow == 0)
            {
                Assert.Equal(recording.ToBytes(), BytesOf(again));
            }
        }, iter: 400);

        // So the comparison has had the cases that it is for.
        Assert.True(start < 20 || startsWithHeldKeys > 20, $"{startsWithHeldKeys} starts with a held key");
        Assert.True(skips > 100 && othersFrames > 100, $"{skips} skips, {othersFrames} frames of another window");
    }

    [Theory]
    [InlineData(7u)]
    [InlineData(0u)]
    public void CommittedRecording_ReadsTheSame(uint window)
    {
        string[] calls = Session[(Session.IndexOf("start; ", StringComparison.Ordinal) + 7)..].Split("; ");
        InputRecording recording = InputRecording.Read(Fixture("input-recording.bin")).Value;
        ButtonRig rig = Rig(new(window));
        using InputReplayer replayer = InputReplayer.Create(rig.Service, recording).Value;

        List<string> reads = [ReadsOf(rig), .. Replay(rig, replayer, calls)];

        Assert.True(replayer.IsFinished);
        Assert.Equal(CommittedReads(), reads);
    }

    // The format is version 1 as long as the session still gives these bytes.
    [Fact]
    public void CommittedRecording_IsStillWritten()
    {
        ButtonRig rig = Rig(new(7));
        string[] calls = Session.Split("; ");
        int start = Array.IndexOf(calls, "start");
        foreach (string call in calls[..start])
        {
            _ = Make(rig, call);
        }

        InputRecorder recorder = rig.Service.StartRecording(new());
        List<string> reads = [ReadsOf(rig), .. calls[(start + 1)..].Select(call => Make(rig, call) + ReadsOf(rig))];

        Assert.Equal(CommittedReads(), reads);
        Assert.Equal(Fixture("input-recording.bin"), BytesOf(recorder));
    }

    private static string[] CommittedReads() => Encoding.UTF8.GetString(Fixture("input-recording.txt")).TrimEnd('\n').Split('\n');

    private static byte[] Fixture(string name)
    {
        using Stream stream = typeof(ReplayTests).Assembly.GetManifestResourceStream("Fixtures/" + name)!;
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // Makes the calls again, but takes the frames, their skips and their steps from the replayer. The steps before the first
    // frame are the game's own.
    private static List<string> Replay(ButtonRig rig, InputReplayer replayer, string[] calls)
    {
        List<string> reads = [];
        bool isStarted = false;
        int stepsLeft = 0;
        foreach (string call in calls)
        {
            string outcome = "";
            if (call[0] == '@')
            {
                Assert.Equal(0, stepsLeft);
                ReplayFrame frame = replayer.NextFrame();
                Assert.Equal(TicksOf(call), frame.FrameDelta.Ticks);
                rig.Service.BeginFrame(frame.Events, frame.FrameDelta);
                (isStarted, stepsLeft) = (true, frame.FixedSteps);
            }
            else if (call != "skip" && !IsAboutRebindFrom(null, rig, call))
            {
                stepsLeft -= isStarted && call == "step" ? 1 : 0;
                outcome = Make(rig, call);
            }
            else if (call != "skip")
            {
                reads.Add("");
                continue;
            }

            reads.Add(outcome + ReadsOf(rig));
        }

        Assert.Equal(0, stepsLeft);
        return reads;
    }

    // Whether a call is for the operation from before the recording, or for none.
    private static bool IsAboutRebindFrom(RebindOperation? before, ButtonRig rig, string call) =>
        rig.Rebind == before && (call == "cancel" || call.StartsWith("apply", StringComparison.Ordinal));

    private static long TicksOf(string frame) => long.Parse(frame.Split(' ')[0].TrimStart('@', 'o'), System.Globalization.CultureInfo.InvariantCulture);

    // Makes a call, and gives the type of the exception when it is refused.
    private static string Make(ButtonRig rig, string call)
    {
        Exception? refused = Record.Exception(() =>
        {
            if (call[0] == '@')
            {
                string[] parts = call.Split(' ', 2);
                rig.Service.BeginFrame(Keys(parts.Length > 1 ? parts[1] : "", new(parts[0][1] == 'o' ? 5u : 7u)).Events, new(TicksOf(call)));
            }
            else if (call == "pop")
            {
                rig.Service.PopContext(rig.Service.GetContextAt(rig.Service.ContextDepth - 1));
            }
            else if (call == "same map")
            {
                rig.Service.SetMap(Parse(Contexts));
            }
            else
            {
                _ = Do(rig, call);
            }
        });
        return refused is null ? "" : refused.GetType().Name + " ";
    }
}
