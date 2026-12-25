using System;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Input.Tests.Recording;

// Hostile bytes, and what reading them allocates.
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
}
