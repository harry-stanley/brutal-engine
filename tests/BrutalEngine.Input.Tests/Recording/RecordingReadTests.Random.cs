using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// Hostile bytes, and what reading and walking allocate.
public sealed partial class RecordingReadTests
{
    // Each length and count at its largest, and those that would wrap around once they are multiplied or added. The 65,535
    // held keys alone would be 512 KiB, and the 32-bit ones ask for gigabytes.
    [Theory]
    [InlineData("12:FFFFFFFF")]
    [InlineData("48:FFFFFFFFFFFFFFFF")]
    [InlineData("64:FF")]
    [InlineData("67:FF")]
    [InlineData("69:FFFFFFFF")]
    [InlineData("140:FFFF")]
    [InlineData("168:FFFFFFFF")]
    [InlineData("168:67666606")] // 40 times this is 2^32 + 24
    [InlineData("176:FFFFFFFF")]
    [InlineData("248:FFFFFFFFFFFFFFFF")]
    [InlineData("252:FFFFFFFF")]
    [InlineData("412:FDFFFFFF")] // with its offset, 3, this is 2^32
    [InlineData("168:FFFFFFFF 176:FFFFFFFF")]
    public void HugeCounts_CostNothing(string changes)
    {
        byte[] bytes = Changed(changes);
        _ = InputRecording.Read(bytes);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        Result<InputRecording> result = InputRecording.Read(bytes);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.InRange(allocated, 0, 8 * 1024);
    }

    // The copy of the bytes, and little more: 65,536 events don't become objects.
    [Fact]
    public void Reading_AllocatesTheCopy()
    {
        byte[] bytes = RecordingWriterTests.Written("most events").ToBytes();
        _ = InputRecording.Read(bytes);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        Result<InputRecording> result = InputRecording.Read(bytes);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(result.IsSuccess);
        Assert.InRange(allocated, bytes.Length, bytes.Length + (8 * 1024));
    }

    [Fact]
    public void Walking_DoesNotAllocate()
    {
        RecordingWriter writer = new(1024 * 1024, new() { MapHash = new byte[32], Bindings = new("m", []), TextCapacityBytes = 8192 });
        InputBatch batch = new InputBatch().Down(Scancode.W).Text("néw");
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(writer.TryAddFrame(batch.Events, TimeSpan.FromTicks(i), default, batchesSkipped: true));
            Assert.True(writer.TrySetFixedSteps(3));
        }

        InputRecording recording = writer.ToRecording();
        Assert.NotEqual(0, Walk(recording));
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long sum = Walk(recording);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal((1000 * (80 + 4 + 3 + 1)) + (999 * 500), sum);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Walk(InputRecording recording)
        {
            long sum = 0;
            RecordingFrames frames = recording.Frames;
            while (frames.MoveNext())
            {
                sum += frames.Events.Length + frames.Text.Length + frames.FixedSteps + (frames.BatchesSkipped ? 1 : 0) + frames.FrameDelta.Ticks;
            }

            return sum;
        }
    }
}
