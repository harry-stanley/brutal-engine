using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;
using static BrutalEngine.Input.Tests.InputRecorderTests;

namespace BrutalEngine.Input.Tests;

// The frames that a replayer gives out, and its end.
public sealed partial class ReplayTests
{
    private const string Finished = "The replay is finished: every frame has been given out. Check IsFinished first.";
    private const string Ended = "The replay was ended before its last frame, by another input map or another replayer.";

    // Steps with "; " between them, and what the first replayer says after each: its FrameIndex, and a ! once it is finished.
    // next takes a frame, 2 makes a second replayer, next2 takes one of its frames, and the others are named below.
    [Theory]
    [InlineData(0, "", "0!")]
    [InlineData(0, "next; next", "0! finished; 0! finished")]
    [InlineData(2, "next; next; next; next", "1; 2!; 2! finished; 2! finished")]
    [InlineData(2, "dispose; next; dispose; next", "0; 0 disposed; 0; 0 disposed")]
    [InlineData(1, "next; dispose; next", "1!; 1!; 1! disposed")]
    [InlineData(2, "next; 2; next; next2; next", "1; 1; 1 ended; 1; 1 ended")]
    [InlineData(1, "next; 2; next", "1!; 1!; 1! finished")]
    [InlineData(2, "next; 2; dispose; next2; next2", "1; 1; 1; 1; 1")]
    [InlineData(2, "2; dispose2; next", "0; 0; 0 ended")]
    [InlineData(2, "next; bad; next", "1; 1; 2!")]
    [InlineData(2, "next; same map; next", "1; 1; 2!")]
    [InlineData(2, "next; other map; next; dispose; next", "1; 1; 1 ended; 1; 1 disposed")]
    [InlineData(2, "next; refused map; next", "1; 1; 2!")]
    [InlineData(1, "next; other map; next", "1!; 1!; 1! finished")]
    [InlineData(2, "next; record; next", "1; 1; 2!")]
    public void End_AndMisuse(int frames, string steps, string expected)
    {
        ButtonRig recorded = Rig();
        InputRecorder recorder = recorded.Service.StartRecording(new());
        for (int i = 0; i < frames; i++)
        {
            recorded.Frame("+W");
        }

        InputRecording recording = recorder.ToRecording();
        InputService service = Rig().Service;
        InputReplayer first = InputReplayer.Create(service, recording).Value;
        InputReplayer? second = null;
        List<string> says = [];
        foreach (string step in steps.Split("; "))
        {
            Exception? thrown = Record.Exception(() =>
            {
                switch (step)
                {
                    case "next":
                        _ = first.NextFrame();
                        break;
                    case "dispose":
                        first.Dispose();
                        break;
                    case "2":
                        second = InputReplayer.Create(service, recording).Value;
                        break;
                    case "next2":
                        _ = second!.NextFrame();
                        break;
                    case "dispose2":
                        second!.Dispose();
                        break;
                    case "bad":
                        Assert.False(InputReplayer.Create(service, Recording("map")).IsSuccess);
                        break;
                    case "same map":
                        service.SetMap(Parse(Contexts));
                        break;
                    case "other map":
                        service.SetMap(_earlier);
                        break;
                    case "refused map":
                        _ = Assert.Throws<InvalidOperationException>(() => service.SetMap(Parse("game: jump mouse-wheel:Y")));
                        break;
                    case "record":
                        Assert.True(service.StartRecording(new()).IsRecording);
                        _ = Assert.Throws<InvalidOperationException>(() => InputReplayer.Create(service, recording));
                        break;
                    default:
                        Assert.Empty(step);
                        break;
                }
            });
            string problem = thrown switch
            {
                null => "",
                ObjectDisposedException => " disposed",
                InvalidOperationException { Message: Finished } => " finished",
                InvalidOperationException { Message: Ended } => " ended",
                _ => thrown.ToString(),
            };

            // The service keeps no replayer that is over, or its buffer would stay.
            Assert.False(service.IsReplayedBy(first) && (first.IsFinished || step == "dispose"));
            says.Add(FormattableString.Invariant($"{first.FrameIndex}{(first.IsFinished ? "!" : "")}{problem}"));
        }

        Assert.Equal(expected, string.Join("; ", says));
    }

    // A step before the first recorded frame isn't in the recording. When a context or a binding has changed before it, it reads
    // the pointer with that.
    [Theory]
    [InlineData("push menu; step")]
    [InlineData("step; push menu; step; pop menu")]
    [InlineData("set aim 0 X mouse-position:Y; step; step")]
    [InlineData("push menu; step; steps 3; set point 0 Y mouse-position:X")]
    public void EarlySteps_MadeAgain_ReadTheSame(string early)
    {
        ButtonRig recorded = Rig();
        recorded.Frame("move=1,2");
        InputRecorder recorder = recorded.Service.StartRecording(new());
        _ = Do(recorded, early + "; +W @1");
        string first = ReadsOf(recorded);
        _ = Do(recorded, "-W @2; step");
        string second = ReadsOf(recorded);
        InputRecording recording = recorder.ToRecording();

        foreach (bool isMadeAgain in (bool[])[true, false])
        {
            ButtonRig rig = Rig();
            InputReplayer replayer = InputReplayer.Create(rig.Service, recording).Value;
            _ = Do(rig, isMadeAgain ? early : string.Join("; ", early.Split("; ").Where(call => !call.StartsWith("step", StringComparison.Ordinal))));

            // Without them, the same comes back with the first step of a recorded frame.
            Assert.Equal(0, Play(rig.Service, replayer.NextFrame()));
            Assert.Equal(isMadeAgain, first == ReadsOf(rig));
            Assert.Equal(1, Play(rig.Service, replayer.NextFrame()));
            replayer.Dispose();
            Assert.Equal(second, ReadsOf(rig));
        }
    }

    // The loop of the note, but for its two schedules, which are the game's.
    [Fact]
    public void NoteLoop_Compiles()
    {
        ButtonRig recorded = Rig();
        InputRecorder recorder = recorded.Service.StartRecording(new());
        _ = Do(recorded, "+W @3; step; step; -W @4; +Space @5; step");
        InputService input = Rig().Service;
        List<string> calls = [];

        using InputReplayer replayer = InputReplayer.Create(input, recorder.ToRecording()).Value;
        while (!replayer.IsFinished)
        {
            ReplayFrame frame = replayer.NextFrame();
            input.BeginFrame(frame.Events, frame.FrameDelta);
            for (int i = 0; i < frame.FixedSteps; i++)
            {
                input.BeginFixedStep();
                FixedUpdate();
            }

            Update(frame.FrameDelta);
        }

        Assert.Equal(["step held", "step held", "frame 3 held", "frame 4 idle", "step idle", "frame 5 idle"], calls);

        void FixedUpdate() => calls.Add($"step {Read(input.Fixed, input.GetButton("run")).Split(' ')[0]}");
        void Update(TimeSpan delta) => calls.Add(FormattableString.Invariant($"frame {delta.Ticks} {Read(input.Frame, input.GetButton("run")).Split(' ')[0]}"));
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        const string All = "+W ~W -W text:hé move=1,2 wheel=0,1.5 +mouse:Left -mouse:Left WindowMouseEntered WindowMouseLeft WindowFocusLost WindowFocusGained WindowRestored";
        InputBatch batch = Keys(All);
        ButtonRig recorded = Rig();
        InputRecorder recorder = recorded.Service.StartRecording(new());
        for (int i = 0; i < 1000; i++)
        {
            recorded.Service.MarkBatchesSkipped();
            recorded.Service.BeginFrame(batch.Events, new(i));
            recorded.Service.BeginFixedStep();
        }

        InputService service = Rig().Service;
        InputReplayer replayer = InputReplayer.Create(service, recorder.ToRecording()).Value;
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        // From the first call on: nothing has warmed the replayer up.
        int steps = 0;
        while (!replayer.IsFinished)
        {
            steps += Play(service, replayer.NextFrame());
        }

        long frames = replayer.FrameIndex;
        replayer.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal((1000L, 1000), (frames, steps));
    }

    [Theory]
    [InlineData("InputReplayer.IsFinished")]
    [InlineData("InputReplayer.FrameIndex")]
    [InlineData("InputReplayer.NextFrame")]
    [InlineData("InputReplayer.Dispose")]
    public void Members_OtherThread_Throw(string member)
    {
        ButtonRig recorded = Rig();
        InputRecorder recorder = recorded.Service.StartRecording(new());
        recorded.Frame("+W");
        InputReplayer replayer = InputReplayer.Create(Rig().Service, recorder.ToRecording()).Value;
        string? api = null;

        AssertRefusedOnAnotherThread(() =>
        {
            try
            {
                _ = member switch
                {
                    "InputReplayer.IsFinished" => replayer.IsFinished,
                    "InputReplayer.FrameIndex" => replayer.FrameIndex > 0,
                    "InputReplayer.NextFrame" => replayer.NextFrame().FixedSteps > 0,
                    _ => Dispose(replayer),
                };
            }
            catch (WrongThreadException e)
            {
                api = e.ApiName;
                throw;
            }
        });

        Assert.Equal(member, api);
        Assert.Equal((false, 0L), (replayer.IsFinished, replayer.FrameIndex));
        _ = replayer.NextFrame();
    }

    private static bool Dispose(InputReplayer replayer)
    {
        replayer.Dispose();
        return true;
    }

    // Gives a service a frame and makes its steps, whose number comes back.
    private static int Play(InputService service, ReplayFrame frame)
    {
        service.BeginFrame(frame.Events, frame.FrameDelta);
        for (int i = 0; i < frame.FixedSteps; i++)
        {
            service.BeginFixedStep();
        }

        return frame.FixedSteps;
    }
}
