using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ApplyUserBindingsTests;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// The frames, the end of a recording and its copies.
public sealed partial class InputRecorderTests
{
    // A call with an @ is a frame, and the number is its time in ticks. In the recording, # has its fixed steps, and ! says that
    // batches were skipped before it.
    [Theory]
    [InlineData("+W/w @5", "+W/w @5")]
    [InlineData("+W @5; step; -W @7; step; step; step; @9", "+W @5 #1; -W @7 #3; @9")]
    [InlineData("@1; step; step; step", "@1 #3")]
    [InlineData("step; step; +W @1; step", "+W @1 #1")]
    [InlineData("skip; +W @1; @2; skip; skip; step; -W @3", "+W @1 !; @2 #1; -W @3 !")]
    [InlineData("text:hé +Space text:llo @1; move=1,2 wheel=0,1.5 +mouse:Left ~W @2", "text:hé +Space text:llo @1; move=1,2 wheel=0,1.5 +mouse:Left ~W @2")]

    // What the service ignores is in it too, since a replay ignores it again.
    [InlineData("WindowFocusLost WindowMouseEntered @1; +W @2; WindowFocusGained @3", "WindowFocusLost WindowMouseEntered @1; +W @2; WindowFocusGained @3")]

    // The game's own calls aren't.
    [InlineData("@1; push menu; set jump 0 key:E; rebase; step; +E @2; reset; pop menu; step", "@1 #1; +E @2 #1")]
    [InlineData("@1; listen jump; step; +F2 @2; step; apply keep; -F2 @3", "@1 #1; +F2 @2 #1; -F2 @3")]
    public void Frames_AreStored(string calls, string frames)
    {
        // The step and the skipped batch from before the start aren't in it either, as a frame has come since.
        ButtonRig rig = new(_map);
        ButtonRig other = new(_map);
        _ = Do(rig, "skip; @1; step");
        _ = Do(other, "skip; @1; step; rebase");
        InputRecorder recorder = rig.Service.StartRecording(new());
        byte[] expected = Add(ByHand(_map, new()), frames);

        _ = Do(rig, calls);
        _ = Do(other, calls);

        Assert.Equal(expected, BytesOf(recorder));
        Assert.Equal((true, false, frames.Split("; ").Length), (recorder.IsRecording, recorder.IsTruncated, (int)recorder.FrameCount));
        Assert.Equal(StateOf(other), StateOf(rig));

        // Stopped, it stays as it is: neither steps nor frames count any more.
        recorder.Stop();
        _ = Do(rig, "step; +Space @4; step");
        recorder.Stop();
        Assert.Equal(expected, BytesOf(recorder));
        Assert.Equal((false, false, frames.Split("; ").Length), (recorder.IsRecording, recorder.IsTruncated, (int)recorder.FrameCount));
    }

    [Fact]
    public void Events_OfAnotherWindow_AreMarked()
    {
        ButtonRig rig = new(_map, window: new(7));
        InputRecorder recorder = rig.Service.StartRecording(new());
        InputBatch batch = new InputBatch().In(new(7)).Down(Scancode.W).In(new(8)).Down(Scancode.Space);

        rig.Frame(batch);

        RecordingWriter writer = ByHand(_map, new());
        Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.Zero, new(7), false));
        Assert.Equal(writer.ToRecording().ToBytes(), BytesOf(recorder));
    }

    [Theory]
    [InlineData("delta")]
    [InlineData("text")]
    [InlineData("thread")]
    public void FailedFrame_IsNotStored(string failure)
    {
        // Batches were skipped before the frame that fails, so before the next one too. Its steps are those of the frame before.
        ButtonRig rig = new(_map);
        ButtonRig other = new(_map);
        InputRecorder recorder = Do(rig, "start; +W/w @1; step; skip")!;
        _ = Do(other, "start; +W/w @1; step; skip");
        PlatformEventHeader header = new(PlatformEventKind.TextInput, default, 0);

        switch (failure)
        {
            case "delta":
                _ = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Service.BeginFrame(Keys("+Space").Events, new(-1)));
                break;
            case "text":
                // No buffer of the platform makes such a batch. Without a recorder, the press before the text counts.
                var press = PlatformEvent.CreateKey(new(PlatformEventKind.KeyDown, default, 0), new() { Scancode = Scancode.Space });
                var text = PlatformEvent.CreateText(header, new(0, 5));
                _ = Assert.Throws<ArgumentException>(() => rig.Service.BeginFrame(Forge([press, text], "four"u8, false), new(3)));
                InputService without = new(new() { Map = _map });
                _ = Assert.Throws<ArgumentException>(() => without.BeginFrame(Forge([press, text], "four"u8, false), new(3)));
                Assert.True(without.IsKeyDown(Scancode.Space));
                break;
            default:
                AssertRefusedOnAnotherThread(() => rig.Service.BeginFrame(Keys("+Space").Events, new(3)));
                break;
        }

        Assert.Equal(StateOf(other), StateOf(rig));
        Assert.Equal((true, 1L), (recorder.IsRecording, recorder.FrameCount));
        _ = Do(rig, "step; -W @2; step");
        _ = Do(other, "step; -W @2; step");
        Assert.Equal(StateOf(other), StateOf(rig));
        Assert.Equal(Add(ByHand(_map, new()), "+W/w @1 #2; -W @2 #1 !"), BytesOf(recorder));
    }

    // A frame of 64 events takes 2,584 bytes.
    [Theory]
    [InlineData(0, 26)]
    [InlineData(-1, 25)]
    [InlineData(2583, 26)]
    public void FullBuffer_EndsAtAWholeFrame(int more, int frames)
    {
        ButtonRig rig = new(_map);
        ButtonRig other = new(_map);
        RecordingWriter writer = ByHand(_map, new());
        int capacity = writer.ToRecording().ToBytes().Length + (26 * 2584) + more;
        InputRecorder recorder = rig.Service.StartRecording(new() { CapacityBytes = capacity });
        string batch = string.Join(' ', Enumerable.Repeat("+W -W", 32));
        for (int i = 0; i < frames; i++)
        {
            _ = Do(rig, batch + " @1; step");
            _ = Do(other, batch + " @1; step");
        }

        Assert.Equal((true, false, frames), (recorder.IsRecording, recorder.IsTruncated, (int)recorder.FrameCount));
        byte[] expected = Add(writer, string.Join("; ", Enumerable.Repeat(batch + " @1 #1", frames)));
        Assert.Equal(expected, BytesOf(recorder));

        // The next one doesn't fit, and what comes then isn't recorded, the smallest frame included. The service goes on.
        foreach (string calls in (string[])[batch + " @1", "step; step", "@1; step"])
        {
            _ = Do(rig, calls);
            _ = Do(other, calls);
            Assert.Equal((calls, StateOf(other)), (calls, StateOf(rig)));
            Assert.Equal((false, true, frames), (recorder.IsRecording, recorder.IsTruncated, (int)recorder.FrameCount));
            Assert.Equal(expected, BytesOf(recorder));
        }

        recorder.Stop();
        Assert.True(recorder.IsTruncated);
        Assert.True(rig.Service.StartRecording(new()).IsRecording);
    }

    [Theory]
    [InlineData(65_535, true)]
    [InlineData(65_536, false)]
    [InlineData(65_537, false)]
    public void FrameWithTooManySteps_IsLeftOut(int steps, bool isStored)
    {
        ButtonRig rig = new(_map);
        InputRecorder recorder = Do(rig, "start; +W @1; step; -W @2")!;
        for (int i = 0; i < steps; i++)
        {
            rig.Service.BeginFixedStep();
        }

        byte[] expected = Add(ByHand(_map, new()), "+W @1 #1" + (isStored ? "; -W @2 #65535" : ""));
        Assert.Equal(expected, BytesOf(recorder));
        Assert.Equal((isStored, !isStored, isStored ? 2L : 1L), (recorder.IsRecording, recorder.IsTruncated, recorder.FrameCount));

        // With the next frame the count starts again, or nothing is recorded any more.
        _ = Do(rig, "@3; step");
        Assert.Equal(isStored ? 3L : 1L, recorder.FrameCount);
        Assert.Equal(isStored, !expected.AsSpan().SequenceEqual(BytesOf(recorder)));
        Assert.Equal(steps + 2, rig.Service.FixedStepCount);
    }

    [Theory]
    [InlineData("map game: jump key:E", true)]
    [InlineData("map " + Contexts, false)]
    [InlineData("name", true)]
    [InlineData("throws", false)]
    public void SetMap_EndsIt(string call, bool ends)
    {
        ButtonRig rig = new(_map);
        InputRecorder recorder = Do(rig, "start; +W @1; step")!;

        switch (call)
        {
            case "name":
                rig.Service.SetMap(Named("other", Contexts));
                break;
            case "throws": // because jump is an axis in it
                _ = Assert.Throws<InvalidOperationException>(() => rig.Call("map game: jump axis1d=key:A,key:D"));
                break;
            default:
                rig.Call(call);
                break;
        }

        Assert.Equal((!ends, ends), (recorder.IsRecording, recorder.IsTruncated));
        _ = Do(rig, "step; -W @2");
        Assert.Equal(Add(ByHand(_map, new()), ends ? "+W @1 #1" : "+W @1 #2; -W @2"), BytesOf(recorder));
        recorder.Stop();
        Assert.Equal(ends, recorder.IsTruncated);
        InputRecording next = InputRecording.Read(BytesOf(rig.Service.StartRecording(new()))).Value;
        Assert.Equal(rig.Service.Map.ContentHash.ToArray(), next.MapHash.ToArray());
    }

    [Fact]
    public void SetMap_WhoseLogFails_EndsItToo()
    {
        ButtonRig rig = new(_map, sink: new RecordingSink { Failure = new InsufficientMemoryException() });
        InputRecorder recorder = Do(rig, "set run 0 key:E; start; +W @1")!;

        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Call("map game: jump key:E"));

        Assert.Equal((false, true, 1L), (recorder.IsRecording, recorder.IsTruncated, recorder.FrameCount));
    }

    [Fact]
    public void SetMap_AfterTheEnd_ChangesNothing()
    {
        ButtonRig rig = new(_map);
        InputRecorder recorder = Do(rig, "start; +W @1")!;
        recorder.Stop();

        rig.Call("map game: jump key:E");

        Assert.False(recorder.IsTruncated);
    }

    [Fact]
    public void Recordings_AreIndependent()
    {
        ButtonRig rig = new(_map);
        InputRecorder first = Do(rig, "start; +W/w @1; step")!;
        InputRecording middle = first.ToRecording();
        byte[] middleBytes = middle.ToBytes();
        Assert.Equal(middleBytes, BytesOf(first));
        _ = Do(rig, "step; +Space @2");
        byte[] firstBytes = Add(ByHand(_map, new()), "+W/w @1 #2; +Space @2");
        Assert.Equal(firstBytes, BytesOf(first));
        first.Stop();

        // The second one starts with what is held now. The batches were skipped before its start, and so before its first frame.
        InputRecorder second = Do(rig, "skip; start; -W @3; step")!;
        first.Stop();

        Assert.Equal((false, true), (first.IsRecording, second.IsRecording));
        Assert.Equal(Add(ByHand(_map, new(Keys: "W/w Space")), "-W @3 #1 !"), BytesOf(second));
        Assert.Equal(firstBytes, BytesOf(first));
        Assert.Equal(middleBytes, middle.ToBytes());
        Assert.Equal((2L, 1L), (first.FrameCount, middle.FrameCount));
        Assert.Equal(Add(ByHand(_map, new()), "+W/w @1 #1"), middleBytes);
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        const string All = "+W ~W -W text:hé move=1,2 wheel=0,1.5 +mouse:Left -mouse:Left WindowMouseEntered WindowMouseLeft WindowFocusLost WindowFocusGained";
        InputBatch batch = Keys(All);

        // Without a warm-up for the recorder: only the frames themselves have run before.
        ButtonRig rig = new(_map);
        ButtonRig small = new(_map);
        ButtonRig stepped = new(_map);
        Assert.Equal(3, Exercise(rig, batch, 1) + Exercise(small, batch, 1) + Exercise(stepped, batch, 1));
        InputRecorder recorder = rig.Service.StartRecording(new());
        InputRecorder full = small.Service.StartRecording(new() { CapacityBytes = Smallest });
        InputRecorder left = Do(stepped, "start; @1; steps 65535")!;
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        int frames = Exercise(rig, batch, 1000) + Exercise(small, batch, 1000);
        stepped.Service.BeginFixedStep();
        bool isRecording = recorder.IsRecording && !full.IsRecording && !left.IsRecording;
        bool isTruncated = !recorder.IsTruncated && full.IsTruncated && left.IsTruncated;
        long counted = recorder.FrameCount + left.FrameCount;
        recorder.Stop();

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal((2000, true, true, 1000L), (frames, isRecording, isTruncated, counted));
        Assert.InRange(full.FrameCount, 1, 999);
        Assert.All([recorder, full, left], ended => Assert.NotEmpty(BytesOf(ended)));
    }

    private static int Exercise(ButtonRig rig, InputBatch batch, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            rig.Service.MarkBatchesSkipped();
            rig.Service.BeginFrame(batch.Events, new(1));
            rig.Service.BeginFixedStep();
        }

        return frames;
    }

    // Makes calls, with "; " between them, and gives the last recorder that one of them started. Beside those of ButtonRig.Call:
    // start, skip, steps 7, load with entries of a file, many with a number of changes for _large, and frames with their time.
    internal static InputRecorder? Do(ButtonRig rig, string calls)
    {
        InputRecorder? recorder = null;
        foreach (string call in calls.Split("; ", StringSplitOptions.RemoveEmptyEntries))
        {
            string[] words = call.Split(' ', 2);
            switch (words[0])
            {
                case "start":
                    recorder = rig.Service.StartRecording(new() { CapacityBytes = Smallest });
                    break;
                case "skip":
                    rig.Service.MarkBatchesSkipped();
                    break;
                case "steps":
                    for (int i = Number(words[1]); i > 0; i--)
                    {
                        rig.Service.BeginFixedStep();
                    }

                    break;
                case "load":
                    _ = rig.Service.ApplyUserBindings(Bindings(words[1].Replace(" & ", "; ", StringComparison.Ordinal)));
                    break;
                case "many":
                    _ = rig.Service.ApplyUserBindings(Changes(Number(words[1])));
                    break;
                default:
                    if (call.Contains('@', StringComparison.Ordinal))
                    {
                        (InputBatch batch, TimeSpan delta, _, _) = Parts(call);
                        rig.Service.BeginFrame(batch.Events, delta);
                    }
                    else
                    {
                        rig.Call(call);
                    }

                    break;
            }
        }

        return recorder;
    }

    private static byte[] Add(RecordingWriter writer, string frames)
    {
        foreach (string frame in frames.Split("; "))
        {
            (InputBatch batch, TimeSpan delta, int steps, bool isSkipped) = Parts(frame);
            Assert.True(writer.TryAddFrame(batch.Events, delta, default, isSkipped));
            Assert.True(writer.TrySetFixedSteps(steps));
        }

        return writer.ToRecording().ToBytes();
    }

    private static (InputBatch Batch, TimeSpan Delta, int Steps, bool IsSkipped) Parts(string frame)
    {
        ILookup<char, string> words = frame.Split(' ').ToLookup(word => word[0] is '@' or '#' or '!' ? word[0] : ' ');
        string steps = words['#'].SingleOrDefault("#0");
        return (Keys(string.Join(' ', words[' '])), new(Number(words['@'].Single()[1..])), Number(steps[1..]), words['!'].Any());
    }

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern PlatformEventBatch Forge(ReadOnlySpan<PlatformEvent> events, ReadOnlySpan<byte> text, bool hasDeferredEvents);
}
