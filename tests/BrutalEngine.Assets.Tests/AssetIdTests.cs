using System;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests;

public sealed class AssetIdTests
{
    // The design note's example id.
    private const string KnownText = "0f8fad5b-d9cb-469f-a165-70867728950e";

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
        var first = AssetId.FromGuid(Guid.Parse("00000000-0000-0001-0000-000000000002"));
        var second = AssetId.FromGuid(Guid.Parse("00000000-0000-0002-0000-000000000001"));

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
        var guid = Guid.Parse(KnownText);
        var other = AssetId.FromGuid(guid);
        object boxed = other;

        // Warm up every measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(guid, other, boxed);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(guid, other, boxed);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(Guid guid, AssetId other, object boxed)
    {
        var fresh = AssetId.NewId();
        var fromGuid = AssetId.FromGuid(guid);

        long sum = fresh.IsNone ? 1 : 2;
        sum += default(AssetId).IsNone ? 1 : 2;
        sum += fromGuid.ToGuid() == guid ? 1 : 2;
        sum += fromGuid.Equals(other) ? 1 : 2;
        sum += fromGuid.Equals(boxed) ? 1 : 2;
        sum += fromGuid.GetHashCode();
        sum += fromGuid == other ? 1 : 2;
        sum += fromGuid != fresh ? 1 : 2;
        return sum;
    }
}
