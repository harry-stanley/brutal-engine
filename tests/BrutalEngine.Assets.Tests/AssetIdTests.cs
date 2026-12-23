using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetIdTests
{
    // The design note's example id. Its canonical bytes are the text form's hexadecimal digit pairs in order:
    // 0f 8f ad 5b | d9 cb | 46 9f | a1 65 | 70 86 77 28 95 0e
    private const string KnownText = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private static byte[] KnownBytes =>
    [
        0x0f, 0x8f, 0xad, 0x5b, 0xd9, 0xcb, 0x46, 0x9f, 0xa1, 0x65, 0x70, 0x86, 0x77, 0x28, 0x95, 0x0e,
    ];

    // Iterations for the allocation window: enough that one stray allocation per call can't hide in rounding.
    private const int AllocationIterations = 1_000;

    [Fact]
    public void Default_IsNone_True()
    {
        Assert.True(default(AssetId).IsNone);
    }

    [Fact]
    public void FromGuid_Empty_EqualsDefault()
    {
        var id = AssetId.FromGuid(Guid.Empty);

        Assert.Equal(default, id);
        Assert.True(id.IsNone);
        Assert.Equal(Guid.Empty, id.ToGuid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    public void IsNone_OneNonZeroByte_False(int index)
    {
        // A single set bit in either half makes the id a real one.
        byte[] bytes = new byte[16];
        bytes[index] = 0x01;

        Assert.False(AssetId.ReadBytes(bytes).IsNone);
    }

    [Fact]
    public void WriteBytes_KnownGuid_WritesCanonicalBytes()
    {
        var id = AssetId.FromGuid(Guid.Parse(KnownText));
        byte[] written = new byte[16];

        id.WriteBytes(written);

        Assert.Equal(KnownBytes, written);
    }

    [Fact]
    public void ReadBytes_KnownBytes_ReadsCanonicalOrder()
    {
        var id = AssetId.ReadBytes(KnownBytes);

        Assert.Equal(Guid.Parse(KnownText), id.ToGuid());
        Assert.Equal(KnownText, id.ToString());
    }

    [Fact]
    public void ReadBytes_Fifteen_ThrowsArgumentException()
    {
        byte[] source = new byte[15];

        ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetId.ReadBytes(source));

        Assert.Equal("source", exception.ParamName);
        Assert.Contains("15", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadBytes_Empty_ThrowsArgumentException()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetId.ReadBytes([]));

        Assert.Equal("source", exception.ParamName);
    }

    [Fact]
    public void ReadBytes_Seventeen_ReadsTheFirstSixteen()
    {
        byte[] source = [.. KnownBytes, 0xff];

        Assert.Equal(AssetId.ReadBytes(KnownBytes), AssetId.ReadBytes(source));
    }

    [Fact]
    public void WriteBytes_Fifteen_ThrowsAndLeavesDestination()
    {
        var id = AssetId.ReadBytes(KnownBytes);
        byte[] destination = new byte[15];
        Array.Fill(destination, (byte)0xaa);

        ArgumentException exception = Assert.Throws<ArgumentException>(() => id.WriteBytes(destination));

        Assert.Equal("destination", exception.ParamName);
        Assert.Contains("15", exception.Message, StringComparison.Ordinal);
        Assert.All(destination, b => Assert.Equal(0xaa, b));
    }

    [Fact]
    public void WriteBytes_Seventeen_LeavesTheLastByte()
    {
        byte[] destination = new byte[17];
        Array.Fill(destination, (byte)0xaa);

        AssetId.ReadBytes(KnownBytes).WriteBytes(destination);

        Assert.Equal(KnownBytes, destination[..16]);
        Assert.Equal(0xaa, destination[16]);
    }

    [Fact]
    public void ReadBytes_WriteBytes_RoundTrip()
    {
        Gen.Byte.Array[16].Sample(bytes =>
        {
            byte[] written = new byte[16];

            AssetId.ReadBytes(bytes).WriteBytes(written);

            Assert.Equal(bytes, written);
        });
    }

    [Fact]
    public void FromGuid_ToGuid_RoundTrip()
    {
        Gen.Byte.Array[16].Sample(bytes =>
        {
            Guid guid = new(bytes);

            Assert.Equal(guid, AssetId.FromGuid(guid).ToGuid());
        });
    }

    [Fact]
    public void FromGuid_RandomGuid_WritesTheTextOrderBytes()
    {
        // Each canonical byte is the text form's next pair of hexadecimal digits, hyphens skipped.
        Gen.Byte.Array[16].Sample(bytes =>
        {
            Guid guid = new(bytes);
            byte[] written = new byte[16];

            AssetId.FromGuid(guid).WriteBytes(written);

            Assert.Equal(Convert.FromHexString(guid.ToString("N")), written);
        });
    }

    [Fact]
    public void ToString_IsLowerCaseD()
    {
        Gen.Byte.Array[16].Sample(bytes =>
        {
            Guid guid = new(bytes);
            string text = AssetId.FromGuid(guid).ToString();

            Assert.Equal(guid.ToString("D").ToLowerInvariant(), text);
            Assert.Equal(text.ToLowerInvariant(), text);
        });
    }

    [Fact]
    public void ToString_Default_IsAllZeroText()
    {
        Assert.Equal("00000000-0000-0000-0000-000000000000", default(AssetId).ToString());
    }

    [Fact]
    public void CompareTo_OrdersLikeOrdinalText()
    {
        // Pairs that differ in one byte, with the bytes where each 64-bit half starts (0, 8) and the last byte (15)
        // over-sampled, plus fully random pairs. The expected order is the ordinal order of the hexadecimal text of
        // the canonical bytes, which the text form's fixed hyphen positions don't change.
        var position = Gen.OneOf(Gen.Const(0), Gen.Const(8), Gen.Const(15), Gen.Int[0, 15]);
        Gen<(byte[] Left, byte[] Right)> oneByte = Gen.Select(Gen.Byte.Array[16], position, Gen.Byte, (left, index, value) =>
        {
            byte[] right = (byte[])left.Clone();
            right[index] = value;
            return (left, right);
        });
        Gen<(byte[] Left, byte[] Right)> random = Gen.Select(Gen.Byte.Array[16], Gen.Byte.Array[16]);

        Gen.Frequency((3, oneByte), (1, random)).Sample(pair =>
        {
            var left = AssetId.ReadBytes(pair.Left);
            var right = AssetId.ReadBytes(pair.Right);
            int expected = Math.Sign(string.CompareOrdinal(Convert.ToHexString(pair.Left), Convert.ToHexString(pair.Right)));

            Assert.Equal(expected, Math.Sign(left.CompareTo(right)));
            Assert.Equal(-expected, Math.Sign(right.CompareTo(left)));
            Assert.Equal(expected, Math.Sign(string.CompareOrdinal(left.ToString(), right.ToString())));
        });
    }

    [Theory]
    // Bytes 0 and 8 at 0x80 and above: a signed comparison of either 64-bit half orders these the other way.
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000")]
    [InlineData("00000000-0000-0000-7fff-ffffffffffff", "00000000-0000-0000-8000-000000000000")]
    // A later byte decides only when the earlier ones are equal, and is unsigned too.
    [InlineData("00000000-0000-0000-0000-00000000007f", "00000000-0000-0000-0000-000000000080")]
    // .NET's Guid memory layout (Guid.ToByteArray(), little-endian first three groups) puts byte 3 of the text first,
    // so comparing that layout orders these pairs the other way.
    [InlineData("00000001-0000-0000-0000-000000000000", "00000100-0000-0000-0000-000000000000")]
    [InlineData("00000000-0001-0000-0000-000000000000", "00000000-0100-0000-0000-000000000000")]
    [InlineData("00000000-0000-0001-0000-000000000000", "00000000-0000-0100-0000-000000000000")]
    public void CompareTo_DiffersFromGuidByteLayoutOrder_OnVector(string lowerText, string higherText)
    {
        var lower = AssetId.FromGuid(Guid.Parse(lowerText));
        var higher = AssetId.FromGuid(Guid.Parse(higherText));

        Assert.True(string.CompareOrdinal(lowerText, higherText) < 0);
        Assert.True(lower.CompareTo(higher) < 0);
        Assert.True(higher.CompareTo(lower) > 0);
    }

    [Fact]
    public void CompareTo_GuidByteLayoutVectors_LayoutOrdersThemTheOtherWay()
    {
        // Guards the vectors above: the layout they name really does order them the other way.
        (string Lower, string Higher)[] vectors =
        [
            ("00000001-0000-0000-0000-000000000000", "00000100-0000-0000-0000-000000000000"),
            ("00000000-0001-0000-0000-000000000000", "00000000-0100-0000-0000-000000000000"),
            ("00000000-0000-0001-0000-000000000000", "00000000-0000-0100-0000-000000000000"),
        ];

        foreach ((string lower, string higher) in vectors)
        {
            byte[] lowerLayout = Guid.Parse(lower).ToByteArray();
            byte[] higherLayout = Guid.Parse(higher).ToByteArray();

            Assert.True(lowerLayout.AsSpan().SequenceCompareTo(higherLayout) > 0);
        }
    }

    [Fact]
    public void CompareTo_Equal_Zero()
    {
        var id = AssetId.ReadBytes(KnownBytes);

        Assert.Equal(0, id.CompareTo(AssetId.ReadBytes(KnownBytes)));
        Assert.Equal(0, default(AssetId).CompareTo(default));
    }

    [Fact]
    public void CompareTo_ThroughInterface_SortsByText()
    {
        List<AssetId> ids =
        [
            AssetId.FromGuid(Guid.Parse("80000000-0000-0000-0000-000000000000"u8)),
            AssetId.FromGuid(Guid.Parse("00000100-0000-0000-0000-000000000000"u8)),
            default,
            AssetId.FromGuid(Guid.Parse("00000001-0000-0000-0000-000000000000"u8)),
        ];

        ids.Sort();

        Assert.Equal(
            [
                "00000000-0000-0000-0000-000000000000",
                "00000001-0000-0000-0000-000000000000",
                "00000100-0000-0000-0000-000000000000",
                "80000000-0000-0000-0000-000000000000",
            ],
            ids.ConvertAll(id => id.ToString()));
    }

    [Theory]
    // Ordered pairs (lower first) that differ in the first half, in the second half only, and in the sign bit of each.
    [InlineData("00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002")]
    [InlineData("00000000-0000-0001-ffff-ffffffffffff", "00000000-0000-0002-0000-000000000000")]
    [InlineData("7fffffff-ffff-ffff-ffff-ffffffffffff", "80000000-0000-0000-0000-000000000000")]
    [InlineData("00000000-0000-0000-7fff-ffffffffffff", "00000000-0000-0000-8000-000000000000")]
    public void Operators_AgreeWithCompareTo(string lowerText, string higherText)
    {
        var lower = AssetId.FromGuid(Guid.Parse(lowerText));
        var higher = AssetId.FromGuid(Guid.Parse(higherText));
        var lowerCopy = AssetId.FromGuid(Guid.Parse(lowerText));

        Assert.True(lower.CompareTo(higher) < 0);

        Assert.True(lower < higher);
        Assert.False(higher < lower);
        Assert.False(lower < lowerCopy);

        Assert.True(lower <= higher);
        Assert.False(higher <= lower);
        Assert.True(lower <= lowerCopy);

        Assert.False(lower > higher);
        Assert.True(higher > lower);
        Assert.False(lower > lowerCopy);

        Assert.False(lower >= higher);
        Assert.True(higher >= lower);
        Assert.True(lower >= lowerCopy);

        Assert.False(lower == higher);
        Assert.False(higher == lower);
        Assert.True(lower == lowerCopy);

        Assert.True(lower != higher);
        Assert.True(higher != lower);
        Assert.False(lower != lowerCopy);
    }

    [Theory]
    // The same id, and ids that differ only in the first half, only in the second half, or only in the last byte.
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", "0f8fad5b-d9cb-469f-a165-70867728950e", true)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", "1f8fad5b-d9cb-469f-a165-70867728950e", false)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", "0f8fad5b-d9cb-469f-b165-70867728950e", false)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", "0f8fad5b-d9cb-469f-a165-70867728950f", false)]
    public void Equality_AllFormsAgree(string leftText, string rightText, bool equal)
    {
        var left = AssetId.FromGuid(Guid.Parse(leftText));
        var right = AssetId.FromGuid(Guid.Parse(rightText));

        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, right.Equals(left));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.Equal(equal, left == right);
        Assert.Equal(!equal, left != right);
        Assert.Equal(equal, left.CompareTo(right) == 0);
        if (equal)
        {
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }
    }

    [Fact]
    public void Equals_OtherObject_False()
    {
        var id = AssetId.FromGuid(Guid.Parse(KnownText));

        Assert.False(id.Equals(null));
        Assert.False(id.Equals((object)Guid.Parse(KnownText)));
    }

    [Fact]
    public void GetHashCode_EqualIds_Equal()
    {
        Gen.Byte.Array[16].Sample(bytes =>
        {
            Guid guid = new(bytes);
            var first = AssetId.FromGuid(guid);
            var second = AssetId.FromGuid(Guid.Parse(guid.ToString()));

            Assert.True(first == second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
        });
    }

    [Fact]
    public void GetHashCode_HalvesSwapped_Differ()
    {
        // Ids that hold the same two halves in the other order are different ids, and hash differently.
        var first = AssetId.FromGuid(Guid.Parse("00000000-0000-0001-0000-000000000002"u8));
        var second = AssetId.FromGuid(Guid.Parse("00000000-0000-0002-0000-000000000001"u8));

        Assert.NotEqual(first, second);
        Assert.NotEqual(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void NewId_IsVersion4Rfc9562_NotNone()
    {
        for (int i = 0; i < 64; i++)
        {
            // In the text-order bytes, the version is the high nibble of byte 6 and the variant the top two bits of
            // byte 8 (RFC 9562 section 4).
            var id = AssetId.NewId();
            byte[] bytes = id.ToGuid().ToByteArray(bigEndian: true);

            Assert.False(id.IsNone);
            Assert.Equal(0x40, bytes[6] & 0xf0);
            Assert.Equal(0x80, bytes[8] & 0xc0);
            Assert.Equal('4', id.ToString()[14]);
        }
    }

    [Fact]
    public void NewId_TwoCalls_Differ()
    {
        Assert.NotEqual(AssetId.NewId(), AssetId.NewId());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        byte[] source = KnownBytes;
        byte[] destination = new byte[16];
        var guid = Guid.Parse(KnownText);
        var other = AssetId.FromGuid(guid);
        object boxed = other;

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(source, destination, guid, other, boxed);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(source, destination, guid, other, boxed);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(byte[] source, byte[] destination, Guid guid, AssetId other, object boxed)
    {
        var fresh = AssetId.NewId();
        var read = AssetId.ReadBytes(source);
        var fromGuid = AssetId.FromGuid(guid);
        read.WriteBytes(destination);

        long sum = fresh.IsNone ? 1 : 2;
        sum += default(AssetId).IsNone ? 1 : 2;
        sum += fromGuid.ToGuid() == guid ? 1 : 2;
        sum += read.CompareTo(other);
        sum += read.Equals(other) ? 1 : 2;
        sum += read.Equals(boxed) ? 1 : 2;
        sum += read.GetHashCode();
        sum += read == other ? 1 : 2;
        sum += read != fresh ? 1 : 2;
        sum += read < fresh ? 1 : 2;
        sum += read <= fresh ? 1 : 2;
        sum += read > fresh ? 1 : 2;
        sum += read >= fresh ? 1 : 2;
        return sum + destination[15];
    }
}
