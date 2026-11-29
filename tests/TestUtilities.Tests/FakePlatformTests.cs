using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>The fake platform: events, time, directories, displays, recorded calls, scripts, threads and disposal.</summary>
public sealed class FakePlatformTests : IDisposable
{
    private static WindowId Window => new(3);

    // Each test's own temporary root: every platform below puts its fresh folder here, and the test deletes it.
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("FakePlatformTests-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void PumpEvents_ReturnsEnqueuedInOrder()
    {
        using FakePlatform platform = Create();
        platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.WindowShown, Window, 30)));
        platform.Enqueue(Key(10));
        platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 20)));

        PlatformEventBatch batch = platform.PumpEvents();

        Assert.Equal(
            [(PlatformEventKind.WindowShown, 30L), (PlatformEventKind.KeyDown, 10L), (PlatformEventKind.QuitRequested, 20L)],
            Summary(batch));
        Assert.Equal(Scancode.A, batch.Events[1].Key.Scancode);
        Assert.False(batch.HasDeferredEvents);
        Assert.Empty(Summary(platform.PumpEvents()));
    }

    [Fact]
    public void Events_StableUntilNextPump()
    {
        using FakePlatform platform = Create();
        Assert.Empty(Summary(platform.Events));
        platform.Enqueue(Key(1));
        _ = platform.PumpEvents();

        platform.Enqueue(Key(2));
        Assert.True(platform.WaitForEvents(TimeSpan.Zero));

        Assert.Equal([(PlatformEventKind.KeyDown, 1L)], Summary(platform.Events));
        Assert.Equal([(PlatformEventKind.KeyDown, 2L)], Summary(platform.PumpEvents()));
        Assert.Equal([(PlatformEventKind.KeyDown, 2L)], Summary(platform.Events));
    }

    [Fact]
    public void PumpEvents_ThirdPump_OnlyNewEvents()
    {
        using FakePlatform platform = Create();
        platform.EnqueueText(Window, 1, "one"u8);
        platform.Enqueue(Key(2));
        _ = platform.PumpEvents();
        platform.EnqueueText(Window, 3, "two"u8);
        _ = platform.PumpEvents();

        Assert.False(platform.WaitForEvents(TimeSpan.Zero));
        Assert.Empty(Summary(platform.PumpEvents()));

        platform.EnqueueText(Window, 4, "four"u8);
        PlatformEventBatch batch = platform.PumpEvents();
        Assert.Equal([(PlatformEventKind.TextInput, 4L)], Summary(batch));
        Assert.Equal("four"u8.ToArray(), batch.GetText(batch.Events[0]).ToArray());
    }

    [Fact]
    public void TextEvent_RoundTrips()
    {
        using FakePlatform platform = Create();
        byte[] first = Encoding.UTF8.GetBytes("h\u00e9llo \u2713");
        byte[] second = Encoding.UTF8.GetBytes("\U0001F600");
        platform.EnqueueText(Window, 5, first);
        platform.Enqueue(Key(6));
        platform.EnqueueText(default, 7, second);

        PlatformEventBatch batch = platform.PumpEvents();

        Assert.Equal(
            [(PlatformEventKind.TextInput, 5L), (PlatformEventKind.KeyDown, 6L), (PlatformEventKind.TextInput, 7L)],
            Summary(batch));
        Assert.Equal(Window, batch.Events[0].Window);
        Assert.Equal(first, batch.GetText(batch.Events[0]).ToArray());
        Assert.Equal(default, batch.Events[2].Window);
        Assert.Equal(second, batch.GetText(batch.Events[2]).ToArray());
    }

    [Fact]
    public void Enqueue_TextKindOrInvalidText_Throws()
    {
        using FakePlatform platform = Create();
        var text = PlatformEvent.CreateText(
            new PlatformEventHeader(PlatformEventKind.TextInput, Window, 1), new TextEventData(0, 0));

        Assert.Throws<ArgumentException>(() => platform.Enqueue(text));
        Assert.Throws<ArgumentException>(() => platform.EnqueueText(Window, 1, [0xFF]));
        Assert.Empty(Summary(platform.PumpEvents()));
    }

    [Fact]
    public void Enqueue_PastCapacity_Throws()
    {
        using FakePlatform platform = Create();
        for (int i = 0; i < FakePlatform.PendingEventCapacity; i++)
        {
            platform.Enqueue(Key(i));
        }

        Assert.Throws<InvalidOperationException>(() => platform.Enqueue(Key(-1)));
        Assert.Equal(FakePlatform.PendingEventCapacity, platform.PumpEvents().Events.Length);
    }

    [Fact]
    public void WaitForEvents_Pending_ReturnsAtOnce()
    {
        using FakePlatform platform = Create();
        platform.Enqueue(Key(4));

        Assert.True(platform.WaitForEvents(TimeSpan.FromSeconds(1)));
        Assert.True(platform.WaitForEvents(TimeSpan.FromMilliseconds(int.MaxValue)));
        Assert.True(platform.WaitForEvents(Timeout.InfiniteTimeSpan));

        Assert.Equal(0, platform.Clock.GetTimestamp());
        Assert.Equal([(PlatformEventKind.KeyDown, 4L)], Summary(platform.PumpEvents()));
    }

    [Fact]
    public void WaitForEvents_None_AdvancesClock()
    {
        using FakePlatform platform = Create();

        Assert.False(platform.WaitForEvents(TimeSpan.FromMilliseconds(250)));
        Assert.False(platform.WaitForEvents(TimeSpan.Zero));

        Assert.Equal(TimeSpan.FromMilliseconds(250).Ticks, platform.Clock.GetTimestamp());
        Assert.Empty(Summary(platform.Events));
    }

    public static TheoryData<long> InvalidTimeoutTicks() =>
        [-1, TimeSpan.FromMilliseconds(-2).Ticks, TimeSpan.FromMilliseconds(int.MaxValue).Ticks + 1];

    [Theory]
    [MemberData(nameof(InvalidTimeoutTicks))]
    public void WaitForEvents_InvalidTimeout_Throws(long ticks)
    {
        using FakePlatform platform = Create();
        platform.Enqueue(Key(1));

        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => platform.WaitForEvents(TimeSpan.FromTicks(ticks)));

        Assert.Equal("timeout", exception.ParamName);
        Assert.Equal(0, platform.Clock.GetTimestamp());
    }

    [Fact]
    public void WaitForEvents_InfiniteWithNothingQueued_Throws()
    {
        using FakePlatform platform = Create();

        Assert.Throws<InvalidOperationException>(() => platform.WaitForEvents(Timeout.InfiniteTimeSpan));
        Assert.Equal(0, platform.Clock.GetTimestamp());
    }

    [Fact]
    public void PumpAdvance_MovesClock()
    {
        using FakePlatform platform = Create();
        _ = platform.PumpEvents();
        Assert.Equal(TimeSpan.Zero, platform.PumpAdvance);
        Assert.Equal(0, platform.Clock.GetTimestamp());

        platform.PumpAdvance = TimeSpan.FromMilliseconds(16);
        _ = platform.PumpEvents();
        _ = platform.PumpEvents();

        Assert.Equal(TimeSpan.FromMilliseconds(32).Ticks, platform.Clock.GetTimestamp());
        Assert.Throws<ArgumentOutOfRangeException>(() => platform.PumpAdvance = TimeSpan.FromTicks(-1));
        Assert.Equal(TimeSpan.FromMilliseconds(16), platform.PumpAdvance);
    }

    [Fact]
    public void Directories_CreatedAndRemoved()
    {
        FakePlatform platform = Create();
        string userData = platform.GetUserDataDirectory().Value;
        string baseDirectory = platform.BaseDirectory;
        File.WriteAllText(Path.Join(userData, "settings.json"), "{}");

        Assert.True(Directory.Exists(baseDirectory));
        Assert.True(Directory.Exists(userData));
        Assert.True(Path.IsPathFullyQualified(baseDirectory));
        Assert.True(Path.IsPathFullyQualified(userData));
        Assert.NotEqual(baseDirectory, userData);
        Assert.Equal(userData, platform.GetUserDataDirectory().Value);
        string folder = Assert.Single(Directory.GetDirectories(_root.FullName));
        Assert.Equal(folder, Path.GetDirectoryName(baseDirectory));
        Assert.Equal(folder, Path.GetDirectoryName(userData));

        platform.Dispose();
        platform.Dispose();

        Assert.False(Directory.Exists(folder));
        Assert.True(_root.Exists);
    }

    [Fact]
    public void Directories_FreshPerPlatform()
    {
        using FakePlatform first = Create();
        using FakePlatform second = Create();

        Assert.NotEqual(first.BaseDirectory, second.BaseDirectory);
        Assert.NotEqual(first.GetUserDataDirectory().Value, second.GetUserDataDirectory().Value);
        Assert.Equal(2, Directory.GetDirectories(_root.FullName).Length);
    }

    [Fact]
    public void Dispose_FolderAlreadyDeleted_DoesNotThrow()
    {
        FakePlatform platform = Create();
        string folder = Path.GetDirectoryName(platform.BaseDirectory)!;
        Directory.Delete(folder, recursive: true);

        platform.Dispose();

        Assert.False(Directory.Exists(folder));
    }

    public static TheoryData<string> InvalidOptions() =>
        ["null", "headless -1", "headless 3", "empty root", "relative root", "null displays", "null display"];

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Constructor_InvalidOptions_ThrowsAndCreatesNothing(string row)
    {
        FakePlatformOptions options = new() { TemporaryRoot = _root.FullName };
        Exception exception = Assert.ThrowsAny<ArgumentException>(() => new FakePlatform(row switch
        {
            "null" => null!,
            "headless -1" => options with { Headless = (HeadlessMode)(-1) },
            "headless 3" => options with { Headless = (HeadlessMode)3 },
            "empty root" => options with { TemporaryRoot = string.Empty },
            "relative root" => options with { TemporaryRoot = "relative" },
            "null displays" => options with { Displays = null! },
            "null display" => options with { Displays = [FakePlatformOptions.DefaultDisplay, null!] },
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
        }));

        Type expected = row switch
        {
            "null" => typeof(ArgumentNullException),
            "headless -1" or "headless 3" => typeof(ArgumentOutOfRangeException),
            _ => typeof(ArgumentException),
        };
        Assert.Equal(expected, exception.GetType());
        Assert.Empty(Directory.GetFileSystemEntries(_root.FullName));
        Assert.False(Directory.Exists(Path.Join(Directory.GetCurrentDirectory(), "relative")));
    }

    [Fact]
    public void Constructor_NoRoot_UsesSystemTemp()
    {
        using FakePlatform platform = new(new FakePlatformOptions());

        string folder = Path.GetDirectoryName(platform.BaseDirectory)!;
        Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(folder));
    }

    public static TheoryData<HeadlessMode> HeadlessModes() => [.. Enum.GetValues<HeadlessMode>()];

    [Theory]
    [MemberData(nameof(HeadlessModes))]
    public void Identity_ReportsFakeAndOptions(HeadlessMode headless)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = headless });
        IPlatform contract = platform;

        Assert.Equal("Fake", platform.BackendName);
        Assert.Equal("fake", platform.VideoDriver);
        Assert.Equal(headless, platform.Headless);
        Assert.Same(platform.Clock, contract.Clock);
    }

    [Fact]
    public void Options_Defaults()
    {
        FakePlatformOptions options = new();

        Assert.Equal(HeadlessMode.NoSurface, options.Headless);
        Assert.Null(options.TemporaryRoot);
        Assert.Same(FakePlatformOptions.DefaultDisplay, Assert.Single(options.Displays));
        DisplayInfo display = FakePlatformOptions.DefaultDisplay;
        Assert.Equal((1u, "Fake Display", 1f, true), (display.Id.Value, display.Name, display.ContentScale, display.IsPrimary));
        Assert.Equal(new DisplayRect(0, 0, 1920, 1080), display.Bounds);
        Assert.Equal(new DisplayRect(0, 0, 1920, 1080), display.UsableBounds);
        Assert.Equal(
            new DisplayMode { Display = new DisplayId(1), Width = 1920, Height = 1080, PixelDensity = 1, RefreshRate = 60 },
            display.CurrentMode);
    }

    [Fact]
    public void Displays_DefaultIsOne1080pDisplay()
    {
        using FakePlatform platform = Create();

        Assert.Same(FakePlatformOptions.DefaultDisplay, Assert.Single(platform.Displays));
        Assert.Same(platform.Displays, platform.Displays);
    }

    [Fact]
    public void Displays_ScriptedListCopiedInOrder()
    {
        List<DisplayInfo> scripted = [FakePlatformOptions.DefaultDisplay, Second()];
        using FakePlatform platform = Create(new FakePlatformOptions { Displays = scripted });
        scripted.Clear();

        Assert.Equal([FakePlatformOptions.DefaultDisplay, Second()], platform.Displays);
        Assert.Throws<NotSupportedException>(() => ((IList<DisplayInfo>)platform.Displays)[0] = Second());
    }

    [Fact]
    public void Displays_EmptyListAccepted()
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Displays = [] });

        Assert.Empty(platform.Displays);
        Assert.Equal(ErrorKind.NotFound, platform.GetFullscreenModes(new DisplayId(1)).Error.Kind);
    }

    [Fact]
    public void GetFullscreenModes_ListedDisplay_ReturnsItsCurrentMode()
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Displays = [FakePlatformOptions.DefaultDisplay, Second()] });

        Assert.Equal([Second().CurrentMode], platform.GetFullscreenModes(new DisplayId(7)).Value);
        Assert.Equal([FakePlatformOptions.DefaultDisplay.CurrentMode], platform.GetFullscreenModes(new DisplayId(1)).Value);
    }

    [Fact]
    public void GetFullscreenModes_UnlistedOrDefault_Fails()
    {
        using FakePlatform platform = Create();

        Assert.Equal(ErrorKind.NotFound, platform.GetFullscreenModes(new DisplayId(2)).Error.Kind);
        Assert.Equal("display", Assert.Throws<ArgumentException>(() => platform.GetFullscreenModes(default)).ParamName);
    }

    [Fact]
    public void CreateWindow_ReturnsUnsupported()
    {
        using FakePlatform platform = Create();

        Assert.Equal(ErrorKind.Unsupported, platform.CreateWindow(new WindowOptions()).Error.Kind);
        Assert.Throws<ArgumentNullException>(() => platform.CreateWindow(null!));
    }

    [Fact]
    public void Clipboard_ReturnsLastSetText()
    {
        using FakePlatform platform = Create();
        Assert.Equal(string.Empty, platform.GetClipboardText().Value);

        Assert.True(platform.SetClipboardText("first").IsSuccess);
        Assert.True(platform.SetClipboardText("z\u00fcrich \u2713").IsSuccess);

        Assert.Equal("z\u00fcrich \u2713", platform.GetClipboardText().Value);
        Assert.Equal(["first", "z\u00fcrich \u2713"], platform.ClipboardWrites);
        Assert.Throws<ArgumentNullException>(() => platform.SetClipboardText(null!));
        Assert.Equal(2, platform.ClipboardWrites.Count);
    }

    [Fact]
    public void Cursor_CallsRecorded()
    {
        using FakePlatform platform = Create();
        SystemCursor[] every = Enum.GetValues<SystemCursor>();

        foreach (SystemCursor cursor in every)
        {
            Assert.True(platform.SetCursor(cursor).IsSuccess);
        }

        Assert.True(platform.SetCursorVisible(false).IsSuccess);
        Assert.True(platform.SetCursorVisible(true).IsSuccess);

        Assert.Equal(every, platform.CursorCalls);
        Assert.Equal([false, true], platform.CursorVisibleCalls);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(12)]
    public void SetCursor_Undefined_Throws(int value)
    {
        using FakePlatform platform = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => platform.SetCursor((SystemCursor)value));
        Assert.Empty(platform.CursorCalls);
    }

    [Theory]
    [InlineData(HeadlessMode.Offscreen)]
    [InlineData(HeadlessMode.NoSurface)]
    public void ShowMessageBox_Headless_Unavailable(HeadlessMode headless)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = headless });

        Assert.Equal(
            ErrorKind.Unavailable,
            platform.ShowMessageBox(new MessageBoxRequest(MessageBoxKind.Information, "Title", "Message")).Error.Kind);
    }

    public static TheoryData<MessageBoxKind> MessageBoxKinds() => [.. Enum.GetValues<MessageBoxKind>()];

    [Theory]
    [MemberData(nameof(MessageBoxKinds))]
    public void ShowMessageBox_EveryKind_Accepted(MessageBoxKind kind)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });

        Assert.True(platform.ShowMessageBox(new MessageBoxRequest(kind, "Title", "Message")).IsSuccess);
    }

    public static TheoryData<string> InvalidRequests() => ["null", "null title", "null message", "kind -1", "kind 3"];

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void ShowMessageBox_InvalidRequest_Throws(string row)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });
        MessageBoxRequest valid = new(MessageBoxKind.Error, "Title", "Message");

        Exception exception = Assert.ThrowsAny<ArgumentException>(() => platform.ShowMessageBox(row switch
        {
            "null" => null!,
            "null title" => valid with { Title = null! },
            "null message" => valid with { Message = null! },
            "kind -1" => valid with { Kind = (MessageBoxKind)(-1) },
            "kind 3" => valid with { Kind = (MessageBoxKind)3 },
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
        }));

        Type expected = row switch
        {
            "null" => typeof(ArgumentNullException),
            "kind -1" or "kind 3" => typeof(ArgumentOutOfRangeException),
            _ => typeof(ArgumentException),
        };
        Assert.Equal(expected, exception.GetType());
    }

    private static PlatformEvent Key(long timestamp) => PlatformEvent.CreateKey(
        new PlatformEventHeader(PlatformEventKind.KeyDown, Window, timestamp),
        new KeyEventData(Scancode.A, new Keycode('a'), KeyModifiers.None, false));

    private static List<(PlatformEventKind Kind, long Timestamp)> Summary(PlatformEventBatch batch)
    {
        List<(PlatformEventKind, long)> summary = [];
        foreach (PlatformEvent platformEvent in batch.Events)
        {
            summary.Add((platformEvent.Kind, platformEvent.Timestamp));
        }

        return summary;
    }

    private static DisplayInfo Second() => new()
    {
        Id = new DisplayId(7),
        Name = "Second",
        Bounds = new DisplayRect(1920, 0, 2560, 1440),
        UsableBounds = new DisplayRect(1920, 0, 2560, 1400),
        ContentScale = 1.5f,
        CurrentMode = new DisplayMode { Display = new DisplayId(7), Width = 2560, Height = 1440, PixelDensity = 1, RefreshRate = 144 },
    };

    private FakePlatform Create(FakePlatformOptions? options = null) =>
        new((options ?? new FakePlatformOptions()) with { TemporaryRoot = _root.FullName });
}
