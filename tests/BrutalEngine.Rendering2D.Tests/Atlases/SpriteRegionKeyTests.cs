using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using BrutalEngine.Rendering2D.Atlases;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

public sealed class SpriteRegionKeyTests
{
    // The first three are published 32-bit FNV-1a vectors and "hero" is the worked example of
    // docs/design/rendering2d.md section 5. The others were computed outside this code, from the UTF-8 bytes in the
    // comments: characters of 2, 3 and 4 bytes, and a name that differs from "hero" only in case.
    [Theory]
    [InlineData("", 0x811C9DC5u)]
    [InlineData("a", 0xE40C292Cu)]
    [InlineData("foobar", 0xBF9CF968u)]
    [InlineData("hero", 0x1B3B5C59u)]
    [InlineData("Hero", 0x9B67A879u)]
    [InlineData("\u00FC", 0x119DD44Au)] // C3 BC
    [InlineData("\u65E5\u672C", 0x9F26EE51u)] // E6 97 A5, E6 9C AC
    [InlineData("\U0001F600", 0x33A29608u)] // F0 9F 98 80
    public void FromName_PublishedVectors(string name, uint expected)
    {
        Assert.Equal(expected, SpriteRegionKey.FromName(name).Value);
    }

    [Fact]
    public void FromName_LoneSurrogates_HashAsReplacement()
    {
        // Not a theory: attribute arguments are stored as UTF-8, which can't hold a lone surrogate.
        foreach (string lone in (string[])["\uD83D", "\uDE00", "\uFFFD"])
        {
            // FNV-1a of EF BF BD, the UTF-8 bytes of U+FFFD.
            Assert.Equal(0x03479C4Au, Hash(lone));
            Assert.Equal(Hash("\uFFFD" + "hero"), Hash(lone + "hero"));
            Assert.Equal(Hash("he\uFFFDro"), Hash("he" + lone + "ro"));
            Assert.Equal(Hash("hero\uFFFD"), Hash("hero" + lone));
        }

        // A low half before a high one is two lone halves, and a high half before a pair leaves the pair whole.
        Assert.Equal(Hash("\uFFFD\uFFFD"), Hash("\uDE00\uD83D"));
        Assert.Equal(Hash("\uFFFD\U0001F600"), Hash("\uD83D\uD83D\uDE00"));
    }

    [Fact]
    public void FromName_MatchesByteReference()
    {
        // Every UTF-8 length and both halves of a surrogate pair, so pairs, lone halves and swapped halves come up.
        var genChar = Gen.OneOf(
            Gen.Char['\u0000', '\u007F'],
            Gen.Char['\u0080', '\u07FF'],
            Gen.Char['\u0800', '\uD7FF'],
            Gen.Char['\uE000', '\uFFFF'],
            Gen.Char['\uD800', '\uDBFF'],
            Gen.Char['\uDC00', '\uDFFF']);

        genChar.Array[0, 100].Select(chars => new string(chars)).Sample(
            name => Assert.Equal(ByteReference(name), Hash(name)));
    }

    [Fact]
    public void FromName_LongName_DoesNotAllocate()
    {
        // Eight characters with every UTF-8 length and a lone half, 512 times.
        string name = string.Concat(Enumerable.Repeat("he\u00FC\u65E5\U0001F600\uDE00o", 512));
        Assert.Equal(4_096, name.Length);

        // The warm-up call keeps first-use runtime work outside the window.
        _ = Hash(name);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        uint hash = Hash(name);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(ByteReference(name), hash);
    }

    [Fact]
    public void Equality_AndToString()
    {
        SpriteRegionKey key = new(0x1B3B5C59u);
        SpriteRegionKey same = new(0x1B3B5C59u);

        Assert.True(key.Equals(same));
        Assert.True(key.Equals((object)same));
        Assert.True(key == same);
        Assert.False(key != same);
        Assert.Equal(0x1B3B5C59, key.GetHashCode());

        // The lowest bit, the highest bit and every bit differ; the hash is the value, sign bit included.
        foreach (uint value in (uint[])[0x1B3B5C58u, 0x9B3B5C59u, 0u])
        {
            SpriteRegionKey other = new(value);
            Assert.False(key.Equals(other));
            Assert.False(key.Equals((object)other));
            Assert.False(key == other);
            Assert.True(key != other);
            Assert.Equal(unchecked((int)value), other.GetHashCode());
        }

        Assert.False(key.Equals(null));
        Assert.False(key.Equals((object)0x1B3B5C59u));
        Assert.Equal(new SpriteRegionKey(0u), default);

        // A culture whose number symbols differ from the invariant ones.
        CultureInfo saved = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberGroupSeparator = "_";
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal("SpriteRegionKey(0x1B3B5C59)", key.ToString());
            Assert.Equal("SpriteRegionKey(0x811C9DC5)", new SpriteRegionKey(0x811C9DC5u).ToString());
            Assert.Equal("SpriteRegionKey(0x0000000A)", new SpriteRegionKey(10u).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = new SpriteRegionKey(5u);

        // Warm-up: every measured call once, so first-use runtime work stays outside the window.
        _ = Exercise(boxed, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxed, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static uint Hash(string name) => SpriteRegionKey.FromName(name).Value;

    // 32-bit FNV-1a over the whole name's UTF-8 bytes, which .NET's encoder writes with U+FFFD for a lone surrogate.
    // The multiplication is done in 64 bits and reduced, so it shares no wrapping arithmetic with the code under test.
    private static uint ByteReference(string name)
    {
        ulong hash = 2_166_136_261;
        foreach (byte value in Encoding.UTF8.GetBytes(name))
        {
            hash = (hash ^ value) * 16_777_619 % 0x1_0000_0000;
        }

        return (uint)hash;
    }

    // Calls every member except FromName, which has its own row, and ToString, which allocates.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            SpriteRegionKey key = new((uint)i);
            SpriteRegionKey other = new(5u);
            checksum += key.Value + key.GetHashCode() + (key.Equals(other) ? 1 : 0) + (key.Equals(boxed) ? 1 : 0);
            checksum += (key == other ? 1 : 0) + (key != other ? 1 : 0);
        }

        return checksum;
    }
}
