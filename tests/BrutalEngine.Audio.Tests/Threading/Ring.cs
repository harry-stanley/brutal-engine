using System.Collections.Generic;
using BrutalEngine.Audio.Threading;

namespace BrutalEngine.Audio.Tests.Threading;

/// <summary>Helpers the ring tests share.</summary>
internal static class Ring
{
    /// <summary>Reads every published entry, in order.</summary>
    public static List<long> Drain(NativeRing<long> ring)
    {
        List<long> entries = [];
        while (ring.TryRead(out long entry))
        {
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>Reads every published entry, in order.</summary>
    public static List<long> Drain(ManagedRing<long> ring)
    {
        List<long> entries = [];
        while (ring.TryRead(out long entry))
        {
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>Returns 0 to <paramref name="count"/> - 1.</summary>
    public static List<long> Sequence(int count)
    {
        List<long> values = new(count);
        for (long i = 0; i < count; i++)
        {
            values.Add(i);
        }

        return values;
    }
}
