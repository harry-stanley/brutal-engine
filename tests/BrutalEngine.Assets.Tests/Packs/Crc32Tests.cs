using System;
using BrutalEngine.Assets.Packs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class Crc32Tests
{
    [Fact]
    public void Compute_CheckString_Matches()
    {
        // The published check value of CRC-32/ISO-HDLC (the zlib and PNG CRC) for the ASCII bytes "123456789":
        // 31 32 33 34 35 36 37 38 39.
        Assert.Equal(0xCBF4_3926u, Crc32.Compute("123456789"u8));
    }

    [Fact]
    public void Compute_EmptyAndOneByte_Match()
    {
        // Empty data: the initial value XOR the final value, 0. One byte, ASCII "a" (61): e8b7be43, as Python's
        // zlib.crc32(b"a") gives.
        Assert.Equal(0u, Crc32.Compute([]));
        Assert.Equal(0xE8B7_BE43u, Crc32.Compute("a"u8));
    }

    [Fact]
    public void Compute_WorkedExampleHeader_MatchesNote()
    {
        // Bytes 0-59 of the design note's worked example (docs/design/assets.md, section 6, "A worked example"),
        // whose HeaderCrc32 the note gives as 643475d7.
        byte[] header = Convert.FromHexString(
            "894245504B0D0A1A0100000000000000" +
            "0501000000000000020000000100000014000000" +
            "638C66B7F000000000000000" +
            "000000000000000000000000");

        Assert.Equal(60, header.Length);
        Assert.Equal(0x6434_75D7u, Crc32.Compute(header));
    }

    [Fact]
    public void Compute_RandomBytes_MatchesBitwiseReference()
    {
        // Every table entry is reached by some byte value, so random data over-sampled with all 256 byte values in
        // order checks the whole table against the bit-by-bit form.
        byte[] everyByte = new byte[256];
        for (int i = 0; i < everyByte.Length; i++)
        {
            everyByte[i] = (byte)i;
        }

        Assert.Equal(ReferencePackWriter.BitwiseCrc32(everyByte), Crc32.Compute(everyByte));
        Gen.Byte.Array[0, 300].Sample(data => Assert.Equal(ReferencePackWriter.BitwiseCrc32(data), Crc32.Compute(data)));
    }
}
