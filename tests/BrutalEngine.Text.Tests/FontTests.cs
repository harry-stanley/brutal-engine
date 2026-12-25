using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using BrutalEngine.Text.Tests.Fonts;
using Xunit;

namespace BrutalEngine.Text.Tests;

/// <summary>
/// A font's life after its load: its ids, its thread, and its end, by itself or with its system (docs/design/text.md,
/// sections 3 and 10).
/// </summary>
public sealed unsafe class FontTests
{
    // The line-break table is the first block that a system allocates.
    private const int TableBlock = 0;

    // Every property but IsDisposed, by the name its exceptions give.
    private static readonly Dictionary<string, Action<Font>> _properties = new()
    {
        ["Font.Id"] = font => _ = font.Id,
        ["Font.FamilyName"] = font => _ = font.FamilyName,
        ["Font.StyleName"] = font => _ = font.StyleName,
        ["Font.Name"] = font => _ = font.Name,
        ["Font.IsScalable"] = font => _ = font.IsScalable,
        ["Font.HasKerning"] = font => _ = font.HasKerning,
        ["Font.UnitsPerEm"] = font => _ = font.UnitsPerEm,
        ["Font.GlyphCount"] = font => _ = font.GlyphCount,
    };

    // The freed blocks are kept until the end, so that a file freed before its face is closed fails the row.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Dispose(int index)
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking) { KeepFreed = true };
        TextSystem system = FontLoadTests.Create(allocator);
        (Font[] fonts, nint[] files) = LoadThree(system, allocator);
        int freed = allocator.Freed.Count;

        fonts[index].Dispose();
        int freedByDispose = allocator.Freed.Count - freed;
        fonts[index].Dispose();

        Assert.True(freedByDispose > 5);
        Assert.Equal(freed + freedByDispose, allocator.Freed.Count);
        Assert.Equal(files[index], allocator.Freed[^1]);
        Assert.True(fonts[index].IsDisposed);
        Assert.All(_properties.Values, read => Assert.Equal(
            typeof(Font).FullName, Assert.Throws<ObjectDisposedException>(() => read(fonts[index])).ObjectName));

        // The others go on, and the id isn't used again.
        Assert.All(fonts.Where((_, i) => i != index), font => Assert.Equal((false, 1), (font.IsDisposed, font.GlyphCount)));
        Assert.Equal(new FontId(4), Load(system, "Fourth").Id);
        system.Dispose();
        allocator.ReleaseFreed();
        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(OutOfMemoryException))]
    public void SystemDispose_TakesTheFonts(Type? sinkFailure)
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking) { KeepFreed = true };
        TextSystemTests.RecordingSink sink = new() { OnWrite = count => Throw(sinkFailure, count) };
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;
        (Font[] fonts, nint[] files) = LoadThree(system, allocator);
        fonts[1].Dispose();

        Exception? thrown = Record.Exception(system.Dispose);
        system.Dispose();

        // A logger lets nothing but OutOfMemoryException out of a sink. The first warning's comes out of Dispose.
        Assert.Equal(sinkFailure == typeof(OutOfMemoryException) ? "Injected sink failure 1." : null, thrown?.Message);
        Assert.Equal(
        [
            (LogLevel.Warning, "Text", "The font 'Third\\u000A' (id 3) was still loaded when its text system was disposed. Dispose it first."),
            (LogLevel.Warning, "Text", "The font 'First' (id 1) was still loaded when its text system was disposed. Dispose it first."),
        ], sink.Entries);

        // Newest first, then the line-break table, and the memory record last, behind the library.
        nint[] ends = [files[2], files[0], allocator.Allocated[TableBlock].Address, allocator.Allocated[TableBlock + 1].Address];
        Assert.Equal(ends, allocator.Freed.Where(ends.Contains));
        Assert.Equal(ends[3], allocator.Freed[^1]);
        Assert.All(fonts, font => Assert.True(font.IsDisposed));
        fonts[0].Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => fonts[2].Name);
        allocator.ReleaseFreed();
        tracking.ThrowIfLeaks();
    }

    // The fonts' warnings and the error about the refused free reach the sink, which throws each time. Without fonts, the
    // error is the only line.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SystemDispose_ThrowsTheFirstOfSeveralExceptions(bool hasFonts)
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        TextSystemTests.ScriptedAllocator allocator = new(tracking) { RefusedBlock = TableBlock };
        TextSystemTests.RecordingSink sink = new() { OnWrite = count => Throw(typeof(OutOfMemoryException), count) };
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;
        if (hasFonts)
        {
            _ = LoadThree(system, allocator);
        }

        Assert.Equal("Injected sink failure 1.", Assert.Throws<OutOfMemoryException>(system.Dispose).Message);

        LogLevel[] warnings = hasFonts ? [LogLevel.Warning, LogLevel.Warning, LogLevel.Warning] : [];
        Assert.Equal([.. warnings, LogLevel.Error], sink.Entries.Select(entry => entry.Level));
        Assert.Equal(allocator.Allocated[TableBlock].Address, Assert.Single(tracking.GetLiveAllocations()).Address);
    }

    // The sink disposes the first font while the system disposes the third: each one is closed once.
    [Fact]
    public void SystemDispose_ALogSinkDisposesAnotherFont()
    {
        TrackingAllocator tracking = FontLoadTests.NewAllocator();
        Font[] fonts = [];
        TextSystemTests.RecordingSink sink = new() { OnWrite = _ => fonts[0].Dispose() };
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = tracking, Logger = logger }).Value;
        fonts = [Load(system, "First"), Load(system, "Second"), Load(system, "Third")];

        system.Dispose();

        Assert.Equal(["'Third'", "'Second'"], sink.Entries.Select(entry => entry.Message.Split(' ')[2]));
        Assert.Equal(0, logger.SinkFailureCount);
        tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_FreeTypeFailsToClose_LogsItAndFreesTheFile(bool sinkThrows)
    {
        TextSystemTests.ScriptedAllocator allocator = new(new HeapAllocator());
        TextSystemTests.RecordingSink sink = new() { OnWrite = count => Throw(sinkThrows ? typeof(OutOfMemoryException) : null, count) };
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;
        int fileBlock = allocator.Allocated.Count;
        Font font = Load(system, "Menu\n");

        // FT_Done_Face fails only for a null face: close the real one here and leave the font with null.
        Assert.Equal(0, FreeTypeNative.DoneFace(FontLoadTests.FaceOf(font)));
        FontLoadTests.FaceOf(font) = null;
        Assert.Equal(sinkThrows, Record.Exception(font.Dispose) is OutOfMemoryException);

        Assert.Equal(
            (LogLevel.Error, "Text", "The font 'Menu\\u000A' was not closed: FT_Done_Face failed: Invalid_Face_Handle (0x23)"),
            Assert.Single(sink.Entries));
        Assert.Equal(allocator.Allocated[fileBlock].Address, allocator.Freed[^1]);
        Assert.True(font.IsDisposed);
        font.Dispose();
        _ = Assert.Single(sink.Entries);
    }

    [Fact]
    public void Dispose_AllocatorRefusesTheFile_TheSystemLogsIt()
    {
        TextSystemTests.ScriptedAllocator allocator = new(new HeapAllocator());
        TextSystemTests.RecordingSink sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        TextSystem system = TextSystem.Create(new TextSystemOptions { Allocator = allocator, Logger = logger }).Value;
        allocator.RefusedBlock = allocator.Allocated.Count;
        Font font = Load(system, "Menu");

        font.Dispose();
        Assert.Empty(sink.Entries);
        system.Dispose();

        (LogLevel level, _, string message) = Assert.Single(sink.Entries);
        Assert.Equal(LogLevel.Error, level);
        Assert.Contains("refused to free memory: Injected free failure 1.", message, StringComparison.Ordinal);
        allocator.RefusedBlock = -1;
        allocator.Free((void*)allocator.Allocated.Single(block => !allocator.Freed.Contains(block.Address)).Address);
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
            (LogLevel.Warning, "Text", "The font 'Menu\\u000A' (id 1) was still loaded when its text system was disposed. Dispose it first."),
            (LogLevel.Error, "Text", "The text system's allocator refused to free memory: Injected free failure 1."),
        ], sink.Entries);
        Assert.Equal(allocator.Allocated[allocator.RefusedBlock].Address, Assert.Single(tracking.GetLiveAllocations()).Address);
    }

    [Fact]
    public void Ids_CountTheLoadsThatSucceed()
    {
        TextSystemTests.ScriptedAllocator allocator = new(new HeapAllocator());
        using TextSystem system = FontLoadTests.Create(allocator);

        Font first = Load(system, "First");
        Assert.True(system.LoadFont([], default).IsFailure);
        Assert.True(system.LoadFont(TestFontBuilder.Bdf(), default).IsFailure);
        allocator.FailingCall = allocator.Calls + 5;
        Assert.True(system.LoadFont(new TestFontBuilder().Build(), default).IsFailure);
        first.Dispose();

        Assert.Equal(new FontId(2), Load(system, "Second").Id);
        using TextSystem other = FontLoadTests.Create(new HeapAllocator());
        Assert.Equal(new FontId(1), Load(other, "First").Id);
    }

    [Fact]
    public void LastId_IsGivenOutOnce()
    {
        TrackingAllocator allocator = FontLoadTests.NewAllocator();
        using TextSystem system = FontLoadTests.Create(allocator);
        LastFontIdOf(system) = uint.MaxValue - 1;

        Assert.Equal(uint.MaxValue, Load(system, "Last").Id.Value);
        long allocations = allocator.TotalAllocationCount;

        // The options come before it, and the bytes after it.
        _ = Assert.Throws<ArgumentException>("options", () => system.LoadFont([], new FontOptions { Name = string.Empty }));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => system.LoadFont([], default));
        Assert.Contains("already loaded 4,294,967,295 fonts", error.Message, StringComparison.Ordinal);
        Assert.Equal(allocations, allocator.TotalAllocationCount);
    }

    [Fact]
    public void ThreadAndAllocation()
    {
        using TextSystem system = FontLoadTests.Create(new HeapAllocator());
        Font font = Load(system, "Menu");
        Font disposed = Load(system, "Disposed");

        // The first calls of the process that this class makes on a live font, if the row runs alone.
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool read = font.Id.Value == 1 && font.FamilyName.Length > 0 && font.StyleName.Length > 0 && font.Name.Length > 0
            && font.IsScalable && !font.HasKerning && font.UnitsPerEm > 0 && font.GlyphCount > 0 && !font.IsDisposed;
        disposed.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(read);
        Assert.Equal(0, allocated);
        Assert.Equal(typeof(Font).GetProperties().Length, _properties.Count + 1);
        Dictionary<string, Action<Font>> members = new(_properties)
        {
            ["Font.IsDisposed"] = used => _ = used.IsDisposed,
            ["Font.Dispose"] = used => used.Dispose(),
        };
        foreach ((string member, Action<Font> call) in members)
        {
            // The thread is checked before the disposal.
            Assert.Equal((member, member), (WrongThreadMember(() => call(font)), WrongThreadMember(() => call(disposed))));
        }

        Assert.False(font.IsDisposed);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lastFontId")]
    private static extern ref uint LastFontIdOf(TextSystem system);

    private static Font Load(TextSystem system, string name) =>
        system.LoadFont(new TestFontBuilder().Build(), new FontOptions { Name = name }).Value;

    // The fonts, and the place of each one's copy of its file, which is the first block that a load allocates.
    private static (Font[] Fonts, nint[] Files) LoadThree(TextSystem system, TextSystemTests.ScriptedAllocator allocator)
    {
        List<Font> fonts = [];
        List<nint> files = [];
        foreach (string name in (string[])["First", "Second", "Third\n"])
        {
            int file = allocator.Allocated.Count;
            fonts.Add(Load(system, name));
            files.Add(allocator.Allocated[file].Address);
        }

        return ([.. fonts], [.. files]);
    }

    private static void Throw(Type? failure, int count)
    {
        if (failure is not null)
        {
            throw (Exception)Activator.CreateInstance(failure, $"Injected sink failure {count}.")!;
        }
    }

    private static string? WrongThreadMember(Action call)
    {
        Exception? error = null;
        Thread thread = new(() => error = Record.Exception(call));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        return (error as WrongThreadException)?.ApiName;
    }
}
