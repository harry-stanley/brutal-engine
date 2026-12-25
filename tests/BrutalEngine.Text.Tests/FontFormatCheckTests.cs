using System;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>
/// The check of a face that FreeType has opened, and the names it shows, by table (docs/design/text.md, section 3). It
/// covers what no generated file is: CFF, colour and bitmap fonts.
/// </summary>
public sealed unsafe class FontFormatCheckTests
{
    private const string Bare = "file, expected one with the OpenType tables";
    private const string ColourOnly = "its glyphs are colour bitmaps only, expected outlines";
    private const string Nothing = "it has neither outlines nor bitmap strikes";

    // The flags in FreeType's own numbers: 1 outlines, 2 strikes, 8 the OpenType tables, 0x4000 colour. 0x850 are others that
    // a font can have: horizontal, kerning and a hinter.
    [Theory]
    [InlineData("TrueType", 0x0009, null)]
    [InlineData("CFF", 0x0009, null)]
    [InlineData("TrueType", 0x000A, null)]
    [InlineData("CFF", 0x000A, null)]
    [InlineData("TrueType", 0x000B, null)]
    [InlineData("TrueType", 0x4009, null)]
    [InlineData("CFF", 0x400B, null)]
    [InlineData("TrueType", 0x0859, null)]
    [InlineData("TrueType", 0x400A, ColourOnly)]
    [InlineData("CFF", 0x400A, ColourOnly)]
    [InlineData("TrueType", 0x4008, ColourOnly)]
    [InlineData("TrueType", 0x0008, Nothing)]
    [InlineData("CFF", 0x0858, Nothing)]
    [InlineData("CFF", 0x0001, "it is a bare CFF " + Bare)]
    [InlineData("CFF", 0x0A11, "it is a bare CFF " + Bare)]
    [InlineData("TrueType", 0x4003, "it is a bare TrueType " + Bare)]
    [InlineData("Type 1", 0x0001, "the font format is 'Type 1', expected TrueType or OpenType CFF")]
    [InlineData("CID Type 1", 0x0009, "the font format is 'CID Type 1', expected")]
    [InlineData("BDF", 0x0002, "the font format is 'BDF', expected")]
    [InlineData("PCF", 0x0002, "the font format is 'PCF', expected")]
    [InlineData("Windows FNT", 0x0002, "the font format is 'Windows FNT', expected")]
    [InlineData("PFR", 0x0001, "the font format is 'PFR', expected")]
    [InlineData("truetype", 0x0009, "the font format is 'truetype', expected")]
    [InlineData("TrueType 2", 0x0009, "the font format is 'TrueType 2', expected")]
    [InlineData("CFF 2", 0x0009, "the font format is 'CFF 2', expected")]
    [InlineData("", 0x0009, "the font format is '', expected")]
    public void Table(string format, long flags, string? problem)
    {
        Result checkedFace = FaceCheck.Check(Encoding.ASCII.GetBytes(format), flags, Result.Success, 5);

        Assert.Equal(problem is null, checkedFace.IsSuccess);
        if (problem is not null)
        {
            Assert.Equal(problem == Nothing ? ErrorKind.InvalidData : ErrorKind.Unsupported, checkedFace.Error.Kind);
            Assert.StartsWith(problem, checkedFace.Error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(65_536, true)]
    [InlineData(65_537, false)]
    public void GlyphCount_HasItsLimits(long count, bool valid)
    {
        Result checkedFace = FaceCheck.Check("CFF"u8, 9, Result.Success, count);

        Assert.Equal(valid, checkedFace.IsSuccess);
        Assert.True(valid || checkedFace.Error == new EngineError(ErrorKind.InvalidData, $"it has {count} glyphs, expected 1 to 65,536"));
    }

    // Each row breaks one more rule than the next one, so the first rule in the order is the one that is named.
    [Theory]
    [InlineData("PFR", 0x4000, false, 0, "the font format is")]
    [InlineData("CFF", 0x4000, false, 0, "it is a bare")]
    [InlineData("CFF", 0x4008, false, 0, "it has no Unicode character map: ")]
    [InlineData("CFF", 0x4008, true, 0, "it has 0 glyphs")]
    [InlineData("CFF", 0x0008, true, 0, "it has 0 glyphs")]
    [InlineData("CFF", 0x4008, true, 1, ColourOnly)]
    public void TwoProblems_TheFirstIsNamed(string format, long flags, bool hasMap, long glyphs, string problem)
    {
        Result map = hasMap ? Result.Success : FtCheck.Check(0x26, "FT_Select_Charmap");

        Assert.StartsWith(
            problem, FaceCheck.Check(Encoding.ASCII.GetBytes(format), flags, map, glyphs).Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Menu", "'Menu'")]
    [InlineData("", "''")]
    [InlineData("a\nb\u0085\u2028\u2029\u202E\u2069c", @"'a\u000Ab\u0085\u2028\u2029\u202E\u2069c'")]
    [InlineData("caf\u00E9 \U0001F600", "'caf\u00E9 \U0001F600'")]
    public void Quote_EscapesWhatCouldForgeALine(string name, string expected) => Assert.Equal(expected, FontNames.Quote(name));

    [Fact]
    public void Quote_CutsAt64Characters()
    {
        string name = string.Concat(Enumerable.Range(0, 63).Select(i => (char)('0' + (i % 10))));

        Assert.Equal($"'{name}Z'", FontNames.Quote(name + "Z"));
        Assert.Equal($"'{name}Z...'", FontNames.Quote(name + "ZY"));
        Assert.Equal($"'{name}...'", FontNames.Quote(name + "\U0001F600"));

        // A lone surrogate, built here because an attribute can't hold one.
        Assert.Equal(@"'\uD800'", FontNames.Quote(((char)0xD800).ToString()));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    public void Read_TakesLatin1UpTo256Bytes(int length)
    {
        byte[] name = [.. Enumerable.Range(0, length).Select(i => (byte)(0xFF - (i % 200))), 0];

        fixed (byte* start = name)
        {
            Assert.Equal(new string([.. name.Take(Math.Min(length, 256)).Select(b => (char)b)]), FontNames.Read(start));
        }

        Assert.Equal(string.Empty, FontNames.Read(null));
    }
}
