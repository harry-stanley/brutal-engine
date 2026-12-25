using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Tests.Fonts;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>A font's end with its system (docs/design/text.md, sections 3 and 10).</summary>
public sealed unsafe class FontTests
{
    // The line-break table is the first block that a system allocates.
    private const int TableBlock = 0;

    // Every property, by the name its exceptions give.
    private static readonly Dictionary<string, Action<Font>> _properties = new()
    {
        ["Font.FamilyName"] = font => _ = font.FamilyName,
        ["Font.StyleName"] = font => _ = font.StyleName,
        ["Font.Name"] = font => _ = font.Name,
        ["Font.IsScalable"] = font => _ = font.IsScalable,
        ["Font.HasKerning"] = font => _ = font.HasKerning,
        ["Font.UnitsPerEm"] = font => _ = font.UnitsPerEm,
        ["Font.GlyphCount"] = font => _ = font.GlyphCount,
    };

    // The freed blocks are kept until the end, so that a file freed before its face is closed fails the row.
    [Fact]
    public void SystemDispose_TakesTheFonts()
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking) { KeepFreed = true };
        TextSystem system = FontLoadTests.Create(allocator);
        int firstFile = allocator.Allocated.Count;
        Font first = Load(system, "First");
        int secondFile = allocator.Allocated.Count;
        Font second = Load(system, "Second");
        int freed = allocator.Freed.Count;

        system.Dispose();
        system.Dispose();

        // Newest first, and each file behind what FreeType had for its face; then the line-break table.
        nint[] ends = [allocator.Allocated[secondFile].Address, allocator.Allocated[firstFile].Address, allocator.Allocated[TableBlock].Address];
        Assert.Equal(ends, allocator.Freed.Where(ends.Contains));
        Assert.True(allocator.Freed.IndexOf(ends[0]) > freed + 5);
        Assert.Equal(allocator.Freed.IndexOf(ends[1]) + 1, allocator.Freed.IndexOf(ends[2]));
        Assert.All([first, second], font => Assert.All(_properties.Values, read => Assert.Equal(
            typeof(Font).FullName, Assert.Throws<ObjectDisposedException>(() => read(font)).ObjectName)));
        allocator.ReleaseFreed();
        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void SystemDispose_FreeTypeAndTheAllocatorFail_LogsBothAndFreesTheRest()
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking);
        TextSystemTests.RecordingSink sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;
        allocator.RefusedBlock = allocator.Allocated.Count;
        Font font = Load(system, "Menu\n");

        // FT_Done_Face fails only for a null face: close the real one here and leave the font with null.
        Assert.Equal(0, FreeTypeNative.DoneFace(FontLoadTests.FaceOf(font)));
        FontLoadTests.FaceOf(font) = null;
        system.Dispose();

        Assert.Equal(
        [
            (LogLevel.Error, "Text", "The font 'Menu\\u000A' was not closed: FT_Done_Face failed: Invalid_Face_Handle (0x23)"),
            (LogLevel.Error, "Text", "The text system's allocator refused to free memory: Injected free failure 1."),
        ], sink.Entries);
        Assert.Equal(allocator.Allocated[allocator.RefusedBlock].Address, Assert.Single(tracking.GetLiveAllocations()).Address);
    }

    private static Font Load(TextSystem system, string name) =>
        system.LoadFont(new TestFontBuilder().Build(), new FontOptions { Name = name }).Value;
}
