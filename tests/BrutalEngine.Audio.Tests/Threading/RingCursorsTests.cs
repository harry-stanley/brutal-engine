using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Audio.Threading;
using Xunit;

namespace BrutalEngine.Audio.Tests.Threading;

/// <summary>
/// Pins the cursor layout that keeps the producer's and the consumer's writes on different cache lines. The struct is
/// only 8-byte aligned inside its ring object, so the rows check distances between fields, not their line numbers.
/// </summary>
public sealed class RingCursorsTests
{
    private const int CacheLine = 64;
    private const int FieldSize = sizeof(long);

    // Which thread writes each field; every instance field is in exactly one list.
    private static readonly string[] _producerFields = ["_write", "_staged", "_dropped"];
    private static readonly string[] _consumerFields = ["_read"];

    [Fact]
    public void Layout_SizeAndOffsets_MatchTheLiterals()
    {
        Assert.Equal(256, Unsafe.SizeOf<RingCursors>());
        Assert.Equal(64, Offset("_write"));
        Assert.Equal(72, Offset("_staged"));
        Assert.Equal(80, Offset("_dropped"));
        Assert.Equal(192, Offset("_read"));
    }

    [Fact]
    public void Layout_EveryField_HasAWritingThread()
    {
        FieldInfo[] fields = typeof(RingCursors).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] names = Array.ConvertAll(fields, f => f.Name);
        Array.Sort(names, StringComparer.Ordinal);

        string[] expected = [.. _producerFields, .. _consumerFields];
        Array.Sort(expected, StringComparer.Ordinal);
        Assert.Equal(expected, names);
        Assert.All(fields, f => Assert.Equal(typeof(long), f.FieldType));
    }

    [Fact]
    public void Layout_ProducerAndConsumerFields_AtLeastALineApart()
    {
        foreach (string producer in _producerFields)
        {
            foreach (string consumer in _consumerFields)
            {
                int first = Math.Min(Offset(producer), Offset(consumer));
                int second = Math.Max(Offset(producer), Offset(consumer));
                Assert.True(second - (first + FieldSize) >= CacheLine, $"{producer} and {consumer} are {second - first - FieldSize} bytes apart");
            }
        }
    }

    [Fact]
    public void Layout_Padding_KeepsTheRingsOtherFieldsOffBothGroups()
    {
        // _write is the first field and _read the last (the offset row); a neighbour ends at or before offset 0, or
        // starts at or after the struct's end.
        Assert.True(Offset("_write") >= CacheLine);
        Assert.True(Unsafe.SizeOf<RingCursors>() - Offset("_read") >= CacheLine);
    }

    private static int Offset(string field) => Marshal.OffsetOf<RingCursors>(field).ToInt32();
}
