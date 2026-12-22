using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

[Collection(SdlNativeTests.Name)]
public sealed unsafe class SdlPlatformTests
{
    private const string VideoDriverVariable = "SDL_VIDEO_DRIVER";

    // Set on the host, it makes SDL refuse the session's hint, which logs a line: the rows that count lines clear it.
    private const string BackgroundEventsVariable = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";
    private const uint FirstType = 0;
    private const uint LastType = 0xFFFF;
    private static readonly TimeSpan _workerTimeout = TimeSpan.FromSeconds(30);

    // Pinned, so a pushed text event can point at it for as long as SDL keeps it.
    private static readonly byte[] _text = GC.AllocateArray<byte>(4, pinned: true);

    private static readonly string[] _mainThreadMemberNames =
    [
        "GetUserDataDirectory", "CreateWindow", "PumpEvents", "Events", "WaitForEvents", "Displays", "GetFullscreenModes",
        "GetClipboardText", "SetClipboardText", "SetCursor", "SetCursorVisible", "ShowMessageBox", "Gamepads", "RumbleGamepad", "Dispose",
    ];

    public static TheoryData<string> MainThreadMembers { get; } = new(_mainThreadMemberNames);

    public static TheoryData<string> DisposedMainThreadMembers { get; } = new(_mainThreadMemberNames.Select(member => "disposed " + member));

    private static readonly string[] _immutableMemberNames = ["BackendName", "VideoDriver", "Headless", "Clock", "BaseDirectory"];

    public static TheoryData<string> ImmutableMembers { get; } = new(_immutableMemberNames);

    private static WindowOptions NoSurface { get; } = new() { Title = "Platform.Sdl3.Tests", ContentSize = new(320, 200), Surface = WindowSurface.None };

    [Fact]
    public void Create_NoSurface_ReportsBackendAndDriver()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        TimeProvider clock = new FixedClock();

        using SdlPlatform platform = SdlPlatform.Create(Options() with { Clock = clock }).Value;

        Assert.Equal("SDL3", platform.BackendName);
        Assert.Equal("dummy", platform.VideoDriver);
        Assert.Equal(HeadlessMode.NoSurface, platform.Headless);
        Assert.Same(clock, platform.Clock);
        Assert.Equal(Sdl.PInvoke.GetBasePath(), platform.BaseDirectory);
        Assert.Equal(SdlDisplays.Build().Value, platform.Displays);
        Assert.Single(platform.Displays, display => display.IsPrimary);
        Assert.Equal(0, platform.Events.Events.Length);
        Assert.False(platform.Events.HasDeferredEvents);
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void CreateWindow_ThenPump_SeesStartupSizeEvent()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        using IWindow window = platform.CreateWindow(NoSurface).Value;

        PlatformEventBatch batch = platform.PumpEvents();

        // SDL queues a size change for a new window itself (observed on the dummy driver as WindowPixelSizeChanged).
        int sizeEvents = 0;
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (platformEvent.Window == window.Id && platformEvent.Kind == PlatformEventKind.WindowPixelSizeChanged)
            {
                Assert.Equal(window.PixelSize, platformEvent.Size);
                sizeEvents++;
            }
        }

        Assert.Equal(1, sizeEvents);
        Assert.Equal(batch.Events.Length, platform.Events.Events.Length);
    }

    [Fact]
    public void CreateWindow_Refused_ReturnsFailure()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        Result<IWindow> result = platform.CreateWindow(NoSurface with { Surface = WindowSurface.Vulkan });

        Assert.True(result.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unsupported, error.Kind);
        Assert.Equal(SdlPlatformWindow.NoSurfaceVulkanMessage, error.Message);
    }

    [Fact]
    public void CreateWindow_PumpedWindowEvent_RefreshesSnapshot()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        using IWindow window = platform.CreateWindow(NoSurface).Value;
        _ = platform.PumpEvents();
        Assert.NotEqual(0, Sdl.PInvoke.SetWindowSize(Sdl.PInvoke.GetWindowFromID(window.Id.Value), 400, 300));
        Push(new SdlEvent { window = new SdlWindowEvent { type = SdlEventType.WindowResized, windowID = window.Id.Value, data1 = 400, data2 = 300 } });

        _ = platform.PumpEvents();

        Assert.Equal(new WindowSize(400, 300), window.Size);
    }

    [Fact]
    public void CreateWindow_OwnerDisposed_PumpSkipsIt()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        IWindow window = platform.CreateWindow(NoSurface).Value;
        uint id = window.Id.Value;
        window.Dispose();
        Push(new SdlEvent { window = new SdlWindowEvent { type = SdlEventType.WindowResized, windowID = id, data1 = 400, data2 = 300 } });

        // A disposed window still in the lookup would throw ObjectDisposedException from its refresh.
        int resized = platform.PumpEvents().Events.ToArray().Count(e => e.Kind == PlatformEventKind.WindowResized && e.Window.Value == id);

        Assert.Equal(1, resized);
    }

    [Fact]
    public void Create_SecondLive_Throws()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform first = SdlPlatform.Create(Options()).Value;
        Result<SdlPlatform> second = default;

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => second = SdlPlatform.Create(Options()));
        DisposeIfCreated(second);

        Assert.Contains("one platform per process", thrown.Message, StringComparison.Ordinal);
        Assert.Equal("dummy", first.VideoDriver);
        Assert.Equal(0, first.PumpEvents().Events.Length);
    }

    [Fact]
    public void Create_AfterDispose_Succeeds()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        SdlPlatform.Create(Options()).Value.Dispose();
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));

        using SdlPlatform second = SdlPlatform.Create(Options()).Value;

        Assert.Equal("dummy", second.VideoDriver);
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Create_TwoThreadsAtOnce_OneWins()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using Barrier start = new(2);
        using Barrier attempted = new(2);
        ConcurrentQueue<string> outcomes = new();
        ConcurrentQueue<Exception> failures = new();

        // Each thread creates, waits until both have tried, then disposes what it created on its own (main) thread.
        void Attempt()
        {
            SdlPlatform? platform = null;
            try
            {
                Assert.True(start.SignalAndWait(_workerTimeout, TestContext.Current.CancellationToken));
                try
                {
                    Result<SdlPlatform> created = SdlPlatform.Create(Options());
                    platform = created.GetValueOrDefault(null!);
                    outcomes.Enqueue(created.IsSuccess ? "created" : created.Error.ToString());
                }
                catch (InvalidOperationException exception) when (exception is not ResultFailedException)
                {
                    outcomes.Enqueue(nameof(InvalidOperationException));
                }

                Assert.True(attempted.SignalAndWait(_workerTimeout, TestContext.Current.CancellationToken));
            }
            catch (Exception exception)
            {
                failures.Enqueue(exception);
            }
            finally
            {
                platform?.Dispose();
            }
        }

        Thread[] threads = [new(Attempt) { IsBackground = true }, new(Attempt) { IsBackground = true }];
        Array.ForEach(threads, thread => thread.Start());

        Assert.All(threads, thread => Assert.True(thread.Join(_workerTimeout)));
        Assert.Empty(failures);
        Assert.Equal(["InvalidOperationException", "created"], outcomes.Order(StringComparer.Ordinal));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Create_SessionFails_LeavesNoLivePlatform()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");

        Result<SdlPlatform> failed = SdlPlatform.Create(Options() with { Headless = HeadlessMode.Offscreen });
        DisposeIfCreated(failed);

        Assert.True(failed.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unsupported, error.Kind);
        using SdlPlatform next = SdlPlatform.Create(Options()).Value;
        Assert.Equal("dummy", next.VideoDriver);
    }

    [Fact]
    public void Create_DisplaySourceFails_StopsSdlAndReturnsError()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        EngineError expected = new(ErrorKind.Native, "SDL_GetDisplays failed: scripted");

        Result<SdlPlatform> failed = SdlPlatform.Create(Options(), null, () => expected);
        DisposeIfCreated(failed);

        Assert.True(failed.TryGetError(out EngineError error));
        Assert.Equal(expected, error);
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        using SdlPlatform next = SdlPlatform.Create(Options()).Value;
    }

    [Fact]
    public void Create_DisplaySourceThrows_StopsSdl()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        Result<SdlPlatform> failed = default;

        _ = Assert.Throws<FormatException>(() => failed = SdlPlatform.Create(Options(), null, () => throw new FormatException("scripted")));
        DisposeIfCreated(failed);

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        using SdlPlatform next = SdlPlatform.Create(Options()).Value;
    }

    [Fact]
    public void Dispose_ForgottenWindow_DestroysAndWarns()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        SdlPlatform platform = SdlPlatform.Create(Options(logger)).Value;
        IWindow closed = platform.CreateWindow(NoSurface with { Title = "Closed by its owner" }).Value;
        IWindow forgotten = platform.CreateWindow(NoSurface with { Title = "Created title" }).Value;
        IWindow second = platform.CreateWindow(NoSurface with { Title = "Second forgotten window" }).Value;
        closed.Dispose();

        // The warning names the title the window has now, which SDL reports only before SDL_Quit.
        Assert.True(forgotten.SetTitle("Forgotten window").IsSuccess);
        string[] expected = [$"Window 'Forgotten window' (id {forgotten.Id.Value})", $"Window 'Second forgotten window' (id {second.Id.Value})"];
        platform.Dispose();

        Assert.True(((SdlPlatformWindow)forgotten).IsDisposed);
        Assert.True(((SdlPlatformWindow)second).IsDisposed);
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        List<(LogLevel Level, string Category, string Message)> records = Records(logger, sink);
        Assert.Equal(2, records.Count);
        Assert.All(records, record => Assert.Equal((LogLevel.Warning, "Platform"), (record.Level, record.Category)));
        Assert.All(expected, text => Assert.Single(records, record => record.Message.Contains(text, StringComparison.Ordinal)));
    }

    // The held subsystem keeps SDL's gamepads running past the platform, so only the platform's own close can close them.
    [Fact]
    public void Dispose_ClosesOpenGamepads()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using HeldSubsystem gamepads = new(SdlInitFlags.Gamepad);
        using var first = VirtualGamepad.Attach("First pad", 0x0001);
        using var second = VirtualGamepad.Attach("Second pad", 0x0002);
        SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        try
        {
            _ = platform.PumpEvents();
            Assert.False(Sdl.PInvoke.GetGamepadFromID(first.Id).IsNull() || Sdl.PInvoke.GetGamepadFromID(second.Id).IsNull());
        }
        finally
        {
            platform.Dispose();
        }

        Assert.True(Sdl.PInvoke.GetGamepadFromID(first.Id).IsNull() && Sdl.PInvoke.GetGamepadFromID(second.Id).IsNull());
    }

    [Fact]
    public void Dispose_Twice_DoesNothing()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        platform.Dispose();
        using SdlPlatform next = SdlPlatform.Create(Options()).Value;

        platform.Dispose();

        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        Assert.Equal("dummy", next.VideoDriver);
    }

    // The immutable members throw ObjectDisposedException on any thread, so their rows also call them from a worker.
    [Fact]
    public void CreateWindow_AfterOwnerDisposed_DropsDisposedWindow()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        WeakReference disposed = CreateAndDisposeWindow(platform);

        using IWindow next = platform.CreateWindow(NoSurface).Value;

        // Bounded: a live reference fails the row instead of looping.
        for (int i = 0; i < 10 && disposed.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(disposed.IsAlive);
    }

    [Theory]
    [MemberData(nameof(MainThreadMembers))]
    [MemberData(nameof(ImmutableMembers))]
    public void AfterDispose_MembersThrow(string member)
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        platform.Dispose();

        Exception? thrown = Record.Exception(() => Use(platform, member));
        Exception? onWorker = _immutableMemberNames.Contains(member) ? RunOnWorker(() => Use(platform, member)) : thrown;

        if (member == "Dispose")
        {
            Assert.Null(thrown);
            return;
        }

        ObjectDisposedException disposed = Assert.IsType<ObjectDisposedException>(thrown, exactMatch: true);
        Assert.Equal(typeof(SdlPlatform).FullName, disposed.ObjectName);
        _ = Assert.IsType<ObjectDisposedException>(onWorker, exactMatch: true);
    }

    [Fact]
    public void SteadyStatePump_DoesNotAllocate()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        using IWindow window = platform.CreateWindow(NoSurface).Value;
        _ = platform.PumpEvents();
        Sdl.PInvoke.FlushEvents(FirstType, LastType);
        SdlEvent[] events = SteadyEvents(window.Id.Value);
        IReadOnlyList<DisplayInfo> displays = platform.Displays;
        bool textInput = window.IsTextInputActive;
        long checksum = Frames(platform, window, (displays, textInput), events, 1); // warm-up: JIT and first-call costs

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Frames(platform, window, (displays, textInput), events, 1000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Each frame hands out every pushed event plus the one the previous frame's wait kept (none before the first).
        Assert.Equal((1001L * (events.Length + 1)) - 1, checksum);
    }

    [Fact]
    public void WaitForEvents_HeldEvent_ComesFirstInNextPump()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        _ = platform.PumpEvents();
        Sdl.PInvoke.FlushEvents(FirstType, LastType);
        Push(Motion(1));

        bool received = platform.WaitForEvents(TimeSpan.Zero);
        int current = platform.Events.Events.Length;
        Push(Motion(2));
        PlatformEventBatch batch = platform.PumpEvents();

        Assert.True(received);
        Assert.Equal(0, current);
        Assert.Equal([1f, 2f], batch.Events.ToArray().Select(e => e.MouseMotion.X));
    }

    [Fact]
    public void Displays_DisplayEvent_RebuildsOnNextRead()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        int builds = 0;
        using SdlPlatform platform = SdlPlatform.Create(Options(), null, () =>
        {
            builds++;
            return SdlDisplays.Build();
        }).Value;
        IReadOnlyList<DisplayInfo> created = platform.Displays;
        Assert.Same(created, platform.Displays);
        PushDisplayEvent();

        _ = platform.PumpEvents();
        Assert.Equal(1, builds);
        IReadOnlyList<DisplayInfo> rebuilt = platform.Displays;

        Assert.NotSame(created, rebuilt);
        Assert.Equal(created, rebuilt);
        Assert.Same(rebuilt, platform.Displays);
        Assert.Equal(2, builds);
    }

    [Fact]
    public void Displays_RebuildFails_KeepsListAndWarns()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        int builds = 0;
        using SdlPlatform platform = SdlPlatform.Create(Options(logger), null, () =>
            ++builds == 1 ? SdlDisplays.Build() : new EngineError(ErrorKind.Native, "SDL_GetDisplays failed: scripted")).Value;
        IReadOnlyList<DisplayInfo> created = platform.Displays;
        PushDisplayEvent();
        _ = platform.PumpEvents();

        IReadOnlyList<DisplayInfo> kept = platform.Displays;
        IReadOnlyList<DisplayInfo> again = platform.Displays;

        Assert.Same(created, kept);
        Assert.Same(created, again);
        Assert.Equal(2, builds);
        (LogLevel level, string category, string message) = Assert.Single(Records(logger, sink));
        Assert.Equal(LogLevel.Warning, level);
        Assert.Equal("Platform", category);
        Assert.Contains("SDL_GetDisplays failed: scripted", message, StringComparison.Ordinal);
    }

    // The dummy driver lists no fullscreen modes for its display (observed); a display SDL doesn't list is NotFound.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetFullscreenModes_Display_EmptyOnDummyOrNotFound(bool unknown)
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        Result<IReadOnlyList<DisplayMode>> modes = platform.GetFullscreenModes(unknown ? new DisplayId(uint.MaxValue) : platform.Displays[0].Id);

        Assert.Equal(unknown ? ErrorKind.NotFound : default(ErrorKind?), modes.TryGetError(out EngineError error) ? error.Kind : null);
        Assert.Empty(modes.GetValueOrDefault([]));
    }

    [Fact]
    public void GetFullscreenModes_DefaultDisplay_Throws()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        ArgumentException thrown = Assert.Throws<ArgumentException>(() => platform.GetFullscreenModes(default));

        Assert.Equal("display", thrown.ParamName);
    }

    [Fact]
    public void GetFullscreenModes_PixelFormatDuplicates_ListedOnce()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        List<DisplayId> asked = [];

        // As SDL lists a mode once per pixel format: a, then a again in another format, b, a in a third format.
        DisplayMode[] listed = [Mode('a'), Mode('a'), Mode('b'), Mode('a')];
        using SdlPlatform platform = SdlPlatform.Create(Options(), null, SdlDisplays.Build, display =>
        {
            asked.Add(display);
            return listed;
        }).Value;

        Result<IReadOnlyList<DisplayMode>> modes = platform.GetFullscreenModes(new DisplayId(7));

        Assert.Equal([Mode('a'), Mode('b')], modes.Value);
        Assert.Equal([new DisplayId(7)], asked);
    }

    // SDL lists a mode once per pixel format; DisplayMode has no format, so those entries are equal values.
    [Theory]
    [InlineData("", "")]
    [InlineData("a", "a")]
    [InlineData("abc", "abc")]
    [InlineData("aab", "ab")]
    [InlineData("abab", "ab")]
    [InlineData("abcba", "abc")]
    [InlineData("bbba", "ba")]
    public void WithoutDuplicates_KeepsFirstOfEachInOrder(string input, string expected)
    {
        DisplayMode[] distinct = SdlPlatform.WithoutDuplicates(input.Select(Mode).ToArray());

        Assert.Equal(expected.Select(Mode), distinct);
    }

    [Fact]
    public void WithoutDuplicates_ModesDifferingInOneField_AreAllKept()
    {
        DisplayMode mode = Mode('a');
        DisplayMode[] modes =
        [
            mode, mode with { Display = new DisplayId(2) }, mode with { Width = 1 }, mode with { Height = 1 },
            mode with { PixelDensity = 2f }, mode with { RefreshRate = 59.94f },
        ];

        Assert.Equal(modes, SdlPlatform.WithoutDuplicates(modes));
    }

    [Fact]
    public void ClipboardText_RoundTrips()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        Result set = platform.SetClipboardText("h\u00e9llo");
        Result<string> read = platform.GetClipboardText();

        Assert.True(set.IsSuccess, set.ToString());
        Assert.Equal("h\u00e9llo", read.Value);
    }

    [Fact]
    public void Cursors_OnDummy_ShapeFailsAndVisibilityApplies()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        // SDL's dummy driver creates no system cursors (observed).
        Result shape = platform.SetCursor(SystemCursor.Text);
        Result hidden = platform.SetCursorVisible(false);
        bool visibleAfterHide = Sdl.PInvoke.CursorVisible() != 0;

        Assert.True(shape.TryGetError(out EngineError error));
        Assert.StartsWith("SDL_CreateSystemCursor failed: ", error.Message, StringComparison.Ordinal);
        Assert.True(hidden.IsSuccess, hidden.ToString());
        Assert.False(visibleAfterHide);
    }

    [Fact]
    public void ShowMessageBox_Headless_IsUnavailable()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;

        Result shown = platform.ShowMessageBox(new MessageBoxRequest(MessageBoxKind.Error, "Title", "Message"));

        Assert.True(shown.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unavailable, error.Kind);
    }

    [Fact]
    public void GetUserDataDirectory_Override_ReturnsIt()
    {
        string directory = Path.Combine(Path.GetTempPath(), "brutal-engine-user-data");
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options() with { UserDataDirectory = directory }).Value;

        Assert.Equal(directory, platform.GetUserDataDirectory().Value);
    }

    // The dummy driver keeps any box off the desktop: SDL_ShowSimpleMessageBox fails at once there (observed).
    [Theory]
    [InlineData(null, "message")]
    [InlineData("title", null)]
    [InlineData(null, null)]
    public void TryShowFatalError_NullArguments_ReturnsFalse(string? title, string? message)
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");

        Assert.False(SdlPlatform.TryShowFatalError(title!, message!));
    }

    [Fact]
    public void TryShowFatalError_NoMessageSystem_ReturnsFalse()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");
        Sdl.PInvoke.ClearError();

        bool shown = SdlPlatform.TryShowFatalError("title", "message");

        Assert.False(shown);
        Assert.False(string.IsNullOrEmpty(Sdl.PInvoke.GetError()));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void ImmutableMembers_FromOtherThread_Work()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        object?[] expected = ["SDL3", "dummy", HeadlessMode.NoSurface, TimeProvider.System, Sdl.PInvoke.GetBasePath()];
        object?[] onWorker = [];

        Exception? thrown = RunOnWorker(() => onWorker = [.. _immutableMemberNames.Select(member => Use(platform, member))]);

        Assert.Null(thrown);
        Assert.Equal(expected, onWorker);
    }

    // The rows pass invalid arguments where a member takes any, so a thread check placed after the argument checks
    // fails. The thread is checked before disposal, Dispose included, so a disposed platform still reports it.
    [Theory]
    [MemberData(nameof(MainThreadMembers))]
    [MemberData(nameof(DisposedMainThreadMembers))]
    public void MainThreadMembers_FromOtherThread_Throw(string member)
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlPlatform platform = SdlPlatform.Create(Options()).Value;
        const string Disposed = "disposed ";
        bool disposed = member.StartsWith(Disposed, StringComparison.Ordinal);
        if (disposed)
        {
            platform.Dispose();
            member = member[Disposed.Length..];
        }

        Exception? thrown = RunOnWorker(() => Use(platform, member));

        WrongThreadException wrongThread = Assert.IsType<WrongThreadException>(thrown, exactMatch: true);
        Assert.Equal("IPlatform." + member, wrongThread.ApiName);
        Assert.Equal(Environment.CurrentManagedThreadId, wrongThread.ExpectedThreadId);
        Assert.Equal(disposed ? (SdlInitFlags)0 : SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    private static PlatformOptions Options(Logger? logger = null) =>
        new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = HeadlessMode.NoSurface, Logger = logger };

    // Calls one member by name, with invalid arguments where it takes any. Boxes: only for the misuse tests.
    private static object? Use(SdlPlatform platform, string member) => member switch
    {
        "BackendName" => platform.BackendName,
        "VideoDriver" => platform.VideoDriver,
        "Headless" => platform.Headless,
        "Clock" => platform.Clock,
        "BaseDirectory" => platform.BaseDirectory,
        "GetUserDataDirectory" => platform.GetUserDataDirectory(),
        "CreateWindow" => platform.CreateWindow(null!),
        "PumpEvents" => platform.PumpEvents().Events.Length,
        "Events" => platform.Events.Events.Length,
        "WaitForEvents" => platform.WaitForEvents(TimeSpan.FromMilliseconds(-2)),
        "Displays" => platform.Displays,
        "Gamepads" => platform.Gamepads,
        "RumbleGamepad" => platform.RumbleGamepad(default, default),
        "GetFullscreenModes" => platform.GetFullscreenModes(default),
        "GetClipboardText" => platform.GetClipboardText(),
        "SetClipboardText" => platform.SetClipboardText(null!),
        "SetCursor" => platform.SetCursor((SystemCursor)(-1)),
        "SetCursorVisible" => platform.SetCursorVisible(true),
        "ShowMessageBox" => platform.ShowMessageBox(null!),
        "Dispose" => DisposePlatform(platform),
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Unknown member."),
    };

    // Not inlined, so no local of the caller keeps the window alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDisposeWindow(SdlPlatform platform)
    {
        IWindow window = platform.CreateWindow(NoSurface).Value;
        window.Dispose();
        return new WeakReference(window);
    }

    private static bool DisposePlatform(SdlPlatform platform)
    {
        platform.Dispose();
        return true;
    }

    // One frame per round: push the round's events, pump, read every event and the batch again through Events, read
    // the display list (which must stay the same list) and every window getter, then push one event and wait for it,
    // so the next pump hands out a held event too. Returns one per event read, or a negative value on a wrong read.
    private static long Frames(SdlPlatform platform, IWindow window, (IReadOnlyList<DisplayInfo> Displays, bool TextInput) expected, SdlEvent[] events, int rounds)
    {
        long checksum = 0;
        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < events.Length; i++)
            {
                SdlEvent sdlEvent = events[i];

                // Sound: sdlEvent is a local of this frame; SDL copies the event into its queue.
                if (Sdl.PInvoke.PushEvent(&sdlEvent) == 0)
                {
                    return -1;
                }
            }

            PlatformEventBatch batch = platform.PumpEvents();
            foreach (ref readonly PlatformEvent platformEvent in platform.Events.Events)
            {
                checksum += Read(batch, platformEvent);
            }

            bool wrong = batch.Events.Length != platform.Events.Events.Length || !ReferenceEquals(expected.Displays, platform.Displays);
            wrong |= window.Id.Value == 0 || window.Size.Width <= 0 || window.PixelSize.Height <= 0 || window.ContentSize.Width <= 0;
            wrong |= !(window.PixelDensity > 0 && window.DisplayScale > 0) || window.Display.Value == 0;
            wrong |= window.State == WindowState.None || window.Mode != WindowMode.Windowed;
            wrong |= window.IsTextInputActive != expected.TextInput || window.IsRelativeMouseMode || window.VulkanSurface is not null;

            SdlEvent held = Motion(round);

            // Sound: held is a local of this frame; SDL copies the event into its queue.
            if (wrong || Sdl.PInvoke.PushEvent(&held) == 0 || !platform.WaitForEvents(TimeSpan.Zero))
            {
                return -2;
            }
        }

        return checksum;
    }

    // Reads the payload through the view its kind has, so each kind's read path runs; folds to 1 per event.
    private static int Read(PlatformEventBatch batch, in PlatformEvent platformEvent)
    {
        float value = platformEvent.Kind switch
        {
            PlatformEventKind.KeyDown or PlatformEventKind.KeyUp => (float)platformEvent.Key.Scancode,
            PlatformEventKind.TextInput => batch.GetText(platformEvent).Length,
            PlatformEventKind.MouseMotion => platformEvent.MouseMotion.X,
            PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp => platformEvent.MouseButton.X,
            PlatformEventKind.MouseWheel => platformEvent.MouseWheel.Y,
            PlatformEventKind.WindowResized or PlatformEventKind.WindowPixelSizeChanged => platformEvent.Size.Width,
            _ => platformEvent.Timestamp,
        };
        return float.IsNaN(value) ? 0 : 1;
    }

    // A steady frame's input: window events for the live window (each refreshes its snapshot), keys, text, mouse and
    // quit. No display event, so the display list must not be rebuilt.
    private static SdlEvent[] SteadyEvents(uint windowId)
    {
        _text[0] = (byte)'h';
        _text[1] = (byte)'i';
        SdlEventType[] windowTypes =
        [
            SdlEventType.WindowResized, SdlEventType.WindowPixelSizeChanged, SdlEventType.WindowMoved, SdlEventType.WindowExposed,
            SdlEventType.WindowFocusGained, SdlEventType.WindowMouseEnter,
        ];
        List<SdlEvent> events = [new SdlEvent { type = SdlEventType.Quit }];
        events.AddRange(windowTypes.Select(type => new SdlEvent { window = new SdlWindowEvent { type = type, windowID = windowId, data1 = 320, data2 = 200 } }));
        events.Add(new SdlEvent { key = new SdlKeyboardEvent { type = SdlEventType.KeyDown, windowID = windowId, scancode = SdlScancode.Z, down = 1 } });
        events.Add(new SdlEvent { key = new SdlKeyboardEvent { type = SdlEventType.KeyUp, windowID = windowId, scancode = SdlScancode.Z } });

        fixed (byte* text = _text)
        {
            // Sound: _text is on the pinned heap, so the pointer stays valid after the fixed block.
            events.Add(new SdlEvent { text = new SdlTextInputEvent { type = SdlEventType.TextInput, windowID = windowId, text = text } });
        }

        events.Add(new SdlEvent { button = new SdlMouseButtonEvent { type = SdlEventType.MouseButtonDown, windowID = windowId, button = 1, clicks = 1, down = 1 } });
        events.Add(new SdlEvent { wheel = new SdlMouseWheelEvent { type = SdlEventType.MouseWheel, windowID = windowId, y = 1f } });
        events.Add(Motion(0.5f));
        return [.. events];
    }

    private static SdlEvent Motion(float x) => new() { motion = new SdlMouseMotionEvent { type = SdlEventType.MouseMotion, x = x } };

    private static void PushDisplayEvent() =>
        Push(new SdlEvent { display = new SdlDisplayEvent { type = SdlEventType.DisplayContentScaleChanged, displayID = Sdl.PInvoke.GetPrimaryDisplay() } });

    private static void Push(SdlEvent sdlEvent)
    {
        // Sound: sdlEvent is a parameter of this frame; SDL copies the event into its queue.
        Assert.True(Sdl.PInvoke.PushEvent(&sdlEvent) != 0, Sdl.PInvoke.GetError());
    }

    private static DisplayMode Mode(char key) =>
        new() { Display = new DisplayId(1), Width = 1920 + key, Height = 1080, PixelDensity = 1f, RefreshRate = 60f };

    private static void DisposeIfCreated(Result<SdlPlatform> result)
    {
        if (result.TryGetValue(out SdlPlatform? platform))
        {
            platform.Dispose();
        }
    }

    private static List<(LogLevel Level, string Category, string Message)> Records(Logger logger, MemoryLogSink sink)
    {
        logger.Flush();
        var records = new MemoryLogRecord[16];
        byte[] messages = new byte[4096];
        int count = sink.CopyTo(records, messages);
        return [.. records.Take(count).Select(record => (record.Level, record.Category, Encoding.UTF8.GetString(record.Message.Span)))];
    }

    // Runs an action on a worker thread with a bounded wait and returns what it threw.
    private static Exception? RunOnWorker(Action action)
    {
        Exception? thrown = null;
        Thread worker = new(() => thrown = Record.Exception(action)) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(_workerTimeout), "The worker thread didn't finish within 30 s.");
        return thrown;
    }

    // A clock of the test's own, told apart from the default by identity; never read.
    private sealed class FixedClock : TimeProvider;
}
