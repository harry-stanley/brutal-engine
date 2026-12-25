using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// Hostile and random bytes, and what reading and walking allocate.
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

    // Random bytes, alone and behind a right header, and recordings with a few bytes changed, added or removed, all with
    // the right hash. The counts show that the changes get past the hash, to a recording and to both kinds of failure.
    [Fact]
    public void AnyBytes_NeverThrow()
    {
        string[] names = ["start state", "16 contexts", "window kinds", "input kinds", "kinds left out", "three frames"];
        List<byte[]> recordings = [_recording];
        foreach (string name in names)
        {
            recordings.Add(RecordingWriterTests.Written(name).ToBytes());
        }

        Gen<byte[]> noise = Gen.Byte.Array[0, 300];
        Gen<byte[]> behindHeader = noise.Select(bytes => Hashed([.. _recording[..64], .. bytes]));
        Gen<byte[]> changed = Gen.Select(Gen.Int[0, recordings.Count - 1], Change().Array[1, 4]).Select((index, changes) =>
        {
            List<byte> bytes = [.. recordings[index][..^32]];
            foreach ((int place, byte[] added, int removed) in changes)
            {
                int at = place % bytes.Count;
                bytes.RemoveRange(at, Math.Min(removed, bytes.Count - at));
                bytes.InsertRange(at, added);
            }

            return Hashed([.. bytes]);
        });
        int read = 0;
        int newer = 0;
        int invalid = 0;

        Gen.Frequency((1, noise), (1, behindHeader), (8, changed)).Sample(
            bytes =>
            {
                Result<InputRecording> result = InputRecording.Read(bytes);
                _ = result.IsSuccess ? Interlocked.Increment(ref read)
                    : result.Error.Kind == ErrorKind.Unsupported ? Interlocked.Increment(ref newer) : Interlocked.Increment(ref invalid);
                if (result.IsSuccess)
                {
                    AssertWalks(result.Value, bytes);
                }
                else
                {
                    Assert.StartsWith("input recording: ", result.Error.Message, StringComparison.Ordinal);
                }
            },
            iter: 100_000);

        Assert.True(read > 3000 && newer > 1000 && invalid > 40_000, FormattableString.Invariant($"read {read}, newer {newer}, invalid {invalid}"));

        // One byte, or up to 8 small ones or ones of 255 as in a length, mostly in place of as many.
        static Gen<(int Place, byte[] Added, int Removed)> Change()
        {
            Gen<byte[]> ones = Gen.Int[1, 8].Select(count => Convert.FromHexString(new string('F', 2 * count)));
            var added = Gen.Frequency((3, Gen.Byte.Array[1, 1]), (1, Gen.Byte[0, 3].Array[1, 8]), (1, ones));
            var more = Gen.Frequency((6, Gen.Const(0)), (1, Gen.Int[-8, 8]));
            return Gen.Select(Gen.Int[0, 100_000], added, more)
                .Select((place, bytes, difference) => (place, bytes, Math.Max(0, bytes.Length + difference)));
        }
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

    private static void AssertWalks(InputRecording recording, byte[] bytes)
    {
        Assert.Equal(bytes, recording.ToBytes());
        long frames = 0;
        int size = 64 + BitConverter.ToInt32(bytes, 12) + 32;
        RecordingFrames walked = recording.Frames;
        while (walked.MoveNext())
        {
            Assert.True(walked.FrameDelta >= TimeSpan.Zero);
            size += (24 + walked.Events.Length + walked.Text.Length + 7) / 8 * 8;
            frames++;
        }

        Assert.Equal((recording.FrameCount, bytes.Length), (frames, size));
    }
}
