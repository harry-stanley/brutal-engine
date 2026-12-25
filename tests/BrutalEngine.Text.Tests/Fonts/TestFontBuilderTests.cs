using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.InteropServices;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Fonts;

/// <summary>
/// Proves the fonts <see cref="TestFontBuilder"/> writes: FreeType opens them and reads back what the builder was given,
/// and their checksums and layout follow the OpenType specification, read here straight from the bytes.
/// </summary>
public sealed unsafe class TestFontBuilderTests
{
    // FreeType error codes (freetype/fterrdef.h:71 and :121 in Ahwoo.Brutal.FreeType 2026.10.2).
    private const int InvalidArgument = 0x06;
    private const int InvalidCharMapHandle = 0x26;

    // FT_ENCODING_MS_SYMBOL, FT_ENC_TAG('s', 'y', 'm', 'b'), and FT_ENCODING_UNICODE, FT_ENC_TAG('u', 'n', 'i', 'c')
    // (freetype/freetype.h:931 and :932).
    private const uint EncodingMsSymbol = 0x73796D62;
    private const uint EncodingUnicode = 0x756E6963;

    // Flags and modes from that package's freetype/freetype.h (lines 1419, 3502, 3504, 3791 and 3951).
    private const int FaceFlagKerning = 1 << 6;
    private const int LoadNoHinting = 1 << 1;
    private const int LoadNoBitmap = 1 << 3;
    private const int RenderModeNormal = 0;
    private const uint KerningUnscaled = 2;

    private static readonly string[] _tableTags = ["OS/2", "cmap", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name", "post"];

    [Fact]
    public void BuiltFont_OpensMapsAndLoads()
    {
        using FreeTypeTestFace font = new(ReferenceFont().Build());

        Assert.Equal(0, font.Status);
        FtFaceRec* face = font.Face;
        Assert.Equal("TrueType", Text(FreeTypeNative.GetFontFormat(face)));
        Assert.Equal(1, face->NumFaces.Value);
        Assert.Equal("Reference Face", Text(face->FamilyName));
        Assert.Equal("Plain", Text(face->StyleName));
        Assert.Equal((1024, 820, -204), (face->UnitsPerEm, face->Ascender, face->Descender));

        // The four glyphs added, after .notdef as glyph 0.
        Assert.Equal(5, face->NumGlyphs.Value);
        Assert.Equal([1, 2, 3, 4], "VA é".Select(font.GetCharIndex));
        Assert.Equal([0, 0, 0], "B\u0001\uFFFF".Select(font.GetCharIndex));

        // At one pixel per font unit, a glyph's unhinted metrics are its font units in 26.6 fixed point.
        Assert.Equal(0, FreeTypeNative.SetPixelSizes(face, 0, 1024));
        Assert.Equal((512, 102, 716, 307, 716), LoadedMetrics(face, 0));
        Assert.Equal((620, 10, 700, 600, 700), LoadedMetrics(face, 1));
        Assert.Equal((610, 50, 710, 500, 710), LoadedMetrics(face, 2));
        Assert.Equal((300, 0, 0, 0, 0), LoadedMetrics(face, 3));
        Assert.Equal((480, -20, 400, 450, 600), LoadedMetrics(face, 4));
    }

    [Theory]
    [InlineData('A', 1.0)]
    [InlineData('V', 0.5)]
    public void Glyph_RendersItsShape(char character, double coverage)
    {
        using FreeTypeTestFace font = new(ReferenceFont().Build());
        FtFaceRec* face = font.Face;
        Assert.Equal(0, FreeTypeNative.SetPixelSizes(face, 0, 1024));
        Assert.Equal(0, FreeTypeNative.LoadGlyph(face, (uint)font.GetCharIndex(character), LoadNoHinting | LoadNoBitmap));
        Assert.Equal(0, FreeTypeNative.RenderGlyph(face->Glyph, RenderModeNormal));

        // Sound: the slot's bitmap is valid until the next load or render on this face, and each row read is Width bytes
        // of the Pitch bytes FreeType gives a row (8-bit coverage in the normal render mode).
        FtBitmap bitmap = face->Glyph->Bitmap;
        Assert.True(bitmap.Pitch >= bitmap.Width, "The bitmap's rows run top-down.");
        long sum = 0;
        for (int row = 0; row < bitmap.Rows; row++)
        {
            foreach (byte pixel in new ReadOnlySpan<byte>(bitmap.Buffer + ((nint)row * bitmap.Pitch), (int)bitmap.Width))
            {
                sum += pixel;
            }
        }

        // A box covers its bounds and a triangle half of them.
        Assert.Equal(coverage, sum / (255.0 * bitmap.Width * bitmap.Rows), 0.005);
    }

    [Fact]
    public void GlyphIndex_CountsFromOneInTheOrderAdded()
    {
        TestFontBuilder builder = ReferenceFont();

        Assert.Equal([1, 2, 3, 4], "VA é".Select(builder.GlyphIndex));
        Assert.Throws<ArgumentException>("character", () => builder.GlyphIndex('B'));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Checksums_MatchSpecificationRule(bool kerned)
    {
        byte[] file = (kerned ? KernedFont() : ReferenceFont()).Build();

        AssertChecksums(file, 0, file.Length);
    }

    [Fact]
    public void Tables_FourByteAligned()
    {
        byte[] plain = ReferenceFont().Build();
        byte[] kerned = KernedFont().Build();

        Assert.Equal(plain.Length, AssertTablesAligned(plain, 0, _tableTags));
        Assert.Equal(kerned.Length, AssertTablesAligned(kerned, 0, [.. _tableTags[..6], "kern", .. _tableTags[6..]]));

        // The binary-search fields for 10 and 11 tables: 16 x the largest power of 2 up to that, its exponent and the rest.
        Assert.Equal((128, 3, 32), (U16(plain, 6), U16(plain, 8), U16(plain, 10)));
        Assert.Equal((128, 3, 48), (U16(kerned, 6), U16(kerned, 8), U16(kerned, 10)));
    }

    [Fact]
    public void Collection_TwoFaces()
    {
        byte[] file = TestFontBuilder.BuildCollection(ReferenceFont(), new TestFontBuilder().AddGlyph('B', TestFontOutline.Box(0, 0, 400, 300), 450));

        using FreeTypeTestFace first = new(file, 0);
        using FreeTypeTestFace second = new(file, 1);
        using FreeTypeTestFace past = new(file, 2);

        Assert.Equal((2, 0, 5), (first.Face->NumFaces.Value, first.Face->FaceIndex.Value, first.Face->NumGlyphs.Value));
        Assert.Equal((2, 1, 2), (second.Face->NumFaces.Value, second.Face->FaceIndex.Value, second.Face->NumGlyphs.Value));
        Assert.Equal(("Reference Face", "Brutal Test"), (Text(first.Face->FamilyName), Text(second.Face->FamilyName)));
        Assert.Equal((2, 0), (first.GetCharIndex('A'), first.GetCharIndex('B')));
        Assert.Equal((0, 1), (second.GetCharIndex('A'), second.GetCharIndex('B')));
        Assert.Equal(0, FreeTypeNative.SetPixelSizes(second.Face, 0, 1000));
        Assert.Equal((450, 0, 300, 400, 300), LoadedMetrics(second.Face, 1));
        Assert.Equal(InvalidArgument, past.Status);
    }

    [Fact]
    public void Collection_FacesFollowTheTableRules()
    {
        byte[] file = TestFontBuilder.BuildCollection(ReferenceFont(), new TestFontBuilder());

        // A version 1.0 header with each font's offset, then the fonts one after the other.
        Assert.Equal("ttcf", System.Text.Encoding.ASCII.GetString(file, 0, 4));
        Assert.Equal((0x0001_0000u, 2u, 20u), (U32(file, 4), U32(file, 8), U32(file, 12)));
        int second = AssertTablesAligned(file, 20, _tableTags);
        Assert.Equal((uint)second, U32(file, 16));
        Assert.Equal(file.Length, AssertTablesAligned(file, second, _tableTags));
        AssertChecksums(file, 20, second);
        AssertChecksums(file, second, file.Length);
    }

    [Fact]
    public void BuildCollection_NoFaces_Throws()
    {
        Assert.Throws<ArgumentException>("faces", () => TestFontBuilder.BuildCollection());
    }

    [Fact]
    public void KernPair_Reported()
    {
        byte[] file = KernedFont().Build();
        using FreeTypeTestFace font = new(file);

        Assert.NotEqual(0, font.Face->FaceFlags.Value & FaceFlagKerning);
        Assert.Equal(-80, Kerning(font, 'A', 'V'));
        Assert.Equal(-95, Kerning(font, 'V', 'A'));
        Assert.Equal(40, Kerning(font, 'é', 'A'));
        Assert.Equal(0, Kerning(font, 'A', 'A'));

        // The table lists the pairs in glyph order, whatever the order they were added in, after the binary-search fields
        // for 3 pairs of 6 bytes. FreeType reads an unsorted list too, so only the bytes show it.
        int kern = ReadDirectory(file).Single(table => table.Tag == "kern").Offset;
        Assert.Equal((3, 12, 1, 6), (U16(file, kern + 10), U16(file, kern + 12), U16(file, kern + 14), U16(file, kern + 16)));
        Assert.Equal([0x0001_0002u, 0x0002_0001u, 0x0004_0002u], Enumerable.Range(0, 3).Select(pair => U32(file, kern + 18 + (6 * pair))));
    }

    [Fact]
    public void NoKern_Zero()
    {
        using FreeTypeTestFace font = new(ReferenceFont().Build());

        Assert.Equal(0, font.Face->FaceFlags.Value & FaceFlagKerning);
        Assert.Equal(0, Kerning(font, 'A', 'V'));
    }

    // The statuses are the ones the pinned FreeType 2.14.3 returned on linux-x64: Unknown_File_Format (twice),
    // Horiz_Header_Missing, Locations_Missing, Invalid_File_Format from its Type 1 driver, and Corrupted_Font_Glyphs from
    // its BDF driver. It answers 0x55 (Invalid_Stream_Operation) for any file under 128 bytes that no driver recognises,
    // so the cut in the directory, which ends at byte 172, is past that.
    [Theory]
    [InlineData("cut in the table directory", 0x02)]
    [InlineData("cut in glyf", 0x02)]
    [InlineData("cut in hhea", 0x8F)]
    [InlineData("cut in loca", 0x90)]
    [InlineData("Type 1 header", 0x03)]
    [InlineData("BDF without its glyphs", 0xBA)]
    public void Malformed_FailsWithStatus(string form, int status)
    {
        byte[] file = form switch
        {
            "cut in the table directory" => ReferenceFont().BuildTruncated(150),
            "cut in glyf" => ReferenceFont().BuildTruncated(400),
            "cut in hhea" => ReferenceFont().BuildTruncated(550),
            "cut in loca" => ReferenceFont().BuildTruncated(600),
            "Type 1 header" => TestFontBuilder.Type1Header(),
            "BDF without its glyphs" => TestFontBuilder.BdfWithoutGlyphs(),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, "Not a malformed form."),
        };
        using FreeTypeTestFace font = new(file);

        Assert.Equal(status, font.Status);
    }

    // Cut at the first byte of maxp, which holds the glyph count, inside it, and in name, after it.
    [Theory]
    [InlineData(612, 0)]
    [InlineData(620, 0)]
    [InlineData(700, 5)]
    public void Truncated_InMaxpOrLater_Opens(int length, int glyphs)
    {
        using FreeTypeTestFace font = new(ReferenceFont().BuildTruncated(length));

        Assert.Equal((0, glyphs), (font.Status, font.Face->NumGlyphs.Value));
    }

    [Fact]
    public void BuildTruncated_KeepsTheFirstBytes()
    {
        byte[] whole = ReferenceFont().Build();

        Assert.Equal(whole[..700], ReferenceFont().BuildTruncated(700));
        Assert.Equal(whole, ReferenceFont().BuildTruncated(whole.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceFont().BuildTruncated(whole.Length + 1));
    }

    [Fact]
    public void NoUnicodeCmap_MapsNothing()
    {
        byte[] file = ReferenceFont().BuildWithoutUnicodeCmap();
        using FreeTypeTestFace font = new(file);

        Assert.Equal((0, 5, 1), (font.Status, font.Face->NumGlyphs.Value, font.Face->NumCharmaps));
        Assert.Equal(0, font.Face->Charmap);
        Assert.Equal([0, 0, 0], "VA".Select(font.GetCharIndex));
        Assert.Equal(InvalidCharMapHandle, FreeTypeNative.SelectCharmap(font.Face, EncodingUnicode));

        // The one character map is the symbol one: Windows (platform 3), encoding 0.
        int cmap = ReadDirectory(file).Single(table => table.Tag == "cmap").Offset;
        Assert.Equal((1, 3, 0), (U16(file, cmap + 2), U16(file, cmap + 4), U16(file, cmap + 6)));
        AssertChecksums(file, 0, file.Length);

        // Selected by hand, it has each character at U+F000 plus its code.
        Assert.Equal(0, FreeTypeNative.SelectCharmap(font.Face, EncodingMsSymbol));
        Assert.Equal([1, 2, 4], "\uF056\uF041\uF0E9".Select(font.GetCharIndex));
    }

    [Fact]
    public void BuildWithoutUnicodeCmap_CharacterAboveFF_Throws()
    {
        TestFontBuilder builder = new TestFontBuilder().AddGlyph('\u00FF', TestFontOutline.Empty, 500);
        Assert.NotEmpty(builder.BuildWithoutUnicodeCmap());

        builder.AddGlyph('\u0100', TestFontOutline.Empty, 500);

        Assert.Throws<InvalidOperationException>(builder.BuildWithoutUnicodeCmap);
    }

    [Fact]
    public void WithKerning_PairItCannotAdd_Throws()
    {
        TestFontBuilder builder = KernedFont();

        Assert.Throws<ArgumentException>("character", () => builder.WithKerning('A', 'B', 10));
        Assert.Throws<ArgumentException>("character", () => builder.WithKerning('B', 'A', 10));
        Assert.Throws<ArgumentException>(() => builder.WithKerning('A', 'V', 10));
    }

    [Fact]
    public void Output_Deterministic_CrcLiteral()
    {
        Assert.Equal(0xCBF4_3926u, Crc32("123456789"u8)); // The CRC-32 check value, so the helper is the usual CRC-32.
        TestFontBuilder builder = ReferenceFont();

        byte[] file = builder.Build();

        Assert.Equal(file, builder.Build());
        Assert.Equal(file, ReferenceFont().Build());
        Assert.Equal(0xAAC8_6AE6u, Crc32(file));
    }

    [Fact]
    public void AddGlyph_CharacterItCannotMap_Throws()
    {
        TestFontBuilder builder = new TestFontBuilder().AddGlyph('A', TestFontOutline.Empty, 500);

        Assert.Throws<ArgumentException>("character", () => builder.AddGlyph('A', TestFontOutline.Empty, 500));

        // U+FFFF is the end marker of the character map's format.
        Assert.Throws<ArgumentException>("character", () => builder.AddGlyph('\uFFFF', TestFontOutline.Empty, 500));
    }

    [Theory]
    [InlineData(65_536, 800)]
    [InlineData(-1, 800)]
    [InlineData(500, 32_768)]
    [InlineData(500, -32_769)]
    public void Build_ValueOutsideItsField_Throws(int advance, int ascender)
    {
        TestFontBuilder builder = new TestFontBuilder { Ascender = ascender }.AddGlyph('A', TestFontOutline.Empty, advance);

        Assert.Throws<OverflowException>(builder.Build);
    }

    // FreeType's range, which the builder doesn't check: Invalid_Table outside it.
    [Theory]
    [InlineData(15, 0x08)]
    [InlineData(16, 0)]
    [InlineData(16_384, 0)]
    [InlineData(16_385, 0x08)]
    public void UnitsPerEm_OutsideFreeTypesRange_IsRefused(int unitsPerEm, int status)
    {
        using FreeTypeTestFace font = new(new TestFontBuilder { UnitsPerEm = unitsPerEm }.Build());

        Assert.Equal(status, font.Status);
    }

    [Fact]
    public void UnitsPerEm_WithoutRoomForNotDef_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>("xMin", new TestFontBuilder { UnitsPerEm = 0 }.Build);
    }

    [Fact]
    public void AverageAdvance_CountsGlyphsWithAnAdvance()
    {
        byte[] file = new TestFontBuilder().AddGlyph('A', TestFontOutline.Empty, 0).AddGlyph('B', TestFontOutline.Empty, 300).Build();

        // OS/2 version 4, then xAvgCharWidth: the mean of .notdef's 500 and B's 300, without A's 0.
        int os2 = ReadDirectory(file).Single(table => table.Tag == "OS/2").Offset;
        Assert.Equal((4, 400), (U16(file, os2), U16(file, os2 + 2)));
    }

    [Theory]
    [InlineData(0, 0, 0, 10, "xMin")]
    [InlineData(0, 10, 10, 10, "yMin")]
    public void Outline_EmptyBounds_Throws(int xMin, int yMin, int xMax, int yMax, string parameter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(parameter, () => TestFontOutline.Box(xMin, yMin, xMax, yMax));
        Assert.Throws<ArgumentOutOfRangeException>(parameter, () => TestFontOutline.Triangle(xMin, yMin, xMax, yMax));
    }

    // Every value differs from the builder's defaults, and the characters are neither in code order nor consecutive.
    internal static TestFontBuilder ReferenceFont() => new TestFontBuilder
    {
        UnitsPerEm = 1024,
        Ascender = 820,
        Descender = -204,
        FamilyName = "Reference Face",
        StyleName = "Plain",
    }
        .AddGlyph('V', TestFontOutline.Triangle(10, 0, 610, 700), 620)
        .AddGlyph('A', TestFontOutline.Box(50, 0, 550, 710), 610)
        .AddGlyph(' ', TestFontOutline.Empty, 300)
        .AddGlyph('é', TestFontOutline.Box(-20, -200, 430, 400), 480);

    // The pairs are not in glyph order.
    private static TestFontBuilder KernedFont() =>
        ReferenceFont().WithKerning('é', 'A', 40).WithKerning('A', 'V', -80).WithKerning('V', 'A', -95);

    private static long Kerning(FreeTypeTestFace font, char left, char right)
    {
        FtVector kerning;
        Assert.Equal(0, FreeTypeNative.GetKerning(font.Face, (uint)font.GetCharIndex(left), (uint)font.GetCharIndex(right), KerningUnscaled, &kerning));
        Assert.Equal(0, kerning.Y.Value);
        return kerning.X.Value;
    }

    // Loads a glyph and returns its advance, left bearing, top bearing, width and height in whole pixels.
    private static (long Advance, long Left, long Top, long Width, long Height) LoadedMetrics(FtFaceRec* face, uint glyph)
    {
        Assert.Equal(0, FreeTypeNative.LoadGlyph(face, glyph, LoadNoHinting | LoadNoBitmap));
        FtGlyphMetrics metrics = face->Glyph->Metrics;
        return (Pixels(metrics.HoriAdvance), Pixels(metrics.HoriBearingX), Pixels(metrics.HoriBearingY), Pixels(metrics.Width), Pixels(metrics.Height));
    }

    private static long Pixels(CLong value)
    {
        Assert.Equal(0, value.Value % 64);
        return value.Value / 64;
    }

    private static string? Text(byte* text) => Marshal.PtrToStringUTF8((nint)text);

    // The table directory of the font at a file offset: 12 bytes, the table count among them, then 16 per table.
    private static TableRecord[] ReadDirectory(byte[] file, int offset = 0)
    {
        Assert.Equal(0x0001_0000u, U32(file, offset));
        var tables = new TableRecord[U16(file, offset + 4)];
        for (int i = 0; i < tables.Length; i++)
        {
            int record = offset + 12 + (16 * i);
            string tag = System.Text.Encoding.ASCII.GetString(file, record, 4);
            tables[i] = new TableRecord(tag, U32(file, record + 4), (int)U32(file, record + 8), (int)U32(file, record + 12));
        }

        return tables;
    }

    // Checks the tables of the font at an offset, which are in tag order: each starts at the first multiple of 4 past the
    // one before it (the first past the directory), with zeros between them. Returns where the last one's padding ends.
    private static int AssertTablesAligned(byte[] file, int offset, string[] tags)
    {
        TableRecord[] tables = ReadDirectory(file, offset);
        Assert.Equal(tags, tables.Select(table => table.Tag));
        int expected = offset + 12 + (16 * tables.Length);
        foreach (TableRecord table in tables)
        {
            Assert.Equal(0, table.Offset % 4);
            Assert.Equal((table.Tag, expected), (table.Tag, table.Offset));
            int end = table.Offset + table.Length;
            expected = (end + 3) / 4 * 4;
            Assert.All(file[end..expected], padding => Assert.Equal(0, padding));
        }

        return expected;
    }

    // Checks each table's checksum in the font from an offset to an end, and head's checkSumAdjustment, at its byte 8,
    // over the font's own bytes. The adjustment counts as 0 in both sums.
    private static void AssertChecksums(byte[] file, int offset, int end)
    {
        TableRecord[] tables = ReadDirectory(file, offset);
        int adjustment = tables.Single(table => table.Tag == "head").Offset + 8;
        byte[] zeroed = [.. file];
        zeroed.AsSpan(adjustment, 4).Clear();
        foreach (TableRecord table in tables)
        {
            Assert.Equal((table.Tag, ReferenceChecksum(zeroed, table.Offset, table.Length)), (table.Tag, table.Checksum));
        }

        Assert.Equal(0xB1B0_AFBA - ReferenceChecksum(zeroed, offset, end - offset), U32(file, adjustment));
    }

    // The specification's checksum: the sum of the big-endian 32-bit words, the last one padded with zeros. Added byte by
    // byte, each at its place in its word, so it shares nothing with the builder's way.
    private static uint ReferenceChecksum(byte[] file, int offset, int length)
    {
        uint sum = 0;
        for (int i = 0; i < length; i++)
        {
            sum += (uint)file[offset + i] << (24 - (8 * (i % 4)));
        }

        return sum;
    }

    // The CRC-32 of zlib and PNG, one bit at a time.
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) * 0xEDB8_8320);
            }
        }

        return ~crc;
    }

    private static int U16(byte[] file, int offset) => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(offset));

    private static uint U32(byte[] file, int offset) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(offset));

    private readonly record struct TableRecord(string Tag, uint Checksum, int Offset, int Length);
}
