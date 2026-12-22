using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
        Assert.Throws<ObjectDisposedException>(() => platform.PumpEvents());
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
    public void CreateWindow_NullOptions_Throws()
    {
        using FakePlatform platform = Create();

        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => platform.CreateWindow(null!)).ParamName);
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

    [Fact]
    public void SetGamepads_ListedInOrder()
    {
        using FakePlatform platform = Create();
        Assert.Empty(platform.Gamepads);
        List<GamepadInfo> gamepads = [Pad(7, rumble: false), Pad(3, rumble: true)];

        platform.SetGamepads(gamepads);
        gamepads.Clear();

        IReadOnlyList<GamepadInfo> listed = platform.Gamepads;
        Assert.Equal([Pad(7, rumble: false), Pad(3, rumble: true)], listed);
        Assert.Same(listed, platform.Gamepads);
        Assert.Throws<NotSupportedException>(() => ((IList<GamepadInfo>)listed)[0] = Pad(1, rumble: true));
        Assert.Equal("gamepads", Assert.Throws<ArgumentNullException>(() => platform.SetGamepads(null!)).ParamName);
        platform.SetGamepads([]);
        Assert.Empty(platform.Gamepads);
        Assert.Equal(2, listed.Count);
    }

    [Fact]
    public void Rumble_Recorded()
    {
        using FakePlatform platform = Create();
        platform.SetGamepads([Pad(7, rumble: false), Pad(3, rumble: true)]);
        GamepadRumble strong = new(1f, 0f, TimeSpan.MaxValue);

        Assert.True(platform.RumbleGamepad(new GamepadId(3), strong).IsSuccess);
        Assert.Equal(ErrorKind.Unsupported, platform.RumbleGamepad(new GamepadId(7), strong).Error.Kind);
        Assert.Equal(ErrorKind.NotFound, platform.RumbleGamepad(new GamepadId(4), strong).Error.Kind);
        Assert.True(platform.RumbleGamepad(new GamepadId(3), default).IsSuccess);

        Assert.Equal([(new GamepadId(3), strong), (new GamepadId(3), default)], platform.Rumbles);
    }

    // The gamepad isn't listed, so the arguments are checked before the lookup, as in the real platform.
    [Theory]
    [InlineData(0u, 0f, 0f, 0L, "gamepad")]
    [InlineData(9u, -0.01f, 0f, 0L, "rumble")]
    [InlineData(9u, 1.01f, 0f, 0L, "rumble")]
    [InlineData(9u, float.NaN, 0f, 0L, "rumble")]
    [InlineData(9u, 0f, -0.01f, 0L, "rumble")]
    [InlineData(9u, 0f, 1.01f, 0L, "rumble")]
    [InlineData(9u, 0f, float.NaN, 0L, "rumble")]
    [InlineData(9u, 0f, 0f, -1L, "rumble")]
    public void Rumble_InvalidArguments_Throw(uint gamepad, float low, float high, long ticks, string parameter)
    {
        using FakePlatform platform = Create();

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() =>
            platform.RumbleGamepad(new GamepadId(gamepad), new GamepadRumble(low, high, new TimeSpan(ticks))));

        Assert.Equal(parameter, thrown.ParamName);
        Assert.Equal(parameter == "rumble" ? typeof(ArgumentOutOfRangeException) : typeof(ArgumentException), thrown.GetType());
        Assert.Empty(platform.Rumbles);
    }

    [Fact]
    public void ShowMessageBox_Recorded()
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });
        MessageBoxRequest error = new(MessageBoxKind.Error, "Crash", "The game stopped.");
        MessageBoxRequest warning = new(MessageBoxKind.Warning, "Settings", "Reset to defaults.");

        Assert.True(platform.ShowMessageBox(error).IsSuccess);
        Assert.True(platform.ShowMessageBox(warning).IsSuccess);

        Assert.Equal([error, warning], platform.MessageBoxes);
        Assert.Equal(
            (MessageBoxKind.Warning, "Settings", "Reset to defaults."),
            (platform.MessageBoxes[1].Kind, platform.MessageBoxes[1].Title, platform.MessageBoxes[1].Message));
    }

    [Theory]
    [InlineData(HeadlessMode.Offscreen)]
    [InlineData(HeadlessMode.NoSurface)]
    public void ShowMessageBox_Headless_UnavailableAndRecorded(HeadlessMode headless)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = headless });
        MessageBoxRequest request = new(MessageBoxKind.Information, "Title", "Message");

        Assert.Equal(ErrorKind.Unavailable, platform.ShowMessageBox(request).Error.Kind);
        Assert.Same(request, Assert.Single(platform.MessageBoxes));
    }

    public static TheoryData<MessageBoxKind> MessageBoxKinds() => [.. Enum.GetValues<MessageBoxKind>()];

    [Theory]
    [MemberData(nameof(MessageBoxKinds))]
    public void ShowMessageBox_EveryKind_Accepted(MessageBoxKind kind)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });

        Assert.True(platform.ShowMessageBox(new MessageBoxRequest(kind, "Title", "Message")).IsSuccess);
        Assert.Equal(kind, Assert.Single(platform.MessageBoxes).Kind);
    }

    public static TheoryData<string> InvalidRequests() => ["null", "null title", "null message", "kind -1", "kind 3"];

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void ShowMessageBox_InvalidRequest_ThrowsAndKeepsScript(string row)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });
        var scripted = EngineError.Native(5, "no message system");
        platform.FailNextShowMessageBox(scripted);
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
        Assert.Empty(platform.MessageBoxes);
        Assert.Equal(scripted, platform.ShowMessageBox(valid).Error);
    }

    public static TheoryData<string> Scripts() => ["GetUserDataDirectory", "ShowMessageBox"];

    [Theory]
    [MemberData(nameof(Scripts))]
    public void FailNext_FailsOnce(string script)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });
        EngineError scripted = new(ErrorKind.Io, "disk full", 28);
        MessageBoxRequest request = new(MessageBoxKind.Error, "Title", "Message");
        string userData = platform.GetUserDataDirectory().Value;

        Result first;
        if (script == "GetUserDataDirectory")
        {
            platform.FailNextGetUserDataDirectory(scripted);
            Result<string> failed = platform.GetUserDataDirectory();
            first = failed.IsSuccess ? Result.Success : failed.Error;
            Assert.Equal(userData, platform.GetUserDataDirectory().Value);
            Assert.True(platform.ShowMessageBox(request).IsSuccess);
        }
        else
        {
            platform.FailNextShowMessageBox(scripted);
            first = platform.ShowMessageBox(request);
            Assert.True(platform.ShowMessageBox(request).IsSuccess);
            Assert.Equal(2, platform.MessageBoxes.Count);
            Assert.Equal(userData, platform.GetUserDataDirectory().Value);
        }

        Assert.Equal(scripted, first.Error);
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public void FailNext_AlreadyPending_Throws(string script)
    {
        using FakePlatform platform = Create();
        Action fail = script == "GetUserDataDirectory"
            ? () => platform.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Io, "first"))
            : () => platform.FailNextShowMessageBox(new EngineError(ErrorKind.Native, "first"));
        fail();

        Assert.Throws<InvalidOperationException>(fail);
    }

    public static TheoryData<string> Members() =>
    [
        "BackendName", "VideoDriver", "Headless", "Clock", "IPlatform.Clock", "BaseDirectory", "GetUserDataDirectory",
        "CreateWindow", "PumpEvents", "Events", "WaitForEvents", "Displays", "GetFullscreenModes", "GetClipboardText",
        "SetClipboardText", "SetCursor", "SetCursorVisible", "ShowMessageBox", "Enqueue", "EnqueueText", "PumpAdvance",
        "PumpAdvance.set", "ClipboardWrites", "CursorCalls", "CursorVisibleCalls", "MessageBoxes",
        "FailNextGetUserDataDirectory", "FailNextShowMessageBox", "Windows", "FailNextCreateWindow",
        "Gamepads", "RumbleGamepad", "SetGamepads", "Rumbles",
    ];

    public static TheoryData<string> MainThreadMembers() =>
        [.. Members().Select(row => (string)row.Data).Where(name => !ImmutableMembers.Contains(name))];

    private static string[] ImmutableMembers =>
        ["BackendName", "VideoDriver", "Headless", "Clock", "IPlatform.Clock", "BaseDirectory"];

    [Fact]
    public void Members_EveryPublicMemberHasARow()
    {
        IEnumerable<string> declared = typeof(FakePlatform)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(member => member is PropertyInfo || member is MethodInfo { IsSpecialName: false })
            .Select(member => member.Name)
            .Where(name => name != "Dispose")
            .Append("IPlatform.Clock")
            .Append("PumpAdvance.set");

        Assert.Equal(declared.Order(StringComparer.Ordinal), Members().Select(row => (string)row.Data).Order(StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void AfterDispose_Throws(string member)
    {
        FakePlatform platform = Create();
        platform.Dispose();

        Assert.Throws<ObjectDisposedException>(() => Call(platform, member));
    }

    [Theory]
    [MemberData(nameof(MainThreadMembers))]
    public void OtherThread_Throws(string member)
    {
        using FakePlatform platform = Create(new FakePlatformOptions { Headless = HeadlessMode.None });

        Exception? caught = OnOtherThread(() => Call(platform, member));

        WrongThreadException exception = Assert.IsType<WrongThreadException>(caught);
        Assert.Equal(member.Replace(".set", string.Empty, StringComparison.Ordinal), exception.ApiName);
        Assert.Equal(Environment.CurrentManagedThreadId, exception.ExpectedThreadId);
    }

    public static TheoryData<string> MainThreadMembersAndDispose() =>
        [.. MainThreadMembers().Select(row => (string)row.Data).Append("Dispose")];

    [Theory]
    [MemberData(nameof(MainThreadMembersAndDispose))]
    public void OtherThread_Disposed_ThrowsWrongThread(string member)
    {
        FakePlatform platform = Create();
        platform.Dispose();

        Exception? caught = OnOtherThread(() => Call(platform, member));

        WrongThreadException exception = Assert.IsType<WrongThreadException>(caught);
        Assert.Equal(member.Replace(".set", string.Empty, StringComparison.Ordinal), exception.ApiName);
    }

    [Fact]
    public void OtherThread_Dispose_ThrowsAndKeepsPlatform()
    {
        FakePlatform platform = Create();

        Exception? caught = OnOtherThread(platform.Dispose);

        Assert.Equal("Dispose", Assert.IsType<WrongThreadException>(caught).ApiName);
        Assert.True(Directory.Exists(platform.BaseDirectory));
        platform.Dispose();
    }

    [Theory]
    [MemberData(nameof(ImmutableMemberRows))]
    public void ImmutableMembers_AnyThread(string member)
    {
        FakePlatform platform = Create();

        Exception? live = OnOtherThread(() => Call(platform, member));
        platform.Dispose();
        Exception? disposed = OnOtherThread(() => Call(platform, member));

        Assert.Null(live);
        Assert.IsType<ObjectDisposedException>(disposed);
    }

    public static TheoryData<string> ImmutableMemberRows() => [.. ImmutableMembers];

    private static void Call(FakePlatform platform, string member)
    {
        IPlatform contract = platform;
        Action call = member switch
        {
            "BackendName" => () => _ = platform.BackendName,
            "VideoDriver" => () => _ = platform.VideoDriver,
            "Headless" => () => _ = platform.Headless,
            "Clock" => () => _ = platform.Clock,
            "IPlatform.Clock" => () => _ = contract.Clock,
            "BaseDirectory" => () => _ = platform.BaseDirectory,
            "GetUserDataDirectory" => () => _ = platform.GetUserDataDirectory(),
            "CreateWindow" => () => _ = platform.CreateWindow(new WindowOptions()),
            "PumpEvents" => () => _ = platform.PumpEvents(),
            "Events" => () => _ = platform.Events,
            "WaitForEvents" => () => _ = platform.WaitForEvents(TimeSpan.Zero),
            "Displays" => () => _ = platform.Displays,
            "GetFullscreenModes" => () => _ = platform.GetFullscreenModes(new DisplayId(1)),
            "GetClipboardText" => () => _ = platform.GetClipboardText(),
            "SetClipboardText" => () => _ = platform.SetClipboardText("text"),
            "SetCursor" => () => _ = platform.SetCursor(SystemCursor.Text),
            "SetCursorVisible" => () => _ = platform.SetCursorVisible(false),
            "ShowMessageBox" => () => _ = platform.ShowMessageBox(new MessageBoxRequest(MessageBoxKind.Error, "Title", "Message")),
            "Enqueue" => () => platform.Enqueue(Key(1)),
            "EnqueueText" => () => platform.EnqueueText(Window, 1, "a"u8),
            "PumpAdvance" => () => _ = platform.PumpAdvance,
            "PumpAdvance.set" => () => platform.PumpAdvance = TimeSpan.FromMilliseconds(1),
            "ClipboardWrites" => () => _ = platform.ClipboardWrites,
            "CursorCalls" => () => _ = platform.CursorCalls,
            "CursorVisibleCalls" => () => _ = platform.CursorVisibleCalls,
            "MessageBoxes" => () => _ = platform.MessageBoxes,
            "FailNextGetUserDataDirectory" => () => platform.FailNextGetUserDataDirectory(new EngineError(ErrorKind.Io, "x")),
            "FailNextShowMessageBox" => () => platform.FailNextShowMessageBox(new EngineError(ErrorKind.Native, "x")),
            "Windows" => () => _ = platform.Windows,
            "FailNextCreateWindow" => () => platform.FailNextCreateWindow(new EngineError(ErrorKind.Native, "x")),
            "Gamepads" => () => _ = platform.Gamepads,
            "RumbleGamepad" => () => _ = platform.RumbleGamepad(default, default),
            "SetGamepads" => () => platform.SetGamepads(null!),
            "Rumbles" => () => _ = platform.Rumbles,
            "Dispose" => platform.Dispose,
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Unknown member."),
        };
        call();
    }

    // Runs the action on a new thread and returns what it threw. The exception is caught inside the worker, so a failure
    // never escapes the thread, and the join is bounded so a hang fails the test instead of the run.
    private static Exception? OnOtherThread(Action action)
    {
        Exception? caught = null;
        Thread worker = new(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                caught = exception;
            }
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "The worker thread didn't finish.");
        return caught;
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

    private static GamepadInfo Pad(uint id, bool rumble) =>
        new() { Id = new GamepadId(id), Name = $"Pad {id}", HasRumble = rumble };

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
