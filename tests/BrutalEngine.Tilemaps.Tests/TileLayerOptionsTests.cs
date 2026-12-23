using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Rendering2D;
using BrutalEngine.Tilemaps.Internal;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The options of a tile layer, their checks and the range of cells (docs/design/tilemaps.md section 3).</summary>
public sealed class TileLayerOptionsTests
{
    private static readonly TileLayerOptions _ground = new() { Name = "ground" };

    private static readonly Dictionary<string, TileLayerOptions> _valid = new()
    {
        ["defaults"] = _ground,
        ["name of 1 character"] = new() { Name = "g" },
        ["name of 256 characters"] = new() { Name = new string('g', 256) },
        ["IntGrid"] = _ground with { Kind = TileLayerKind.IntGrid },
        ["opacity 0"] = Styled(static style => style with { Opacity = 0 }),
        ["opacity 1"] = Styled(static style => style with { Opacity = 1 }),
        ["style of zeros"] = _ground with { Style = default },
        ["largest offset"] = Styled(static style => style with { Offset = new Vector2(float.MaxValue, float.MinValue) }),
        ["largest parallax"] = Styled(static style => style with { Parallax = new Vector2(float.MinValue, float.MaxValue) }),
    };

    public static TheoryData<string> ValidRows => new(_valid.Keys);

    [Fact]
    public void Defaults_AndEquality()
    {
        Assert.Equal((TileLayerKind.Tiles, default(TileRect)), (_ground.Kind, _ground.Bounds));
        Assert.Equal(TileLayerStyle.Default, _ground.Style);

        TileLayerOptions[] others =
        [
            _ground with { Name = "Ground" },
            _ground with { Kind = TileLayerKind.IntGrid },
            _ground with { Bounds = new TileRect(0, 0, 1, 1) },
            Styled(static style => style with { Layer = new RenderLayer(0), Order = 0 }),
        ];

        Assert.Equal(new TileLayerOptions { Name = "ground" }, _ground);
        foreach (TileLayerOptions other in others)
        {
            Assert.NotEqual(_ground, other);
            Assert.Equal(other, other with { });
        }
    }

    [Theory]
    [MemberData(nameof(ValidRows))]
    public void ValidOptions_Pass(string row) => _valid[row].Validate();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void InvalidOptions_Throw_NoName(string? name)
    {
        // The style is broken too: the name is checked first.
        TileLayerOptions options = Styled(static style => style with { Opacity = 2 }) with { Name = name! };

        AssertThrows<ArgumentException>(options, "TileLayerOptions.Name is null or empty, expected 1 to 256 characters");
    }

    [Fact]
    public void InvalidOptions_Throw_LongName()
    {
        string shown = new('g', 64);

        AssertThrows<ArgumentException>(
            new TileLayerOptions { Name = new string('g', 257) },
            $"layer '{shown}...': TileLayerOptions.Name has 257 characters, expected 1 to 256");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(3)]
    public void InvalidOptions_Throw_Kind(int kind)
    {
        AssertThrows<ArgumentOutOfRangeException>(
            _ground with { Kind = (TileLayerKind)kind },
            $"layer 'ground': TileLayerOptions.Kind is {kind}, expected 0 (Tiles) or 1 (IntGrid); object layers (2) come from map assets only");
    }

    [Theory]
    [InlineData("Offset", float.NaN, 2f, "(NaN, 2), expected finite numbers")]
    [InlineData("Offset", 2f, float.NaN, "(2, NaN), expected finite numbers")]
    [InlineData("Offset", float.PositiveInfinity, 2f, "(Infinity, 2), expected finite numbers")]
    [InlineData("Offset", 2f, float.NegativeInfinity, "(2, -Infinity), expected finite numbers")]
    [InlineData("Parallax", float.NaN, 2f, "(NaN, 2), expected finite numbers")]
    [InlineData("Parallax", 2f, float.NaN, "(2, NaN), expected finite numbers")]
    [InlineData("Parallax", float.NegativeInfinity, 2f, "(-Infinity, 2), expected finite numbers")]
    [InlineData("Parallax", 2f, float.PositiveInfinity, "(2, Infinity), expected finite numbers")]
    [InlineData("Opacity", -float.Epsilon, 0f, "-1E-45, expected 0 to 1")]
    [InlineData("Opacity", 1.0000001f, 0f, "1.0000001, expected 0 to 1")]
    [InlineData("Opacity", float.NaN, 0f, "NaN, expected 0 to 1")]
    [InlineData("Opacity", float.PositiveInfinity, 0f, "Infinity, expected 0 to 1")]
    [InlineData("Opacity", float.NegativeInfinity, 0f, "-Infinity, expected 0 to 1")]
    public void InvalidOptions_Throw(string member, float first, float second, string problem)
    {
        TileLayerOptions options = Styled(style => member switch
        {
            "Offset" => style with { Offset = new Vector2(first, second) },
            "Parallax" => style with { Parallax = new Vector2(first, second) },
            _ => style with { Opacity = first },
        });

        // A culture that writes numbers its own way: a message must not depend on it.
        CultureInfo before = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = "_";
        culture.NumberFormat.NaNSymbol = "none";
        CultureInfo.CurrentCulture = culture;
        try
        {
            AssertThrows<ArgumentOutOfRangeException>(options, $"layer 'ground': TileLayerStyle.{member} is {problem}");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // -1,048,576 to 1,048,575 on each axis.
    [Theory]
    [InlineData(-1_048_576, -1_048_576, 2_097_152, 2_097_152, true)]
    [InlineData(-1_048_576, -1_048_576, 2_097_153, 1, false)]
    [InlineData(-1_048_576, -1_048_576, 1, 2_097_153, false)]
    [InlineData(-1_048_577, 0, 1, 1, false)]
    [InlineData(0, -1_048_577, 1, 1, false)]
    [InlineData(1_048_575, 1_048_575, 1, 1, true)]
    [InlineData(1_048_576, 0, 1, 1, false)]
    [InlineData(0, 1_048_576, 1, 1, false)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, false)]
    [InlineData(int.MaxValue, 0, int.MaxValue, 1, false)]
    [InlineData(0, int.MaxValue, 1, int.MaxValue, false)]
    [InlineData(int.MinValue, 0, int.MaxValue, 1, false)]
    [InlineData(int.MaxValue, int.MinValue, 0, 5, true)]
    [InlineData(int.MinValue, int.MaxValue, 5, 0, true)]
    [InlineData(int.MaxValue, int.MaxValue, -1, int.MinValue, true)]
    public void Bounds_AtTheEdges(int x, int y, int width, int height, bool valid)
    {
        TileRect bounds = new(x, y, width, height);
        Assert.Equal(valid, CellRange.Contains(bounds));

        TileLayerOptions options = _ground with { Bounds = bounds };
        if (valid)
        {
            options.Validate();
        }
        else
        {
            AssertThrows<ArgumentOutOfRangeException>(
                options,
                $"layer 'ground': TileLayerOptions.Bounds is {width} x {height} cells at ({x}, {y}), expected cells from -1048576 to 1048575");
        }
    }

    [Theory]
    [InlineData(-1_048_576, 1_048_575, true)]
    [InlineData(1_048_575, -1_048_576, true)]
    [InlineData(-1_048_577, 0, false)]
    [InlineData(0, -1_048_577, false)]
    [InlineData(1_048_576, 0, false)]
    [InlineData(0, 1_048_576, false)]
    [InlineData(int.MinValue, int.MaxValue, false)]
    public void CellRange_Cell(int x, int y, bool inside) => Assert.Equal(inside, CellRange.Contains(new TileCoord(x, y)));

    [Fact]
    public void Message_ShowsAtMost64Characters()
    {
        string start = new('g', 62);

        AssertShown(start + "ab", start + "ab");
        AssertShown(start + "ab...", start + "abc");

        // U+1F600 takes two characters: kept whole up to the 64th, left out whole when the cut would split it.
        AssertShown(start + "\U0001F600...", start + "\U0001F600c");
        AssertShown(start + "a...", start + "a\U0001F600");

        // What could break a log line or isn't valid text is escaped: a line feed, and half of a surrogate pair.
        AssertShown("a\\u000Ab\\uD83D", "a\nb" + (char)0xD83D);

        // Every other way to start a new line, and marks that turn the direction of what follows.
        AssertShown("a\\u0085b\\u2028c\\u2029", "a\u0085b\u2028c\u2029");
        AssertShown("a\\u202Eb\\u2069", "a\u202Eb\u2069");
    }

    // In a message of the options, and in one of the style, which quotes the name by itself.
    private static void AssertShown(string shown, string name)
    {
        AssertThrows<ArgumentOutOfRangeException>(
            _ground with { Name = name, Kind = TileLayerKind.Objects },
            $"layer '{shown}': TileLayerOptions.Kind is 2, expected 0 (Tiles) or 1 (IntGrid); object layers (2) come from map assets only");
        AssertThrows<ArgumentOutOfRangeException>(
            Styled(static style => style with { Opacity = 2 }) with { Name = name },
            $"layer '{shown}': TileLayerStyle.Opacity is 2, expected 0 to 1");
    }

    private static void AssertThrows<T>(TileLayerOptions options, string message)
        where T : ArgumentException
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        T thrown;
        try
        {
            CultureInfo.CurrentCulture = changed;
            thrown = Assert.Throws<T>(options.Validate);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal(message + " (Parameter 'options')", thrown.Message);
    }

    private static TileLayerOptions Styled(Func<TileLayerStyle, TileLayerStyle> change) =>
        _ground with { Style = change(TileLayerStyle.Default) };
}
