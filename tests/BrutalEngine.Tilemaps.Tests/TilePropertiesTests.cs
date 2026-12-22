using System;
using System.Globalization;
using System.Threading;
using CsCheck;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TilePropertiesTests
{
    private const int Iterations = 1_000;
    private const int PaddingBefore = 2;
    private const string Padding = "~padding";

    // Names from few characters, so repeats and shared prefixes are common, plus characters whose ordinal order differs
    // from the linguistic one: 'B' (0x42) < '_' (0x5F) < 'a' (0x61) < 'é' (0xE9). Empty names included.
    private static readonly Gen<string> _name = Gen.Char["aAbB_\u00E9"].Array[0, 3].Select(chars => new string(chars));

    [Theory]
    [InlineData("alpha", 0)] // the first element, present once
    [InlineData("beta", 1)] // the first of three
    [InlineData("delta", 4)] // present once, between two names
    [InlineData("gamma", 5)] // the first of two at the end
    public void TryFind_FirstOfName(string name, int expected)
    {
        TileProperties properties = View("alpha", "beta", "beta", "beta", "delta", "gamma", "gamma");

        Assert.True(properties.TryFind(name, out TileProperty property));
        Assert.Equal(name, property.Name);
        Assert.Equal(expected, property.GetInt());
    }

    [Theory]
    [InlineData("aardvark")] // before the first
    [InlineData("bz")] // between two names
    [InlineData("zeta")] // after the last
    [InlineData("bet")] // a prefix of a name
    [InlineData("betaa")] // a name extended
    [InlineData("Beta")] // another case
    [InlineData("")]
    [InlineData(Padding)] // outside the view only
    public void TryFind_Misses(string name)
    {
        TileProperties properties = View("alpha", "beta", "beta", "gamma");

        Assert.False(properties.TryFind(name, out TileProperty property));
        Assert.Equal(string.Empty, property.Name);
        Assert.Equal(TilePropertyType.Bool, property.Type);
        Assert.False(property.GetBool());
    }

    [Fact]
    public void TryFind_FirstAndOnlyElement()
    {
        TileProperties only = View("only");
        TileProperties three = View("first", "second", "third");
        TileProperties empty = View();

        Assert.True(only.TryFind("only", out TileProperty property));
        Assert.Equal(0, property.GetInt());
        Assert.True(three.TryFind("first", out property));
        Assert.Equal(0, property.GetInt());
        Assert.False(empty.TryFind(Padding, out _));
        Assert.False(only.TryFind(Padding, out _));
    }

    [Fact]
    public void TryFind_OrdinalOrder_IgnoresCulture()
    {
        // Sorted ordinally; en-US sorts them "_x", "a", "B", "é", so a culture comparison loses most of them.
        string[] names = ["B", "_x", "a", "\u00E9"];
        TileProperties properties = View(names);
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            for (int i = 0; i < names.Length; i++)
            {
                Assert.True(properties.TryFind(names[i], out TileProperty property), names[i]);
                Assert.Equal(i, property.GetInt());
                Assert.Equal(1, properties.FindAll(names[i], out int first));
                Assert.Equal(i, first);
            }

            Assert.False(properties.TryFind("b", out _));
            Assert.False(properties.TryFind("A", out _));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void TryFind_MatchesLinearModel()
    {
        // Sorted random names with repeats, inside a store with random properties before and after the view, against
        // a linear search of the view. Each sample checks a random name and every name in the view.
        int reached = 0;
        Gen.Select(_name.Array[0, 40], _name.Array[0, 3], _name.Array[0, 3], _name).Sample(
            (names, before, after, query) =>
            {
                Array.Sort(names, string.CompareOrdinal);
                var store = new TileProperty[before.Length + names.Length + after.Length];
                for (int i = 0; i < before.Length; i++)
                {
                    store[i] = TileProperty.FromInt(before[i], -1);
                }

                for (int i = 0; i < names.Length; i++)
                {
                    store[before.Length + i] = TileProperty.FromInt(names[i], i);
                }

                for (int i = 0; i < after.Length; i++)
                {
                    store[before.Length + names.Length + i] = TileProperty.FromInt(after[i], -1);
                }

                TileProperties properties = new(store, before.Length, names.Length);
                bool ok = Agrees(properties, names, query);
                foreach (string name in names)
                {
                    ok = ok && Agrees(properties, names, name);
                }

                Interlocked.Increment(ref reached);
                return ok;
            },
            iter: 2_000);

        Assert.True(reached >= 2_000, $"Only {reached} samples reached the check.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void FindAll_RunLengths(int length)
    {
        string[] names = new string[length + 2];
        names[0] = "a";
        names.AsSpan(1, length).Fill("m");
        names[^1] = "z";
        TileProperties properties = View(names);

        Assert.Equal(length, properties.FindAll("m", out int first));
        Assert.Equal(length == 0 ? -1 : 1, first);
        for (int i = 0; i < length; i++)
        {
            Assert.Equal("m", properties[first + i].Name);
            Assert.Equal(first + i, properties[first + i].GetInt());
        }
    }

    [Fact]
    public void FindAll_RunAtEitherEnd()
    {
        TileProperties properties = View("a", "a", "m", "z", "z", "z");

        Assert.Equal(2, properties.FindAll("a", out int first));
        Assert.Equal(0, first);
        Assert.Equal(3, properties.FindAll("z", out first));
        Assert.Equal(3, first);
        Assert.Equal(6, View("k", "k", "k", "k", "k", "k").FindAll("k", out first));
        Assert.Equal(0, first);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)] // Count
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Indexer_OutOfRange_Throws(int index)
    {
        TileProperties properties = View("a", "b", "c");

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => properties[index]);

        Assert.Equal("index", ex.ParamName);
    }

    [Fact]
    public void Indexer_ReadsTheView()
    {
        TileProperties properties = View("a", "b", "c");

        Assert.Equal(3, properties.Count);
        Assert.Equal("a", properties[0].Name);
        Assert.Equal(0, properties[0].GetInt());
        Assert.Equal("c", properties[2].Name);
        Assert.Equal(2, properties[2].GetInt());
    }

    [Fact]
    public void Default_IsEmpty()
    {
        TileProperties properties = default;

        Assert.Equal(0, properties.Count);
        Assert.False(properties.TryFind("a", out TileProperty property));
        Assert.Equal(string.Empty, property.Name);
        Assert.False(properties.TryFind(string.Empty, out _));
        Assert.Equal(0, properties.FindAll("a", out int first));
        Assert.Equal(-1, first);
        Assert.Throws<ArgumentOutOfRangeException>(() => properties[0]);
    }

    [Theory]
    [InlineData(-1, 0, "first")]
    [InlineData(int.MinValue, 0, "first")]
    [InlineData(4, 0, "first")] // past the store's end
    [InlineData(0, -1, "count")]
    [InlineData(0, int.MinValue, "count")]
    [InlineData(0, 4, "count")]
    [InlineData(1, 3, "count")] // ends one past the store
    [InlineData(3, 1, "count")]
    [InlineData(1, int.MaxValue, "count")] // first + count overflows to a negative sum
    public void Constructor_OutsideStore_Throws(int first, int count, string parameter)
    {
        var store = new TileProperty[3];

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new TileProperties(store, first, count));

        Assert.Equal(parameter, ex.ParamName);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)] // ends exactly at the store's end
    [InlineData(3, 0)] // empty, at the store's end
    [InlineData(0, 0)]
    public void Constructor_WithinStore_Accepted(int first, int count)
    {
        TileProperty[] store = [TileProperty.FromInt("a", 0), TileProperty.FromInt("b", 1), TileProperty.FromInt("c", 2)];

        TileProperties properties = new(store, first, count);

        Assert.Equal(count, properties.Count);
        if (count > 0)
        {
            Assert.Equal(first, properties[0].GetInt());
            Assert.Equal(first + count - 1, properties[count - 1].GetInt());
        }
    }

    [Fact]
    public void Constructor_NullStore_Throws()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => new TileProperties(null!, 0, 0));

        Assert.Equal("store", ex.ParamName);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        // Every getter through a property of its type, Name and Type, Count, the indexer, and TryFind and FindAll (each
        // a hit and a miss). The names and the store are made outside the window. Warmed up first, so first-use runtime
        // work stays out of the window.
        TilePropertyType[] types = Enum.GetValues<TilePropertyType>();
        string[] names = Array.ConvertAll(types, static type => type.ToString());
        Array.Sort(names, string.CompareOrdinal);
        TileProperty[] store = Array.ConvertAll(
            names,
            static name => TilePropertyTests.Make(Enum.Parse<TilePropertyType>(name), name));
        TileProperties properties = new(store, 0, store.Length);
        _ = Exercise(4, properties, names);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(Iterations, properties, names);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long Exercise(int iterations, TileProperties properties, string[] names)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            string name = names[i % names.Length];
            checksum += properties.TryFind(name, out TileProperty found) ? 1 : 0;
            checksum += properties.TryFind("missing", out _) ? 2 : 0;
            checksum += properties.FindAll(name, out int first) + first + properties.Count;
            checksum += properties.FindAll("missing", out int none) + none;
            checksum += found.Name.Length + (int)found.Type;
            checksum += Read(properties[i % properties.Count]);
        }

        return checksum;
    }

    // Reads a property through the getter of its type, folding the value into a checksum.
    private static long Read(TileProperty property) => property.Type switch
    {
        TilePropertyType.Bool => property.GetBool() ? 1 : 0,
        TilePropertyType.Int => property.GetInt(),
        TilePropertyType.Float => (long)property.GetFloat(),
        TilePropertyType.String => property.GetString().Length,
        TilePropertyType.Color => property.GetColor(),
        TilePropertyType.File => property.GetFile().IsNone ? 0 : 3,
        TilePropertyType.Object => property.GetObject(),
        TilePropertyType.Point => property.GetPoint().X + property.GetPoint().Y,
        _ => property.GetTile().RawValue,
    };

    // A view of the names, in a store with padding before and after it, where each property's value is its index in
    // the view, so a lookup that ignores the view's start or end reads a padding property (-1) or the wrong index.
    private static TileProperties View(params string[] names)
    {
        var store = new TileProperty[PaddingBefore + names.Length + 1];
        store[0] = TileProperty.FromInt(Padding, -1);
        store[1] = TileProperty.FromInt(Padding, -1);
        for (int i = 0; i < names.Length; i++)
        {
            store[PaddingBefore + i] = TileProperty.FromInt(names[i], i);
        }

        store[^1] = TileProperty.FromInt(Padding, -1);
        return new TileProperties(store, PaddingBefore, names.Length);
    }

    // Checks TryFind and FindAll against a linear search of the view's names.
    private static bool Agrees(TileProperties properties, string[] names, string query)
    {
        int expectedFirst = Array.FindIndex(names, name => string.Equals(name, query, StringComparison.Ordinal));
        int expectedCount = Array.FindAll(names, name => string.Equals(name, query, StringComparison.Ordinal)).Length;
        bool found = properties.TryFind(query, out TileProperty property);
        int count = properties.FindAll(query, out int first);
        return found == (expectedFirst >= 0)
            && (found ? property.GetInt() == expectedFirst && property.Name == query : property.Name.Length == 0)
            && count == expectedCount
            && first == (expectedCount > 0 ? expectedFirst : -1);
    }
}
