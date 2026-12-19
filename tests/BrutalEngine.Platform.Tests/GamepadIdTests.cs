using System;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Platform.Tests;

public sealed class GamepadIdTests
{
    [Fact]
    public void Default_IsZero()
    {
        GamepadId id = default;

        Assert.Equal(0u, id.Value);
        Assert.Equal(new GamepadId(0), id);
        Assert.NotEqual(new GamepadId(1), id);
    }

    [Fact]
    public void Constructor_StoresValue()
    {
        Assert.Equal(uint.MaxValue, new GamepadId(uint.MaxValue).Value);
        Assert.Equal(7u, new GamepadId(7).Value);
    }

    [Fact]
    public void Equality_ByValue()
    {
        Gen.Select(Gen.UInt[0, 3], Gen.UInt[0, 3]).Sample((a, b) =>
        {
            GamepadId left = new(a);
            GamepadId right = new(b);

            Assert.Equal(a == b, left == right);
            Assert.Equal(a != b, left != right);
            Assert.Equal(a == b, left.Equals(right));
            Assert.Equal(a == b, left.Equals((object)right));
            if (a == b)
            {
                Assert.Equal(left.GetHashCode(), right.GetHashCode());
            }
        });
    }

    [Fact]
    public void Equality_OtherTypeWithSameValue_IsFalse()
    {
        // Another id type over the same number is a different id.
        Assert.False(new GamepadId(3).Equals((object)new WindowId(3)));
        Assert.False(new GamepadId(3).Equals((object)3u));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Boxed before the window: Equals(object) is measured, not the box its caller makes.
        object boxed = new GamepadId(1);
        _ = Exercise(1, boxed);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        ulong checksum = Exercise(1000, boxed);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0ul, checksum);
    }

    // Every member except ToString, which the docs name as the one that allocates.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong Exercise(int iterations, object boxed)
    {
        ulong checksum = 0;
        for (uint i = 0; i < iterations; i++)
        {
            GamepadId id = new(i + 1);
            GamepadId same = id with { };
            GamepadId other = new(i + 2);
            id.Deconstruct(out uint value);

            checksum += value + id.Value + (uint)id.GetHashCode();
            checksum += id == same ? 1u : 0u;
            checksum += id != other ? 1u : 0u;
            checksum += id.Equals(same) ? 1u : 0u;
            checksum += id.Equals(boxed) ? 1u : 0u;
        }

        return checksum;
    }
}
