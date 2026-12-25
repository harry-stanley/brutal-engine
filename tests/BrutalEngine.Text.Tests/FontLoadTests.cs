using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Tests.Fonts;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>
/// Fonts loaded from memory by the real FreeType library: what they report, what is refused, and what a failure leaves
/// (docs/design/text.md, sections 3 and 12).
/// </summary>
public sealed unsafe class FontLoadTests
{
    /// <summary>
    /// Each allocation that loading the second face of a collection makes, counted from 1, and each one that finds its
    /// face index past the end, which opens a second face.
    /// </summary>
    public static TheoryData<int, int> AllocationsOfALoad()
    {
        TheoryData<int, int> rows = [];
        foreach (int faceIndex in (int[])[1, 2])
        {
            TextSystemTests.ScriptedAllocator allocator = new(new HeapAllocator());
            using TextSystem system = Create(allocator);
            int before = allocator.Calls;
            Assert.Equal(faceIndex == 1, system.LoadFont(Collection(), new FontOptions { FaceIndex = faceIndex }).IsSuccess);
            foreach (int call in Enumerable.Range(1, allocator.Calls - before))
            {
                rows.Add(faceIndex, call);
            }
        }

        return rows;
    }

    [Fact]
    public void GeneratedFont_HasItsValues()
    {
        TrackingAllocator allocator = NewAllocator();
        using TextSystem system = Create(allocator);
        byte[] file = Serif().Build();
        long before = allocator.LiveBytes;

        Font font = system.LoadFont(file, default).Value;

        Assert.Equal(("Test Serif", "Bold", "Test Serif Bold"), (font.FamilyName, font.StyleName, font.Name));
        Assert.Equal((true, true, 1024, 3), (font.IsScalable, font.HasKerning, font.UnitsPerEm, font.GlyphCount));
        Assert.True(allocator.LiveBytes >= before + file.Length);

        // FreeType looks a character up in the file's bytes, which are a copy.
        Array.Clear(file);
        Assert.Equal(2u, FreeTypeNative.GetCharIndex(FaceOf(font), new('V')));

        Font named = system.LoadFont(new TestFontBuilder().Build(), new FontOptions { Name = "Menu" }).Value;
        Assert.Equal(("Menu", "Brutal Test", "Regular"), (named.Name, named.FamilyName, named.StyleName));
        Assert.Equal((true, false, 1000, 1), (named.IsScalable, named.HasKerning, named.UnitsPerEm, named.GlyphCount));
    }

    [Fact]
    public void SecondFace_Loads()
    {
        using TextSystem system = Create(NewAllocator());

        Font first = system.LoadFont(Collection(), default).Value;
        Font second = system.LoadFont(Collection(), new FontOptions { FaceIndex = 1 }).Value;

        Assert.Equal(("Brutal Test Regular", 1000), (first.Name, first.UnitsPerEm));
        Assert.Equal(("Test Serif Bold", 1024), (second.Name, second.UnitsPerEm));

        // A first face that can't be opened doesn't keep the second one from loading.
        byte[] broken = Collection();
        broken.AsSpan(20, 4).Clear();
        Assert.True(system.LoadFont(broken, new FontOptions { FaceIndex = 1 }).IsSuccess);
    }

    [Theory]
    [InlineData("Family", "Style", 0, "Family Style")]
    [InlineData("Family", "", 0, "Family")]
    [InlineData("", "Style", 0, "Style")]
    [InlineData("", "", 0, "face 0")]
    [InlineData("", "", 1, "face 1")]
    public void DefaultName_IsMadeOfThePartsThatExist(string family, string style, int faceIndex, string expected)
    {
        using TextSystem system = Create(NewAllocator());
        TestFontBuilder face = new() { FamilyName = family, StyleName = style };

        Font font = system.LoadFont(TestFontBuilder.BuildCollection(face, face), new FontOptions { FaceIndex = faceIndex }).Value;

        Assert.Equal((expected, family, style), (font.Name, font.FamilyName, font.StyleName));
    }

    // Each row has the start of the message behind the font's name, which is "Menu" or the face's index.
    [Theory]
    [InlineData("empty", ErrorKind.InvalidData, "it has 0 bytes, expected 1 to 2000 (TextSystemOptions.MaxFontBytes)")]
    [InlineData("2,001 bytes", ErrorKind.InvalidData, "it has 2001 bytes, expected 1 to 2000 (TextSystemOptions.MaxFontBytes)")]
    [InlineData("2,001 bytes of wOFF", ErrorKind.InvalidData, "it has 2001 bytes, expected")]
    [InlineData("wOFF", ErrorKind.Unsupported, "it is a WOFF file, expected TrueType or OpenType CFF")]
    [InlineData("wOF2", ErrorKind.Unsupported, "it is a WOFF file, expected TrueType or OpenType CFF")]
    [InlineData("wOF", ErrorKind.InvalidData, "FT_New_Memory_Face failed: Invalid_Stream_Operation (0x55)")]
    [InlineData("no font", ErrorKind.InvalidData, "FT_New_Memory_Face failed: Invalid_File_Format (0x03)")]
    [InlineData("cut in glyf", ErrorKind.Unsupported, "FT_New_Memory_Face failed: Unknown_File_Format (0x02)")]
    [InlineData("Type 1 header", ErrorKind.InvalidData, "FT_New_Memory_Face failed: Invalid_File_Format (0x03)")]
    [InlineData("BDF header", ErrorKind.InvalidData, "FT_New_Memory_Face failed: Corrupted_Font_Glyphs (0xBA)")]
    [InlineData("BDF", ErrorKind.Unsupported, "the font format is 'BDF', expected TrueType or OpenType CFF")]
    [InlineData("no Unicode map", ErrorKind.Unsupported, "it has no Unicode character map: FT_Select_Charmap failed: Invalid_CharMap_Handle (0x26)")]
    [InlineData("no glyphs", ErrorKind.InvalidData, "it has 0 glyphs, expected 1 to 65,536")]
    [InlineData("one face", ErrorKind.InvalidData, "there is no face 1, the file's number of faces is 1", 1)]
    [InlineData("two faces", ErrorKind.InvalidData, "there is no face 2, the file's number of faces is 2", 2)]
    [InlineData("two faces", ErrorKind.InvalidData, "there is no face 65535, the file's number of faces is 2", 65_535)]
    [InlineData("BDF", ErrorKind.InvalidData, "there is no face 1, the file's number of faces is 1", 1)]
    [InlineData("two faces, the first broken", ErrorKind.Unsupported, "FT_New_Memory_Face failed: Unknown_File_Format (0x02)", 2)]
    [InlineData("cut in glyf", ErrorKind.Unsupported, "FT_New_Memory_Face failed: Unknown_File_Format (0x02)", 1)]
    public void BadFont_IsRefused(string form, ErrorKind kind, string problem, int faceIndex = 0)
    {
        TrackingAllocator allocator = NewAllocator();
        using TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, MaxFontBytes = 2000 }).Value;
        (int count, long bytes) = (allocator.LiveAllocationCount, allocator.LiveBytes);
        byte[] file = BadFile(form);

        Result<Font> unnamed = system.LoadFont(file, new FontOptions { FaceIndex = faceIndex });
        Result<Font> named = system.LoadFont(file, new FontOptions { FaceIndex = faceIndex, Name = "Menu" });

        Assert.Equal((kind, kind), (unnamed.Error.Kind, named.Error.Kind));
        string face = "face " + faceIndex.ToString(CultureInfo.InvariantCulture);
        Assert.StartsWith($"The font '{face}' was not loaded: {problem}", unnamed.Error.Message, StringComparison.Ordinal);
        Assert.StartsWith($"The font 'Menu' was not loaded: {problem}", named.Error.Message, StringComparison.Ordinal);
        Assert.Equal((count, bytes), (allocator.LiveAllocationCount, allocator.LiveBytes));

        // It does the system no harm: a font of the largest size loads.
        byte[] largest = new byte[2000];
        new TestFontBuilder().Build().CopyTo(largest, 0);
        Assert.True(system.LoadFont(largest, default).IsSuccess);
    }

    [Fact]
    public void BadFont_KeepsFreeTypesCode()
    {
        using TextSystem system = Create(NewAllocator());

        Assert.Equal(0xBA, system.LoadFont(BadFile("BDF header"), default).Error.NativeCode);
        Assert.Equal(0x26, system.LoadFont(BadFile("no Unicode map"), default).Error.NativeCode);
    }

    // FreeType opens a file that ends behind the glyph count, in the table at byte 612, without what it lacks.
    [Fact]
    public void CutFont_LoadsOnceItHasItsGlyphs()
    {
        byte[] file = TestFontBuilderTests.ReferenceFont().Build();
        for (int length = 16; length < file.Length; length += 16)
        {
            TrackingAllocator allocator = NewAllocator();
            using TextSystem system = Create(allocator);
            int count = allocator.LiveAllocationCount;

            Result<Font> cut = system.LoadFont(file.AsSpan(0, length), default);

            Assert.True(cut.IsSuccess == length >= 656, $"{length} bytes: {cut}");
            if (cut.TryGetValue(out Font? font))
            {
                Assert.Equal((5, length < 932 ? "face 0" : "Reference Face Plain"), (font.GlyphCount, font.Name));
            }

            Assert.Equal(cut.IsSuccess, allocator.LiveAllocationCount > count);
            system.Dispose();
            allocator.ThrowIfLeaks();
        }
    }

    // FreeType goes on without some of the memory it is refused and opens the face without its names or its character map.
    [Theory]
    [MemberData(nameof(AllocationsOfALoad))]
    public void FailedAllocation_LeavesNothing(int faceIndex, int failingCall)
    {
        TrackingAllocator tracking = NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking);
        using TextSystem system = Create(allocator);
        int count = tracking.LiveAllocationCount;
        FontOptions options = new() { FaceIndex = faceIndex };

        allocator.FailingCall = allocator.Calls + failingCall;
        Result<Font> refused = system.LoadFont(Collection(), options);
        Assert.Equal(ErrorKind.OutOfMemory, refused.Error.Kind);
        Assert.StartsWith($"The font 'face {faceIndex}' was not loaded: ", refused.Error.Message, StringComparison.Ordinal);
        Assert.Contains("Injected allocation failure.", refused.Error.Message, StringComparison.Ordinal);
        Assert.Equal(count, tracking.LiveAllocationCount);

        // Another exception is the allocator's own, and leaves once everything is released.
        allocator.Failure = typeof(NotSupportedException);
        allocator.FailingCall = allocator.Calls + failingCall;
        NotSupportedException thrown = Assert.Throws<NotSupportedException>(() => system.LoadFont(Collection(), options));
        Assert.Equal("Injected allocation failure.", thrown.Message);
        Assert.Equal(count, tracking.LiveAllocationCount);

        // Neither failure is held against the next load.
        Assert.True(system.LoadFont(Collection(), new FontOptions { FaceIndex = 1 }).IsSuccess);
        system.Dispose();
        tracking.ThrowIfLeaks();
    }

    // FreeType reads the file until the face is closed. The freed blocks are kept, so that a wrong order fails here instead
    // of reading freed memory.
    [Theory]
    [InlineData("no Unicode map", 0)]
    [InlineData("one face", 1)]
    public void RefusedFace_IsClosedBeforeItsFileIsFreed(string form, int faceIndex)
    {
        TextSystemTests.ScriptedAllocator allocator = new(new HeapAllocator()) { KeepFreed = true };
        TextSystem system = Create(allocator);
        int file = allocator.Allocated.Count;

        Assert.True(system.LoadFont(BadFile(form), new FontOptions { FaceIndex = faceIndex }).IsFailure);

        Assert.Equal(allocator.Allocated[file].Address, allocator.Freed[^1]);
        system.Dispose();
        allocator.ReleaseFreed();
    }

    // No generated TrueType file has bitmaps only, so the face is made by hand.
    [Fact]
    public void BitmapFont_HasNoUnits()
    {
        using TextSystem system = Create(new HeapAllocator());
        FtFaceRec face = new() { FaceFlags = new CLong(0x1A), NumGlyphs = new CLong(7), UnitsPerEm = 1000 };

        Font font = new(system, &face, null, default);

        Assert.Equal((false, false, 0, 7, "face 0"), (font.IsScalable, font.HasKerning, font.UnitsPerEm, font.GlyphCount, font.Name));
    }

    // Sound: a ref to a private field of a live object, whose face is open until its system is disposed.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_face")]
    internal static extern ref FtFaceRec* FaceOf(Font font);

    internal static TrackingAllocator NewAllocator() => new(new HeapAllocator(), nameof(FontLoadTests));

    internal static TextSystem Create(INativeAllocator allocator) =>
        TextSystem.Create(new TextSystemOptions { Allocator = allocator }).Value;

    // Its values all differ from the builder's defaults.
    private static TestFontBuilder Serif() => new TestFontBuilder { UnitsPerEm = 1024, FamilyName = "Test Serif", StyleName = "Bold" }
        .AddGlyph('A', TestFontOutline.Box(50, 0, 550, 710), 610)
        .AddGlyph('V', TestFontOutline.Triangle(10, 0, 610, 700), 620)
        .WithKerning('A', 'V', -80);

    private static byte[] Collection() => TestFontBuilder.BuildCollection(new TestFontBuilder(), Serif());

    private static byte[] BadFile(string form)
    {
        byte[] file = form switch
        {
            "empty" => [],
            "2,001 bytes" or "2,001 bytes of wOFF" => new byte[2001],
            "wOFF" or "wOF2" or "wOF" => [.. form.Select(c => (byte)c)],
            "no font" => new byte[200],
            "cut in glyf" => new TestFontBuilder().BuildTruncated(320),
            "Type 1 header" => TestFontBuilder.Type1Header(),
            "BDF header" => TestFontBuilder.BdfWithoutGlyphs(),
            "BDF" => TestFontBuilder.Bdf(),
            "no Unicode map" => new TestFontBuilder().BuildWithoutUnicodeCmap(),
            "no glyphs" => TestFontBuilderTests.ReferenceFont().BuildTruncated(640),
            "one face" => new TestFontBuilder().Build(),
            "two faces" or "two faces, the first broken" => Collection(),
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, "Not a bad file."),
        };
        if (form.EndsWith("of wOFF", StringComparison.Ordinal))
        {
            "wOFF"u8.CopyTo(file);
        }

        if (form.EndsWith("broken", StringComparison.Ordinal))
        {
            file.AsSpan(20, 4).Clear();
        }

        return file;
    }
}
