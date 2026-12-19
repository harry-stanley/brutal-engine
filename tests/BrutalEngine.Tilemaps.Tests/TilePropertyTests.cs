using System;
using BrutalEngine.Assets;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TilePropertyTests
{
    // Every value differs from its type's default, so a getter that returns a default fails. The point's X is negative
    // and its Y positive, so an X that sign-extends into Y's bits changes Y.
    internal static readonly AssetId SampleFile = AssetId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e"));
    internal static readonly TileCoord SamplePoint = new(-3, 4);
    internal static readonly TileCell SampleTile = new(2, 17, TileTransform.FlipX);
    private const int SampleInt = -123_456;
    private const double SampleFloat = 2.5;
    private const string SampleString = "door-7";
    private const uint SampleColor = 0x1122_33FFu;
    private const int SampleObject = 7;

    public static TheoryData<TilePropertyType, TilePropertyType> TypePairs()
    {
        TheoryData<TilePropertyType, TilePropertyType> data = [];
        foreach (TilePropertyType type in Enum.GetValues<TilePropertyType>())
        {
            foreach (TilePropertyType getter in Enum.GetValues<TilePropertyType>())
            {
                data.Add(type, getter);
            }
        }

        return data;
    }

    public static TheoryData<TilePropertyType> Types() => [.. Enum.GetValues<TilePropertyType>()];

    [Theory]
    [MemberData(nameof(TypePairs))]
    public void Getter_MatchesType_OthersThrow(TilePropertyType type, TilePropertyType getter)
    {
        TileProperty property = Make(type, "speed");

        Assert.Equal("speed", property.Name);
        Assert.Equal(type, property.Type);
        if (type == getter)
        {
            Assert.Equal(SampleValue(type), Read(property, getter));
        }
        else
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => Read(property, getter));
            Assert.Contains("'speed'", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"is a {type} property", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"as a {getter} property", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FileNone_ObjectMinusOne()
    {
        var file = TileProperty.FromFile("image", default);
        var target = TileProperty.FromObject("target", -1);

        Assert.True(file.GetFile().IsNone);
        Assert.Equal(-1, target.GetObject());
    }

    [Fact]
    public void Default_EmptyNameBoolFalse()
    {
        TileProperty property = default;

        Assert.Equal(string.Empty, property.Name);
        Assert.Equal(TilePropertyType.Bool, property.Type);
        Assert.False(property.GetBool());
        Assert.Throws<InvalidOperationException>(() => property.GetInt());
    }

    [Fact]
    public void Values_EdgesRoundTrip()
    {
        Assert.False(TileProperty.FromBool("b", false).GetBool());
        Assert.Equal(int.MinValue, TileProperty.FromInt("i", int.MinValue).GetInt());
        Assert.Equal(int.MaxValue, TileProperty.FromInt("i", int.MaxValue).GetInt());
        Assert.Equal(
            BitConverter.DoubleToInt64Bits(-0.0),
            BitConverter.DoubleToInt64Bits(TileProperty.FromFloat("f", -0.0).GetFloat()));
        Assert.Equal(double.MaxValue, TileProperty.FromFloat("f", double.MaxValue).GetFloat());
        Assert.Equal(double.Epsilon, TileProperty.FromFloat("f", double.Epsilon).GetFloat());
        Assert.Equal(string.Empty, TileProperty.FromString("s", string.Empty).GetString());
        Assert.Equal(uint.MaxValue, TileProperty.FromColor("c", uint.MaxValue).GetColor());
        Assert.Equal(0u, TileProperty.FromColor("c", 0).GetColor());
        Assert.Equal(0, TileProperty.FromObject("o", 0).GetObject());
        Assert.Equal(int.MaxValue, TileProperty.FromObject("o", int.MaxValue).GetObject());
        Assert.Equal(new TileCoord(5, -6), TileProperty.FromPoint("p", new TileCoord(5, -6)).GetPoint());
        Assert.Equal(new TileCoord(-1, -1), TileProperty.FromPoint("p", new TileCoord(-1, -1)).GetPoint());
        Assert.Equal(
            new TileCoord(int.MinValue, int.MaxValue),
            TileProperty.FromPoint("p", new TileCoord(int.MinValue, int.MaxValue)).GetPoint());
        Assert.Equal(TileCell.Empty, TileProperty.FromTile("t", TileCell.Empty).GetTile());
        TileCell last = new(255, 65_535, TileTransform.FlipX | TileTransform.FlipY | TileTransform.Diagonal);
        Assert.Equal(last, TileProperty.FromTile("t", last).GetTile());
    }

    [Theory]
    [MemberData(nameof(Types))]
    public void Factory_NullName_Throws(TilePropertyType type)
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => Make(type, null!));

        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void FromString_NullValue_Throws()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => TileProperty.FromString("s", null!));

        Assert.Equal("value", ex.ParamName);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(int.MinValue)]
    public void FromObject_BelowMinusOne_Throws(int index)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => TileProperty.FromObject("target", index));

        Assert.Equal("index", ex.ParamName);
    }

    // A property of each type with its sample value.
    internal static TileProperty Make(TilePropertyType type, string name) => type switch
    {
        TilePropertyType.Bool => TileProperty.FromBool(name, true),
        TilePropertyType.Int => TileProperty.FromInt(name, SampleInt),
        TilePropertyType.Float => TileProperty.FromFloat(name, SampleFloat),
        TilePropertyType.String => TileProperty.FromString(name, SampleString),
        TilePropertyType.Color => TileProperty.FromColor(name, SampleColor),
        TilePropertyType.File => TileProperty.FromFile(name, SampleFile),
        TilePropertyType.Object => TileProperty.FromObject(name, SampleObject),
        TilePropertyType.Point => TileProperty.FromPoint(name, SamplePoint),
        TilePropertyType.Tile => TileProperty.FromTile(name, SampleTile),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static object SampleValue(TilePropertyType type) => type switch
    {
        TilePropertyType.Bool => true,
        TilePropertyType.Int => SampleInt,
        TilePropertyType.Float => SampleFloat,
        TilePropertyType.String => SampleString,
        TilePropertyType.Color => SampleColor,
        TilePropertyType.File => SampleFile,
        TilePropertyType.Object => SampleObject,
        TilePropertyType.Point => SamplePoint,
        TilePropertyType.Tile => SampleTile,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private static object Read(TileProperty property, TilePropertyType getter) => getter switch
    {
        TilePropertyType.Bool => property.GetBool(),
        TilePropertyType.Int => property.GetInt(),
        TilePropertyType.Float => property.GetFloat(),
        TilePropertyType.String => property.GetString(),
        TilePropertyType.Color => property.GetColor(),
        TilePropertyType.File => property.GetFile(),
        TilePropertyType.Object => property.GetObject(),
        TilePropertyType.Point => property.GetPoint(),
        TilePropertyType.Tile => property.GetTile(),
        _ => throw new ArgumentOutOfRangeException(nameof(getter)),
    };
}
