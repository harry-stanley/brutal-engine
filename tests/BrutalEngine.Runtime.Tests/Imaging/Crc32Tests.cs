using System;
using BrutalEngine.Runtime.Imaging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>Tests of the PNG CRC-32 (PNG specification, annex D) against published values.</summary>
public sealed class Crc32Tests
{
    [Fact]
    public void CheckValue()
    {
        // The CRC-32 check value: the CRC of the ASCII bytes "123456789" (31 32 33 34 35 36 37 38 39) is 0xCBF43926.
        Assert.Equal(0xCBF4_3926u, Crc32.Compute("123456789"u8));
    }

    [Fact]
    public void Compute_IendChunkType_MatchesEveryPngsLastCrc()
    {
        // Every PNG ends with the empty IEND chunk 00 00 00 00 49 45 4E 44 AE 42 60 82: the CRC covers the type only.
        Assert.Equal(0xAE42_6082u, Crc32.Compute("IEND"u8));
    }

    [Fact]
    public void Compute_Empty_IsZero()
    {
        Assert.Equal(0u, Crc32.Compute([]));
    }

    [Fact]
    public void Compute_EveryByteValue_MatchesBitwiseReference()
    {
        byte[] data = new byte[512];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 7);
        }

        for (int length = 0; length <= data.Length; length += 37)
        {
            Assert.Equal(PngBuilder.ReferenceCrc(data.AsSpan(0, length)), Crc32.Compute(data.AsSpan(0, length)));
        }

        Assert.Equal(PngBuilder.ReferenceCrc(data), Crc32.Compute(data));
    }

    [Fact]
    public void Incremental_MatchesOneShot()
    {
        byte[] data = "The quick brown fox jumps over the lazy dog, 0123456789."u8.ToArray();
        uint oneShot = Crc32.Compute(data);
        Assert.Equal(PngBuilder.ReferenceCrc(data), oneShot);
        for (int split = 0; split <= data.Length; split++)
        {
            Assert.Equal(oneShot, Crc32.Append(Crc32.Compute(data.AsSpan(0, split)), data.AsSpan(split)));
            int second = (split + data.Length) / 2;
            uint threeParts = Crc32.Append(Crc32.Append(Crc32.Compute(data.AsSpan(0, split)), data.AsSpan(split, second - split)), data.AsSpan(second));
            Assert.Equal(oneShot, threeParts);
        }
    }

    [Fact]
    public void Compute_AfterFirstUse_AllocatesNothing()
    {
        byte[] data = "123456789"u8.ToArray();
        _ = Crc32.Compute(data);

        long before = GC.GetAllocatedBytesForCurrentThread();
        uint crc = Crc32.Append(Crc32.Compute(data), data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0u, crc);
    }
}
