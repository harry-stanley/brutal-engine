using System;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Audio.Tests;

public sealed class AudioValueTests
{
    private const int Iterations = 1_000;

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Warm up the exact calls first, so first-use runtime work isn't counted.
        long checksum = Exercise(1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Exercise(Iterations);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    /// <summary>
    /// Calls every member of the value types except <c>ToString</c>, folding each result into a checksum so none is
    /// dropped. Comparisons go through a generic <see cref="IComparable{T}"/> constraint too, as sorting code calls them.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int iterations)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            AudioTime time = AudioTime.Immediate.AddSeconds(0.5 + i, 48_000);
            AudioTime other = new(time.Frame + 1);
            checksum += time.Frame + (long)time.ToSeconds(44_100);
            checksum += time.CompareTo(other) + Compare(other, time);
            checksum += (time < other ? 1 : 0) + (time <= other ? 2 : 0) + (time > other ? 4 : 0) + (time >= other ? 8 : 0);
            checksum += time.Equals(other) ? 1 : 2;
            checksum += time == other || time != other ? time.GetHashCode() : 0;
            time.Deconstruct(out long frame);
            checksum += frame;

            AudioFormat format = new(48_000 + i, 2);
            AudioFormat copy = format with { Channels = 1 };
            checksum += format.SampleRate + format.Channels + copy.Channels;
            checksum += format.Equals(copy) ? 1 : 2;
            checksum += format == copy || format != copy ? format.GetHashCode() : 0;
            (int sampleRate, int channels) = format;
            checksum += sampleRate + channels;
        }

        return checksum;
    }

    private static int Compare<T>(T a, T b)
        where T : IComparable<T> => a.CompareTo(b);
}
