using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;

namespace BrutalEngine.Text.Tests.Fonts;

/// <summary>
/// Writes small TrueType fonts for the tests, so they need no font files. A font has the glyphs added to it after
/// <c>.notdef</c>, a box, as glyph 0.
/// </summary>
/// <remarks>
/// <para>
/// The tables are the ones the OpenType specification requires of a TrueType font (<c>OS/2</c>, <c>cmap</c>,
/// <c>glyf</c>, <c>head</c>, <c>hhea</c>, <c>hmtx</c>, <c>loca</c>, <c>maxp</c>, <c>name</c> and <c>post</c>) and
/// <c>kern</c> for a font with kerning pairs, in tag order and with its checksums. The glyphs have no instructions.
/// </para>
/// <para>
/// The same calls give the same bytes on every run and OS: nothing reads a clock, a culture or a random number. A value
/// that doesn't fit its field throws <see cref="OverflowException"/> when the font is built, except a
/// <see cref="UnitsPerEm"/> that leaves <c>.notdef</c>'s box no width or height, such as 0 or a negative one: that throws
/// <see cref="ArgumentOutOfRangeException"/>.
/// </para>
/// </remarks>
internal sealed class TestFontBuilder
{
    private const uint ChecksumMagic = 0xB1B0_AFBA;
    private const int ChecksumAdjustmentOffset = 8;

    // The last segment of a format 4 character map ends at U+FFFF, so that character can't have a glyph.
    private const char CmapEnd = '\uFFFF';

    private readonly List<Glyph> _glyphs = [];
    private readonly SortedDictionary<(int Left, int Right), int> _kerning = [];

    /// <summary>Gets the font units per em. FreeType opens fonts with 16 to 16,384.</summary>
    /// <remarks>The range isn't checked: FreeType refuses a font that is built with a value outside it.</remarks>
    public int UnitsPerEm { get; init; } = 1000;

    /// <summary>Gets the ascender, in font units above the baseline.</summary>
    public int Ascender { get; init; } = 800;

    /// <summary>Gets the descender, in font units: negative below the baseline.</summary>
    public int Descender { get; init; } = -200;

    /// <summary>Gets the family name.</summary>
    public string FamilyName { get; init; } = "Brutal Test";

    /// <summary>Gets the style name. It is only a name: the font's style flags always say regular.</summary>
    public string StyleName { get; init; } = "Regular";

    private Glyph NotDef =>
        new('\0', TestFontOutline.Box(UnitsPerEm / 10, 0, UnitsPerEm * 4 / 10, UnitsPerEm * 7 / 10), UnitsPerEm / 2);

    /// <summary>Adds a glyph, with the next free index, and maps a character to it.</summary>
    /// <param name="character">The character; each one once, and not U+FFFF.</param>
    /// <param name="outline">The glyph's shape, in font units.</param>
    /// <param name="advance">The advance width, in font units.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException"><paramref name="character"/> has a glyph already or is U+FFFF.</exception>
    public TestFontBuilder AddGlyph(char character, TestFontOutline outline, int advance)
    {
        if (character == CmapEnd || _glyphs.Exists(glyph => glyph.Character == character))
        {
            throw new ArgumentException($"U+{(int)character:X4} has a glyph already or can't have one.", nameof(character));
        }

        _glyphs.Add(new Glyph(character, outline, advance));
        return this;
    }

    /// <summary>Returns the index of a character's glyph: 1 for the first one added.</summary>
    /// <exception cref="ArgumentException"><paramref name="character"/> has no glyph.</exception>
    public int GlyphIndex(char character)
    {
        int index = _glyphs.FindIndex(glyph => glyph.Character == character);
        return index >= 0 ? index + 1 : throw new ArgumentException($"U+{(int)character:X4} has no glyph.", nameof(character));
    }

    /// <summary>Adds a pair to the font's <c>kern</c> table, which a font without pairs doesn't have.</summary>
    /// <param name="left">The pair's first character, which has a glyph already.</param>
    /// <param name="right">The pair's second character, which has a glyph already.</param>
    /// <param name="value">What to add to the advance between them, in font units: negative moves them closer.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">A character has no glyph, or the pair was added before.</exception>
    public TestFontBuilder WithKerning(char left, char right, int value)
    {
        _kerning.Add((GlyphIndex(left), GlyphIndex(right)), value);
        return this;
    }

    /// <summary>Writes a TrueType collection file: a version 1.0 header, then each face's font whole.</summary>
    /// <param name="faces">The faces, in the order of their indices; at least one.</param>
    /// <exception cref="ArgumentException"><paramref name="faces"/> is empty.</exception>
    /// <remarks>
    /// The faces share no tables. The specification tells readers to ignore <c>checkSumAdjustment</c> in a collection;
    /// here it is the one of the face's own bytes.
    /// </remarks>
    public static byte[] BuildCollection(params TestFontBuilder[] faces)
    {
        if (faces.Length == 0)
        {
            throw new ArgumentException("A collection holds at least one face.", nameof(faces));
        }

        Writer header = new();
        Writer fonts = new();
        header.Ascii("ttcf").U32(0x0001_0000).U32((uint)faces.Length);
        int fontsOffset = 12 + (4 * faces.Length);
        foreach (TestFontBuilder face in faces)
        {
            int offset = fontsOffset + fonts.Length;
            header.U32((uint)offset);
            fonts.Bytes(face.Build(offset, unicodeCmap: true));
        }

        return header.Bytes(fonts.ToArray()).ToArray();
    }

    /// <summary>
    /// Writes a Type 1 font in its binary (PFB) form that holds only its first line: a text segment (its marker, its
    /// length and the line that names the format) and the end marker.
    /// </summary>
    /// <remarks>
    /// FreeType's Type 1 driver recognises it and refuses it, because it has no private part. Without the end marker the
    /// status would be the one of any short file.
    /// </remarks>
    public static byte[] Type1Header()
    {
        ReadOnlySpan<byte> text = "%!PS-AdobeFont-1.0: BrutalTest 001.000\n"u8;
        return [0x80, 0x01, (byte)text.Length, 0, 0, 0, .. text, 0x80, 0x03];
    }

    /// <summary>
    /// Writes a bitmap font in the BDF text format that ends before the one glyph it announces. A complete BDF file isn't
    /// malformed: the pinned FreeType has a BDF driver, which opens it.
    /// </summary>
    public static byte[] BdfWithoutGlyphs() =>
    [
        .. "STARTFONT 2.1\nFONT BrutalTest\nSIZE 8 75 75\nFONTBOUNDINGBOX 8 8 0 0\n"u8,
        .. "STARTPROPERTIES 2\nFONT_ASCENT 8\nFONT_DESCENT 0\nENDPROPERTIES\nCHARS 1\n"u8,
    ];

    /// <summary>
    /// Writes a complete bitmap font in the BDF text format, with one glyph of 8 x 8 pixels: a font that FreeType opens and
    /// that is neither TrueType nor CFF.
    /// </summary>
    public static byte[] Bdf() =>
    [
        .. BdfWithoutGlyphs(),
        .. "STARTCHAR A\nENCODING 65\nSWIDTH 500 0\nDWIDTH 8 0\nBBX 8 8 0 0\nBITMAP\n"u8,
        .. "FF\n81\n81\n81\n81\n81\n81\nFF\nENDCHAR\nENDFONT\n"u8,
    ];

    /// <summary>Writes a Mac resource file, as a <c>.dfont</c> is, with a font file as its <c>sfnt</c> resource.</summary>
    /// <param name="dataOffset">Where the resource starts, at least 16. The file starts with this number.</param>
    /// <param name="font">The font file.</param>
    public static byte[] MacResource(int dataOffset, byte[] font)
    {
        // The header, the resource behind its length, and the map: 24 bytes, the places of its two lists, and the lists.
        int length = 4 + font.Length;
        return new Writer().U32((uint)dataOffset).U32((uint)(dataOffset + length)).U32((uint)length).U32(50).Zeros(dataOffset - 16)
            .U32((uint)font.Length).Bytes(font)
            .Zeros(24).U16(28).U16(50).U16(0).Ascii("sfnt").U16(0).U16(10).U16(128).U16(0xFFFF).Zeros(8).ToArray();
    }

    /// <summary>Writes a font file as a WOFF file with one more table, of zeros, which are packed.</summary>
    /// <param name="font">The font file.</param>
    /// <param name="zeros">The size of that table: a multiple of 4.</param>
    public static byte[] Woff(byte[] font, int zeros)
    {
        using MemoryStream packed = new();
        using (ZLibStream zip = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(new byte[zeros]);
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        int start = 44 + (20 * (count + 1));
        Writer directory = new();
        Writer tables = new();
        foreach (byte[] entry in font.Skip(12).Take(16 * count).Chunk(16))
        {
            (int offset, int length) = (BinaryPrimitives.ReadInt32BigEndian(entry.AsSpan(8)), BinaryPrimitives.ReadInt32BigEndian(entry.AsSpan(12)));
            directory.Bytes(entry[..4]).U32((uint)(start + tables.Length)).U32((uint)length).U32((uint)length).U32(0);
            tables.Bytes(font[offset..(offset + length)]).Align();
        }

        directory.Ascii("zzzz").U32((uint)(start + tables.Length)).U32((uint)packed.Length).U32((uint)zeros).U32(0);
        tables.Bytes(packed.ToArray()).Align();
        return new Writer().Ascii("wOFF").U32(0x0001_0000).U32((uint)(start + tables.Length)).U16(count + 1).U16(0)
            .U32((uint)(font.Length + 16 + zeros)).U16(1).U16(0).Zeros(20).Bytes(directory.ToArray()).Bytes(tables.ToArray()).ToArray();
    }

    /// <summary>Writes the font file.</summary>
    public byte[] Build() => Build(fileOffset: 0, unicodeCmap: true);

    /// <summary>Writes the first <paramref name="length"/> bytes of the font file.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The font is shorter, or the length is negative.</exception>
    /// <remarks>
    /// FreeType 2.14.3 refuses a font that ends before <c>maxp</c> starts. It opens one that ends where that table starts
    /// or inside it, without glyphs, or after it.
    /// </remarks>
    public byte[] BuildTruncated(int length) => Build()[..length];

    /// <summary>
    /// Writes the font with a symbol character map (Windows, encoding 0) instead of the Unicode one, with each character
    /// at U+F000 plus its code, as symbol fonts have them.
    /// </summary>
    /// <exception cref="InvalidOperationException">A character is above U+00FF, the last one such a map has.</exception>
    public byte[] BuildWithoutUnicodeCmap() => _glyphs.Exists(glyph => glyph.Character > 0xFF)
        ? throw new InvalidOperationException("A symbol font's characters end at U+00FF.")
        : Build(fileOffset: 0, unicodeCmap: false);

    // Writes the font for a place in a file, because a table directory holds offsets from the start of the file.
    private byte[] Build(int fileOffset, bool unicodeCmap)
    {
        Glyph[] glyphs = [NotDef, .. _glyphs];
        (byte[] glyf, byte[] loca) = WriteOutlines(glyphs);

        // Ordinal order is the tag order the table directory needs.
        SortedDictionary<string, byte[]> tables = new(StringComparer.Ordinal)
        {
            ["OS/2"] = WriteOs2(glyphs),
            ["cmap"] = WriteCmap(unicodeCmap),
            ["glyf"] = glyf,
            ["head"] = WriteHead(glyphs),
            ["hhea"] = WriteHhea(glyphs),
            ["hmtx"] = WriteHmtx(glyphs),
            ["loca"] = loca,
            ["maxp"] = WriteMaxp(glyphs),
            ["name"] = WriteName(),
            ["post"] = WritePost(),
        };
        if (_kerning.Count > 0)
        {
            tables.Add("kern", WriteKern());
        }

        return WriteFont(tables, fileOffset);
    }

    private static byte[] WriteFont(SortedDictionary<string, byte[]> tables, int fileOffset)
    {
        Writer font = new();
        font.U32(0x0001_0000).U16(tables.Count).SearchFields(tables.Count, 16);
        int offset = 12 + (16 * tables.Count);
        int adjustment = 0;
        foreach ((string tag, byte[] data) in tables)
        {
            adjustment = tag == "head" ? offset + ChecksumAdjustmentOffset : adjustment;
            font.Ascii(tag).U32(Checksum(data)).U32((uint)(fileOffset + offset)).U32((uint)data.Length);
            offset += (data.Length + 3) / 4 * 4;
        }

        foreach (byte[] data in tables.Values)
        {
            font.Bytes(data).Align();
        }

        // The adjustment makes the whole font sum to the magic number; it was 0 in every sum so far.
        byte[] bytes = font.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(adjustment), ChecksumMagic - Checksum(bytes));
        return bytes;
    }

    // The sum of the big-endian 32-bit words, with zeros after a last partial one.
    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        while (data.Length >= 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data);
            data = data[4..];
        }

        Span<byte> last = stackalloc byte[4];
        last.Clear();
        data.CopyTo(last);
        return sum + BinaryPrimitives.ReadUInt32BigEndian(last);
    }

    // glyf holds one simple glyph per outline, padded to 4 bytes; loca holds where each one starts and the last one
    // ends. An empty outline takes no bytes.
    private static (byte[] Glyf, byte[] Loca) WriteOutlines(Glyph[] glyphs)
    {
        Writer glyf = new();
        Writer loca = new();
        foreach (Glyph glyph in glyphs)
        {
            loca.U32((uint)glyf.Length);
            if (glyph.IsDrawn)
            {
                WriteOutline(glyf, glyph.Outline);
            }
        }

        loca.U32((uint)glyf.Length);
        return (glyf.ToArray(), loca.ToArray());
    }

    private static void WriteOutline(Writer glyf, TestFontOutline outline)
    {
        // One contour, its bounds, its last point's index and no instructions.
        glyf.I16(1).I16(outline.XMin).I16(outline.YMin).I16(outline.XMax).I16(outline.YMax);
        glyf.U16(outline.Points.Count - 1).U16(0);

        // Each point is on the curve (flag bit 0), with its coordinates as 16-bit steps from the point before it.
        glyf.Each(outline.Points, (writer, _) => writer.U8(1));
        int previous = 0;
        foreach ((int x, int _) in outline.Points)
        {
            glyf.I16(x - previous);
            previous = x;
        }

        previous = 0;
        foreach ((int _, int y) in outline.Points)
        {
            glyf.I16(y - previous);
            previous = y;
        }

        glyf.Align();
    }

    // Version 0 with one subtable: format 4 for Windows (platform 3), encoding 1 (Unicode BMP) or 0 (symbol).
    private byte[] WriteCmap(bool unicode)
    {
        // One segment per character, in character order, then the end marker, which maps U+FFFF to glyph 0.
        int firstCode = unicode ? 0 : 0xF000;
        (int Code, int Glyph)[] segments =
        [
            .. _glyphs.Select(glyph => (firstCode + glyph.Character, GlyphIndex(glyph.Character))).Order(),
            (CmapEnd, 0),
        ];
        Writer cmap = new();
        cmap.U16(0).U16(1).U16(3).U16(unicode ? 1 : 0).U32(12);
        cmap.U16(4).U16(16 + (8 * segments.Length)).U16(0).U16(2 * segments.Length).SearchFields(segments.Length, 2);

        // The segments' last characters, a reserved 0, their first characters, what to add to a character to get its
        // glyph (modulo 65,536), and 0 for each: no glyph array.
        cmap.Each(segments, (writer, segment) => writer.U16(segment.Code)).U16(0);
        cmap.Each(segments, (writer, segment) => writer.U16(segment.Code));
        cmap.Each(segments, (writer, segment) => writer.U16((segment.Glyph - segment.Code) & 0xFFFF));
        return cmap.Zeros(2 * segments.Length).ToArray();
    }

    // Version 1.0. checkSumAdjustment is 0 until the file is complete, and both dates are 0 (1904-01-01).
    private byte[] WriteHead(Glyph[] glyphs)
    {
        TestFontOutline[] drawn = [.. glyphs.Where(glyph => glyph.IsDrawn).Select(glyph => glyph.Outline)];
        Writer head = new();
        head.U32(0x0001_0000).U32(0x0001_0000).U32(0).U32(0x5F0F_3CF5);

        // Flags: the baseline is at y = 0 and each left side bearing at the glyph's left edge.
        head.U16(0b11).U16(UnitsPerEm).Zeros(16);
        head.I16(drawn.Min(outline => outline.XMin)).I16(drawn.Min(outline => outline.YMin));
        head.I16(drawn.Max(outline => outline.XMax)).I16(drawn.Max(outline => outline.YMax));

        // Regular style, readable from 8 pixels, left to right, and 32-bit offsets in loca.
        return head.U16(0).U16(8).I16(2).I16(1).I16(0).ToArray();
    }

    // Version 1.0: no line gap, an upright caret, and an advance and a bearing in hmtx for every glyph.
    private byte[] WriteHhea(Glyph[] glyphs)
    {
        Glyph[] drawn = [.. glyphs.Where(glyph => glyph.IsDrawn)];
        Writer hhea = new();
        hhea.U32(0x0001_0000).I16(Ascender).I16(Descender).I16(0).U16(glyphs.Max(glyph => glyph.Advance));
        hhea.I16(drawn.Min(glyph => glyph.Outline.XMin)).I16(drawn.Min(glyph => glyph.Advance - glyph.Outline.XMax));
        hhea.I16(drawn.Max(glyph => glyph.Outline.XMax));
        return hhea.I16(1).I16(0).Zeros(12).U16(glyphs.Length).ToArray();
    }

    private static byte[] WriteHmtx(Glyph[] glyphs) =>
        new Writer().Each(glyphs, (writer, glyph) => writer.U16(glyph.Advance).I16(glyph.Outline.XMin)).ToArray();

    // Version 0 with one subtable of format 0 for horizontal text: the pairs and their values, by left glyph then right.
    private byte[] WriteKern()
    {
        Writer kern = new();
        kern.U16(0).U16(1).U16(0).U16(14 + (6 * _kerning.Count)).U16(1).U16(_kerning.Count).SearchFields(_kerning.Count, 6);
        return kern.Each(_kerning, (writer, pair) => writer.U16(pair.Key.Left).U16(pair.Key.Right).I16(pair.Value)).ToArray();
    }

    // Version 1.0: at most one contour per glyph, no composite glyphs and no instructions (2 zones, the usual value).
    private static byte[] WriteMaxp(Glyph[] glyphs) =>
        new Writer().U32(0x0001_0000).U16(glyphs.Length).U16(glyphs.Max(glyph => glyph.Outline.Points.Count)).U16(1)
            .Zeros(4).U16(2).Zeros(16).ToArray();

    // Version 0: the names in US English for Windows (platform 3, encoding 1, language 0x0409), in UTF-16.
    private byte[] WriteName()
    {
        // Name ids 1 to 6: family, style, unique id, full name, version and PostScript name.
        string fullName = $"{FamilyName} {StyleName}";
        string[] names = [FamilyName, StyleName, $"{fullName} (test font)", fullName, "Version 1.000", fullName.Replace(' ', '-')];
        Writer name = new();
        Writer text = new();
        name.U16(0).U16(names.Length).U16(6 + (12 * names.Length));
        for (int i = 0; i < names.Length; i++)
        {
            byte[] value = System.Text.Encoding.BigEndianUnicode.GetBytes(names[i]);
            name.U16(3).U16(1).U16(0x0409).U16(i + 1).U16(value.Length).U16(text.Length);
            text.Bytes(value);
        }

        return name.Bytes(text.ToArray()).ToArray();
    }

    // Version 4. The subscript, superscript and strikeout metrics, the PANOSE class, the Unicode and code page ranges
    // and the x and capital heights stay 0.
    private byte[] WriteOs2(Glyph[] glyphs)
    {
        // The mean advance of the glyphs that have one (.notdef always does), weight 400 (normal), width class 5 (normal),
        // and no embedding restriction.
        Writer os2 = new();
        int meanAdvance = (int)glyphs.Where(glyph => glyph.Advance != 0).Average(glyph => glyph.Advance);
        os2.U16(4).I16(meanAdvance).U16(400).U16(5).U16(0).Zeros(48).Ascii("TEST");

        // The style flags (bit 6: regular), the first and last character, and the line metrics.
        int[] characters = [.. _glyphs.Select(glyph => (int)glyph.Character).DefaultIfEmpty()];
        os2.U16(1 << 6).U16(characters.Min()).U16(characters.Max()).I16(Ascender).I16(Descender).I16(0);
        os2.U16(Math.Max(Ascender, 0)).U16(Math.Max(-Descender, 0));

        // .notdef for a missing character, breaks at spaces, and kerning looks at 2 glyphs.
        return os2.Zeros(12).U16(0).U16(' ').U16(2).ToArray();
    }

    // Version 3.0: no glyph names. From names, FreeType would make a Unicode character map for a font without one.
    private byte[] WritePost() =>
        new Writer().U32(0x0003_0000).U32(0).I16(-UnitsPerEm / 10).I16(UnitsPerEm / 20).Zeros(20).ToArray();

    private readonly record struct Glyph(char Character, TestFontOutline Outline, int Advance)
    {
        public bool IsDrawn => Outline.Points.Count > 0;
    }

    // Collects big-endian fields. A value outside its field's range throws OverflowException.
    private sealed class Writer
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public Writer U8(byte value)
        {
            _bytes.Add(value);
            return this;
        }

        public Writer U16(int value)
        {
            ushort field = checked((ushort)value);
            return U8((byte)(field >> 8)).U8((byte)field);
        }

        public Writer I16(int value) => U16((ushort)checked((short)value));

        public Writer U32(uint value) => U16((int)(value >> 16)).U16((int)(value & 0xFFFF));

        public Writer Zeros(int count) => Bytes(new byte[count]);

        // Zeros up to the next multiple of 4 bytes.
        public Writer Align() => Zeros(-Length & 3);

        public Writer Ascii(string text) => Bytes(System.Text.Encoding.ASCII.GetBytes(text));

        public Writer Bytes(byte[] bytes)
        {
            _bytes.AddRange(bytes);
            return this;
        }

        public Writer Each<T>(IEnumerable<T> items, Action<Writer, T> write)
        {
            foreach (T item in items)
            {
                write(this, item);
            }

            return this;
        }

        // The binary-search fields before a sorted list: the bytes taken by the largest power of 2 of its items, that
        // power's exponent, and the bytes of the remaining items.
        public Writer SearchFields(int count, int itemSize)
        {
            int exponent = BitOperations.Log2((uint)count);
            int range = itemSize << exponent;
            return U16(range).U16(exponent).U16((itemSize * count) - range);
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
