using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// The last frame, taken back.
public sealed partial class RecordingWriterTests
{
    [Fact]
    public void RemoveLastFrame_LeavesNoTrace()
    {
        InputBatch batch = new InputBatch().In(new(8)).Down(Scancode.W, 'w').Down(Scancode.A, 'a').Text("some text");
        RecordingWriter writer = Writer();
        RecordingWriter other = Writer();
        Assert.True(AddEmpty(writer) && writer.TrySetFixedSteps(3));
        Assert.True(AddEmpty(other) && other.TrySetFixedSteps(3));
        Assert.True(writer.TryAddFrame(batch.Events, new(5), _window, true));
        Assert.True(writer.TrySetFixedSteps(7));

        writer.RemoveLastFrame();

        Assert.Equal((1L, 1L), (writer.FrameCount, other.FrameCount));
        Assert.Equal(other.ToRecording().ToBytes(), writer.ToRecording().ToBytes());

        // The frame before it can't be changed or taken back any more.
        Assert.False(writer.TrySetFixedSteps(9));
        writer.RemoveLastFrame();
        Assert.Equal(other.ToRecording().ToBytes(), writer.ToRecording().ToBytes());

        // The next frame is written as if it had never been there. Its focus event has no payload where the key had one, and its
        // padding lies where the text event had its window.
        InputBatch next = new InputBatch().In(_window).Add(PlatformEventKind.WindowFocusGained).Text("a");
        Assert.True(writer.TryAddFrame(next.Events, new(6), _window, false) && writer.TrySetFixedSteps(1));
        Assert.True(other.TryAddFrame(next.Events, new(6), _window, false) && other.TrySetFixedSteps(1));
        Assert.Equal(other.ToRecording().ToBytes(), writer.ToRecording().ToBytes());
    }

    [Fact]
    public void RemoveLastFrame_BeforeTheFirst_DoesNothing()
    {
        RecordingWriter writer = Writer();
        byte[] empty = writer.ToRecording().ToBytes();

        writer.RemoveLastFrame();
        Assert.Equal(empty, writer.ToRecording().ToBytes());
        Assert.Equal(0, writer.FrameCount);

        // Nor does it take more than the only one.
        Assert.True(AddEmpty(writer));
        writer.RemoveLastFrame();
        writer.RemoveLastFrame();
        Assert.Equal(empty, writer.ToRecording().ToBytes());
        Assert.Equal(0, writer.FrameCount);
    }
}
