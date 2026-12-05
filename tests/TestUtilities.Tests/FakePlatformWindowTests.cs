using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>Fake windows and their surface source: creation, scripted changes, recorded setters, threads and disposal.</summary>
public sealed class FakePlatformWindowTests : IDisposable
{
    // Every flag SDL can report at once: Minimized and Maximized clear each other.
    private const WindowState EveryFlag = WindowState.Visible | WindowState.Maximized | WindowState.InputFocus
        | WindowState.MouseFocus | WindowState.Occluded;

    private static EngineError Scripted => new(ErrorKind.Native, "scripted");

    // Each test's own temporary root, for every platform it creates.
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("FakePlatformWindowTests-");
    private readonly FakePlatform _platform;

    public FakePlatformWindowTests() => _platform = Platform(new FakePlatformOptions { Headless = HeadlessMode.None });

    public void Dispose()
    {
        _platform.Dispose();
        _root.Delete(recursive: true);
    }

    public static TheoryData<string> CreateCases() =>
    [
        "sizes", "smallest size", "largest size", "surface none", "no-surface Vulkan", "requested display",
        "no primary display", "single non-primary display", "unlisted display", "no display", "scripted failure",
        "null options", "null title", "zero width", "zero height", "width above max", "height above max",
        "exclusive mode", "negative mode", "mode above last", "negative surface", "surface above last", "default display",
    ];

    [Theory]
    [MemberData(nameof(CreateCases))]
    public void CreateWindow_Cases(string name)
    {
        if (InvalidOptions(name) is { } invalid)
        {
            ArgumentException exception = Assert.IsAssignableFrom<ArgumentException>(
                Assert.Throws(invalid.Exception, () => _platform.CreateWindow(invalid.Options!)));
            Assert.Equal("options", exception.ParamName);
            Assert.Empty(_platform.Windows);
            return;
        }

        switch (name)
        {
            case "sizes":
                WindowOptions options = new() { ContentSize = new WindowSize(800, 600), Mode = WindowMode.BorderlessFullscreen };
                FakePlatformWindow first = Create(options);
                FakePlatformWindow second = Create();
                Assert.Equal((new WindowId(1), new WindowId(2)), (first.Id, second.Id));
                Assert.Equal((new WindowSize(800, 600), new WindowSize(800, 600), new WindowSize(800, 600)), (first.Size, first.PixelSize, first.ContentSize));
                Assert.Equal((1f, 1f), (first.PixelDensity, first.DisplayScale));
                Assert.Equal((WindowState.Visible, WindowMode.BorderlessFullscreen, WindowMode.Windowed), (first.State, first.Mode, second.Mode));
                Assert.Equal((new DisplayId(1), false, false), (first.Display, first.IsTextInputActive, first.IsRelativeMouseMode));
                Assert.Same(options, first.Options);
                Assert.NotNull(first.VulkanSurface);
                Assert.Same(first.VulkanSurface, ((IWindow)first).VulkanSurface);
                Assert.Equal([first, second], _platform.Windows);
                break;

            case "smallest size":
            case "largest size":
                WindowSize size = name == "smallest size" ? new WindowSize(1, 1) : new WindowSize(16384, 16384);
                Assert.Equal(size, Create(new WindowOptions { ContentSize = size }).ContentSize);
                break;

            case "surface none":
                FakePlatformWindow surfaceless = Create(new WindowOptions { Surface = WindowSurface.None });
                Assert.Null(surfaceless.VulkanSurface);
                Assert.Null(((IWindow)surfaceless).VulkanSurface);
                break;

            case "no-surface Vulkan":
                using (FakePlatform noSurface = Platform(new FakePlatformOptions { Headless = HeadlessMode.NoSurface }))
                {
                    Assert.Equal(ErrorKind.Unsupported, noSurface.CreateWindow(new WindowOptions()).Error.Kind);
                    Assert.Empty(noSurface.Windows);
                    Assert.Equal(new WindowId(1), Create(new WindowOptions { Surface = WindowSurface.None }, noSurface).Id);
                }

                break;

            case "requested display":
                using (FakePlatform two = Platform(new FakePlatformOptions { Headless = HeadlessMode.None, Displays = [Second(), FakePlatformOptions.DefaultDisplay] }))
                {
                    Assert.Equal(new DisplayId(7), Create(new WindowOptions { Display = new DisplayId(7) }, two).Display);
                    Assert.Equal(new DisplayId(1), Create(new WindowOptions(), two).Display);
                }

                break;

            case "no primary display":
                DisplayInfo notPrimary = FakePlatformOptions.DefaultDisplay with { IsPrimary = false };
                using (FakePlatform none = Platform(new FakePlatformOptions { Headless = HeadlessMode.None, Displays = [Second(), notPrimary] }))
                {
                    Assert.Equal(new DisplayId(7), Create(new WindowOptions(), none).Display);
                }

                break;

            case "single non-primary display":
                using (FakePlatform single = Platform(new FakePlatformOptions { Headless = HeadlessMode.None, Displays = [Second()] }))
                {
                    Assert.Equal(new DisplayId(7), Create(new WindowOptions(), single).Display);
                }

                break;

            case "unlisted display":
                Assert.Equal(ErrorKind.NotFound, _platform.CreateWindow(new WindowOptions { Display = new DisplayId(9) }).Error.Kind);
                Assert.Empty(_platform.Windows);
                break;

            case "no display":
                using (FakePlatform empty = Platform(new FakePlatformOptions { Headless = HeadlessMode.None, Displays = [] }))
                {
                    Assert.Equal(ErrorKind.NotFound, empty.CreateWindow(new WindowOptions()).Error.Kind);
                }

                break;

            case "scripted failure":
                using (FakePlatform noSurface = Platform(new FakePlatformOptions { Headless = HeadlessMode.NoSurface }))
                {
                    noSurface.FailNextCreateWindow(Scripted);
                    Assert.Throws<InvalidOperationException>(() => noSurface.FailNextCreateWindow(Scripted));
                    Assert.Throws<ArgumentNullException>(() => noSurface.CreateWindow(null!));
                    Assert.Equal(Scripted, noSurface.CreateWindow(new WindowOptions()).Error);
                    Assert.Equal(ErrorKind.Unsupported, noSurface.CreateWindow(new WindowOptions()).Error.Kind);
                    Assert.Equal(new WindowId(1), Create(new WindowOptions { Surface = WindowSurface.None }, noSurface).Id);
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown case.");
        }
    }

    public static TheoryData<string> Changes() =>
    [
        "size", "pixel size", "display scale", "pixel size at scale", "unchanged size", "unchanged pixel size",
        "unchanged display scale", "minimise", "restore minimised", "maximise",
        "restore maximised", "minimise maximised", "minimised to maximised", "hide", "show", "focus",
        "unfocus", "mouse enter", "mouse leave", "occlude", "expose", "unchanged", "every flag", "every flag off",
    ];

    [Theory]
    [MemberData(nameof(Changes))]
    public void Setters_EnqueueEvents(string change)
    {
        FakePlatformWindow first = Create();
        FakePlatformWindow window = Create(new WindowOptions { ContentSize = new WindowSize(640, 480) });
        if (StateRow(change) is { } row)
        {
            window.ChangeState(row.Start);
            _ = _platform.PumpEvents();
            _platform.Clock.Advance(TimeSpan.FromTicks(42));
            window.ChangeState(row.Next);
            Assert.Equal(row.Next, window.State);
            Assert.Equal([.. row.Expected.Select(kind => (kind, window.Id, 42L))], Headers(Pump()));
            Assert.Equal(WindowState.Visible, first.State);
            return;
        }

        _platform.Clock.Advance(TimeSpan.FromTicks(42));
        PlatformEvent pumped;
        switch (change)
        {
            case "size":
                window.ChangeSize(new WindowSize(1024, 0));
                pumped = Assert.Single(Pump());
                Assert.Equal(new WindowSize(1024, 0), pumped.Size);
                Assert.Equal((new WindowSize(1024, 0), new WindowSize(640, 480)), (window.Size, window.PixelSize));
                break;

            case "pixel size":
                window.ChangePixelSize(new WindowSize(0, 0));
                pumped = Assert.Single(Pump());
                Assert.Equal(new WindowSize(0, 0), pumped.Size);
                Assert.Equal((new WindowSize(0, 0), new WindowSize(0, 0), new WindowSize(640, 480)), (window.PixelSize, window.ContentSize, window.Size));
                break;

            case "display scale":
                window.ChangeDisplayScale(2f);
                pumped = Assert.Single(Pump());
                Assert.Equal(2f, pumped.Scale);
                Assert.Equal((2f, new WindowSize(320, 240), new WindowSize(640, 480)), (window.DisplayScale, window.ContentSize, window.PixelSize));
                break;

            case "pixel size at scale":
                window.ChangeDisplayScale(2f);
                _ = _platform.PumpEvents();
                window.ChangePixelSize(new WindowSize(5, 9));
                pumped = Assert.Single(Pump());
                Assert.Equal(new WindowSize(5, 9), pumped.Size);

                // 2.5 and 4.5: midpoints round away from zero.
                Assert.Equal(new WindowSize(3, 5), window.ContentSize);
                break;

            case "unchanged size":
                window.ChangeSize(new WindowSize(640, 480));
                pumped = Assert.Single(Pump());
                Assert.Equal((new WindowSize(640, 480), new WindowSize(640, 480)), (pumped.Size, window.Size));
                break;

            case "unchanged pixel size":
                window.ChangePixelSize(new WindowSize(640, 480));
                pumped = Assert.Single(Pump());
                Assert.Equal((new WindowSize(640, 480), new WindowSize(640, 480), new WindowSize(640, 480)), (pumped.Size, window.PixelSize, window.ContentSize));
                break;

            case "unchanged display scale":
                window.ChangeDisplayScale(1f);
                pumped = Assert.Single(Pump());
                Assert.Equal((1f, 1f, new WindowSize(640, 480)), (pumped.Scale, window.DisplayScale, window.ContentSize));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change.");
        }

        PlatformEventKind kind = change switch
        {
            "size" or "unchanged size" => PlatformEventKind.WindowResized,
            "display scale" or "unchanged display scale" => PlatformEventKind.WindowDisplayScaleChanged,
            _ => PlatformEventKind.WindowPixelSizeChanged,
        };
        Assert.Equal(new PlatformEventHeader(kind, window.Id, 42), pumped.Header);
    }

    [Fact]
    public void RequestClose_EnqueuesCloseRequest()
    {
        _ = Create();
        FakePlatformWindow window = Create();
        _platform.Clock.Advance(TimeSpan.FromTicks(7));

        window.RequestClose();

        Assert.Equal([(PlatformEventKind.WindowCloseRequested, new WindowId(2), 7L)], Headers(Pump()));
    }

    public static TheoryData<string> InvalidChanges() =>
    [
        "negative width", "negative height", "negative pixel width", "negative pixel height", "zero scale",
        "negative scale", "NaN scale", "infinite scale", "undefined state bit", "sign bit state",
    ];

    [Theory]
    [MemberData(nameof(InvalidChanges))]
    public void Changes_InvalidArgument_ThrowAndChangeNothing(string change)
    {
        FakePlatformWindow window = Create();
        (Action Act, string Parameter) row = change switch
        {
            "negative width" => (() => window.ChangeSize(new WindowSize(-1, 0)), "size"),
            "negative height" => (() => window.ChangeSize(new WindowSize(0, -1)), "size"),
            "negative pixel width" => (() => window.ChangePixelSize(new WindowSize(-1, 0)), "pixelSize"),
            "negative pixel height" => (() => window.ChangePixelSize(new WindowSize(0, -1)), "pixelSize"),
            "zero scale" => (() => window.ChangeDisplayScale(0f), "displayScale"),
            "negative scale" => (() => window.ChangeDisplayScale(-1f), "displayScale"),
            "NaN scale" => (() => window.ChangeDisplayScale(float.NaN), "displayScale"),
            "infinite scale" => (() => window.ChangeDisplayScale(float.PositiveInfinity), "displayScale"),
            "undefined state bit" => (() => window.ChangeState((WindowState)64), "state"),
            "sign bit state" => (() => window.ChangeState((WindowState)int.MinValue), "state"),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change."),
        };

        Assert.Equal(row.Parameter, Assert.Throws<ArgumentOutOfRangeException>(row.Act).ParamName);

        AssertUnchanged(window);
    }

    [Fact]
    public void ChangeState_MinimizedAndMaximized_ThrowsAndChangesNothing()
    {
        FakePlatformWindow window = Create();

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => window.ChangeState(WindowState.Visible | WindowState.Minimized | WindowState.Maximized));

        Assert.Equal("state", exception.ParamName);
        AssertUnchanged(window);
    }

    public static TheoryData<string> QueueFullChanges() => ["size", "pixel size", "display scale", "state", "close"];

    [Theory]
    [MemberData(nameof(QueueFullChanges))]
    public void Changes_QueueFull_ThrowAndChangeNothing(string change)
    {
        FakePlatformWindow window = Create();
        (Action act, PlatformEventKind[] kinds) = QueueChange(window, change);

        // One slot too few: a change with several events must take none of them.
        int queued = FakePlatform.PendingEventCapacity - (kinds.Length - 1);
        Fill(queued);

        Assert.Throws<InvalidOperationException>(act);

        Assert.Equal(queued, Pump().Length);
        AssertUnchanged(window);
    }

    [Theory]
    [MemberData(nameof(QueueFullChanges))]
    public void Changes_QueueExactlyFits_Succeed(string change)
    {
        FakePlatformWindow window = Create();
        (Action act, PlatformEventKind[] kinds) = QueueChange(window, change);
        int queued = FakePlatform.PendingEventCapacity - kinds.Length;
        Fill(queued);

        act();

        (WindowSize, WindowSize, float, WindowState) expected = change switch
        {
            "size" => (new WindowSize(1, 1), new WindowSize(1280, 720), 1f, WindowState.Visible),
            "pixel size" => (new WindowSize(1280, 720), new WindowSize(1, 1), 1f, WindowState.Visible),
            "display scale" => (new WindowSize(1280, 720), new WindowSize(1280, 720), 2f, WindowState.Visible),
            "state" => (new WindowSize(1280, 720), new WindowSize(1280, 720), 1f, EveryFlag),
            _ => (new WindowSize(1280, 720), new WindowSize(1280, 720), 1f, WindowState.Visible),
        };
        Assert.Equal(expected, (window.Size, window.PixelSize, window.DisplayScale, window.State));
        PlatformEvent[] pumped = Pump();
        Assert.Equal(FakePlatform.PendingEventCapacity, pumped.Length);
        Assert.All(pumped[..queued], platformEvent => Assert.Equal(PlatformEventKind.QuitRequested, platformEvent.Kind));
        Assert.Equal([.. kinds.Select(kind => (kind, window.Id, 0L))], Headers(pumped[queued..]));
    }

    [Fact]
    public void WindowCalls_Recorded()
    {
        FakePlatformWindow window = Create();
        DisplayMode mode = FakePlatformOptions.DefaultDisplay.CurrentMode;

        Result[] results =
        [
            window.SetTitle("One"), window.SetTitle("Two"), window.SetContentSize(new WindowSize(1, 1)),
            window.SetContentSize(new WindowSize(16384, 16384)), window.SetMode(WindowMode.BorderlessFullscreen),
            window.StartTextInput(), window.SetRelativeMouseMode(true),
        ];
        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal((WindowMode.BorderlessFullscreen, true, true), (window.Mode, window.IsTextInputActive, window.IsRelativeMouseMode));
        Assert.True(window.SetMode(WindowMode.Windowed).IsSuccess);
        Assert.True(window.StopTextInput().IsSuccess);
        Assert.True(window.SetRelativeMouseMode(false).IsSuccess);
        Assert.Equal((WindowMode.Windowed, false, false), (window.Mode, window.IsTextInputActive, window.IsRelativeMouseMode));
        Assert.True(window.SetExclusiveFullscreen(mode).IsSuccess);
        Assert.Equal(WindowMode.ExclusiveFullscreen, window.Mode);
        Assert.Equal(ErrorKind.NotFound, window.SetExclusiveFullscreen(mode with { Display = new DisplayId(9) }).Error.Kind);
        Assert.Equal(ErrorKind.NotFound, window.SetExclusiveFullscreen(mode with { RefreshRate = 30 }).Error.Kind);

        Assert.Equal(["One", "Two"], window.TitleCalls);
        Assert.Equal([new WindowSize(1, 1), new WindowSize(16384, 16384)], window.ContentSizeCalls);
        Assert.Equal([WindowMode.BorderlessFullscreen, WindowMode.Windowed], window.ModeCalls);
        Assert.Equal([mode, mode with { Display = new DisplayId(9) }, mode with { RefreshRate = 30 }], window.ExclusiveFullscreenCalls);
        Assert.Equal([true, false], window.TextInputCalls);
        Assert.Equal([true, false], window.RelativeMouseModeCalls);
        Assert.Equal(new WindowSize(1280, 720), window.ContentSize);
        Assert.Empty(Pump());
    }

    public static TheoryData<string> Setters() =>
    [
        "SetTitle", "SetContentSize", "SetMode", "SetExclusiveFullscreen", "StartTextInput", "StopTextInput", "SetRelativeMouseMode",
    ];

    [Theory]
    [MemberData(nameof(Setters))]
    public void FailNext_FailsThatSetterOnce(string setter)
    {
        FakePlatformWindow window = Create();
        window.FailNext(setter, Scripted);

        // The other setters don't take the script; they also leave every getter a failed call could change set.
        foreach (string other in Setters().Select(row => (string)row.Data).Where(name => name != setter))
        {
            Assert.True(CallSetter(window, other).IsSuccess, other);
        }

        (WindowMode, bool, bool) before = (window.Mode, window.IsTextInputActive, window.IsRelativeMouseMode);
        int recorded = RecordedCount(window);

        Assert.Equal(Scripted, CallSetter(window, setter).Error);

        Assert.Equal(before, (window.Mode, window.IsTextInputActive, window.IsRelativeMouseMode));
        Assert.Equal(recorded + 1, RecordedCount(window));
        Assert.True(CallSetter(window, setter).IsSuccess);
    }

    [Fact]
    public void FailNext_UnknownOrPending_Throws()
    {
        FakePlatformWindow window = Create();

        Assert.Equal("setter", Assert.Throws<ArgumentNullException>(() => window.FailNext(null!, Scripted)).ParamName);
        Assert.Equal("setter", Assert.Throws<ArgumentException>(() => window.FailNext("Dispose", Scripted)).ParamName);
        Assert.Equal("setter", Assert.Throws<ArgumentException>(() => window.FailNext("settitle", Scripted)).ParamName);
        window.FailNext("SetTitle", Scripted);
        Assert.Throws<InvalidOperationException>(() => window.FailNext("SetTitle", Scripted));
        window.FailNext("SetMode", Scripted);
        Assert.Equal(Scripted, window.SetTitle("x").Error);
        window.FailNext("SetTitle", Scripted);
    }

    public static TheoryData<string> InvalidSetterCalls() =>
    [
        "null title", "zero content width", "zero content height", "content width above max", "content height above max",
        "exclusive mode", "negative mode", "mode above last", "fullscreen mode of no display",
    ];

    [Theory]
    [MemberData(nameof(InvalidSetterCalls))]
    public void Setters_InvalidArgument_ThrowBeforeAnyEffect(string call)
    {
        FakePlatformWindow window = Create();
        (string Setter, Action Act, Type Exception, string Parameter) row = call switch
        {
            "null title" => ("SetTitle", () => window.SetTitle(null!), typeof(ArgumentNullException), "title"),
            "zero content width" => ("SetContentSize", () => window.SetContentSize(new WindowSize(0, 1)), typeof(ArgumentOutOfRangeException), "contentSize"),
            "zero content height" => ("SetContentSize", () => window.SetContentSize(new WindowSize(1, 0)), typeof(ArgumentOutOfRangeException), "contentSize"),
            "content width above max" => ("SetContentSize", () => window.SetContentSize(new WindowSize(16385, 1)), typeof(ArgumentOutOfRangeException), "contentSize"),
            "content height above max" => ("SetContentSize", () => window.SetContentSize(new WindowSize(1, 16385)), typeof(ArgumentOutOfRangeException), "contentSize"),
            "exclusive mode" => ("SetMode", () => window.SetMode(WindowMode.ExclusiveFullscreen), typeof(ArgumentException), "mode"),
            "negative mode" => ("SetMode", () => window.SetMode((WindowMode)(-1)), typeof(ArgumentOutOfRangeException), "mode"),
            "mode above last" => ("SetMode", () => window.SetMode((WindowMode)3), typeof(ArgumentOutOfRangeException), "mode"),
            "fullscreen mode of no display" => ("SetExclusiveFullscreen", () => window.SetExclusiveFullscreen(default), typeof(ArgumentException), "mode"),
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "Unknown call."),
        };
        window.FailNext(row.Setter, Scripted);

        Assert.Equal(row.Parameter, Assert.IsAssignableFrom<ArgumentException>(Assert.Throws(row.Exception, row.Act)).ParamName);

        Assert.Equal(0, RecordedCount(window));
        Assert.Equal(Scripted, CallSetter(window, row.Setter).Error);
    }

    [Fact]
    public void Dispose_Twice_Safe()
    {
        FakePlatformWindow window = Create();
        FakePlatformWindow other = Create();

        window.Dispose();
        window.Dispose();

        Assert.True(window.IsDisposed);
        Assert.False(other.IsDisposed);
        Assert.Equal([window, other], _platform.Windows);
        Assert.Equal(new WindowId(3), Create().Id);
    }

    [Fact]
    public void PlatformDispose_DisposesEveryLiveWindow()
    {
        FakePlatform platform = Platform(new FakePlatformOptions { Headless = HeadlessMode.None });
        FakePlatformWindow first = Create(null, platform);
        FakePlatformWindow second = Create(null, platform);
        FakePlatformWindow third = Create(null, platform);
        second.Dispose();

        platform.Dispose();

        Assert.Equal((true, true, true), (first.IsDisposed, second.IsDisposed, third.IsDisposed));
    }

    public static TheoryData<string> Members() =>
    [
        "Options", "Id", "Size", "PixelSize", "ContentSize", "PixelDensity", "DisplayScale", "State", "Mode", "Display",
        "IsTextInputActive", "IsRelativeMouseMode", "VulkanSurface", "IWindow.VulkanSurface", "TitleCalls",
        "ContentSizeCalls", "ModeCalls", "ExclusiveFullscreenCalls", "TextInputCalls", "RelativeMouseModeCalls",
        "FailNext", "ChangeSize", "ChangePixelSize", "ChangeDisplayScale", "ChangeState", "RequestClose", "SetTitle",
        "SetContentSize", "SetMode", "SetExclusiveFullscreen", "StartTextInput", "StopTextInput", "SetRelativeMouseMode",
    ];

    [Fact]
    public void Members_EveryPublicMemberHasARow()
    {
        IEnumerable<string> declared = typeof(FakePlatformWindow)
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(member => member is PropertyInfo || member is MethodInfo { IsSpecialName: false })
            .Select(member => member.Name)
            .Where(name => name is not "Dispose" and not "IsDisposed")
            .Append("IWindow.VulkanSurface");

        Assert.Equal(declared.Order(StringComparer.Ordinal), Members().Select(row => (string)row.Data).Order(StringComparer.Ordinal));
    }

    public static TheoryData<string> SurfaceMembers() =>
        ["Surface.RequiredInstanceExtensionCount", "Surface.GetRequiredInstanceExtension", "Surface.CreateVulkanSurface"];

    [Theory]
    [MemberData(nameof(Members))]
    [MemberData(nameof(SurfaceMembers))]
    public void AfterDispose_Throws(string member)
    {
        FakePlatformWindow window = Create();
        FakeSurfaceSource surface = window.VulkanSurface!;
        window.Dispose();

        Assert.Throws<ObjectDisposedException>(() => Call(window, surface, member));
    }

    public static TheoryData<string> MainThreadMembers() =>
        [.. Members().Select(row => (string)row.Data).Append("Dispose").Append("Surface.CreateVulkanSurface")];

    [Theory]
    [MemberData(nameof(MainThreadMembers))]
    public void OtherThread_Disposed_ThrowsWrongThread(string member)
    {
        FakePlatformWindow window = Create();
        FakeSurfaceSource surface = window.VulkanSurface!;
        window.Dispose();

        Exception? caught = OnOtherThread(() => Call(window, surface, member));

        WrongThreadException exception = Assert.IsType<WrongThreadException>(caught);
        Assert.Equal(member.Replace("IWindow.", string.Empty, StringComparison.Ordinal).Replace("Surface.", string.Empty, StringComparison.Ordinal), exception.ApiName);
        Assert.Equal(Environment.CurrentManagedThreadId, exception.ExpectedThreadId);
    }

    [Fact]
    public void AnyThreadMembers_WorkOnOtherThread()
    {
        FakePlatformWindow window = Create();
        FakeSurfaceSource surface = window.VulkanSurface!;
        (int Count, string Name, bool Disposed) read = default;

        Assert.Null(OnOtherThread(() => read = (surface.RequiredInstanceExtensionCount, System.Text.Encoding.UTF8.GetString(surface.GetRequiredInstanceExtension(0)), window.IsDisposed)));
        window.Dispose();

        Assert.Equal((1, "VK_BRUTALENGINE_fake_surface", false), read);
        Assert.Null(OnOtherThread(() => Assert.True(window.IsDisposed)));
        Assert.IsType<ObjectDisposedException>(OnOtherThread(() => _ = surface.RequiredInstanceExtensionCount));
    }

    [Fact]
    public void SurfaceSource_DistinctValues()
    {
        FakeSurfaceSource first = Create().VulkanSurface!;
        FakeSurfaceSource second = Create().VulkanSurface!;

        long[] values = [first.CreateVulkanSurface(5).Value, first.CreateVulkanSurface(5).Value, second.CreateVulkanSurface(5).Value];

        Assert.Equal([0x1_0000_0001L, 0x1_0000_0002L, 0x2_0000_0001L], values);
        Assert.Equal(1, first.RequiredInstanceExtensionCount);
        Assert.True(first.GetRequiredInstanceExtension(0).SequenceEqual("VK_BRUTALENGINE_fake_surface"u8));
        Assert.True(FakeSurfaceSource.ExtensionName.SequenceEqual("VK_BRUTALENGINE_fake_surface"u8));
    }

    [Fact]
    public void SurfaceSource_Misuse_Throws()
    {
        FakeSurfaceSource surface = Create().VulkanSurface!;

        Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => surface.GetRequiredInstanceExtension(-1)).ParamName);
        Assert.Equal("index", Assert.Throws<ArgumentOutOfRangeException>(() => surface.GetRequiredInstanceExtension(1)).ParamName);
        Assert.Equal("instance", Assert.Throws<ArgumentException>(() => surface.CreateVulkanSurface(0)).ParamName);
        Assert.Equal(0x1_0000_0001L, (long)surface.CreateVulkanSurface(-1).Value);
    }

    // A change of each kind, with the events it queues on a new window.
    private static (Action Act, PlatformEventKind[] Kinds) QueueChange(FakePlatformWindow window, string change) => change switch
    {
        "size" => (() => window.ChangeSize(new WindowSize(1, 1)), [PlatformEventKind.WindowResized]),
        "pixel size" => (() => window.ChangePixelSize(new WindowSize(1, 1)), [PlatformEventKind.WindowPixelSizeChanged]),
        "display scale" => (() => window.ChangeDisplayScale(2f), [PlatformEventKind.WindowDisplayScaleChanged]),
        "state" => (() => window.ChangeState(EveryFlag),
        [
            PlatformEventKind.WindowMaximized, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowMouseEntered,
            PlatformEventKind.WindowOccluded,
        ]),
        "close" => (window.RequestClose, [PlatformEventKind.WindowCloseRequested]),
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change."),
    };

    private static (WindowState Start, WindowState Next, PlatformEventKind[] Expected)? StateRow(string change) => change switch
    {
        "minimise" => (WindowState.Visible, WindowState.Visible | WindowState.Minimized, [PlatformEventKind.WindowMinimized]),
        "restore minimised" => (WindowState.Visible | WindowState.Minimized, WindowState.Visible, [PlatformEventKind.WindowRestored]),
        "maximise" => (WindowState.Visible, WindowState.Visible | WindowState.Maximized, [PlatformEventKind.WindowMaximized]),
        "restore maximised" => (WindowState.Visible | WindowState.Maximized, WindowState.Visible, [PlatformEventKind.WindowRestored]),
        "minimise maximised" => (WindowState.Maximized, WindowState.Minimized, [PlatformEventKind.WindowMinimized]),
        "minimised to maximised" => (WindowState.Minimized, WindowState.Maximized, [PlatformEventKind.WindowMaximized]),
        "hide" => (WindowState.Visible, WindowState.None, [PlatformEventKind.WindowHidden]),
        "show" => (WindowState.None, WindowState.Visible, [PlatformEventKind.WindowShown]),
        "focus" => (WindowState.Visible, WindowState.Visible | WindowState.InputFocus, [PlatformEventKind.WindowFocusGained]),
        "unfocus" => (WindowState.InputFocus, WindowState.None, [PlatformEventKind.WindowFocusLost]),
        "mouse enter" => (WindowState.Visible, WindowState.Visible | WindowState.MouseFocus, [PlatformEventKind.WindowMouseEntered]),
        "mouse leave" => (WindowState.MouseFocus, WindowState.None, [PlatformEventKind.WindowMouseLeft]),
        "occlude" => (WindowState.Visible, WindowState.Visible | WindowState.Occluded, [PlatformEventKind.WindowOccluded]),
        "expose" => (WindowState.Occluded, WindowState.None, [PlatformEventKind.WindowExposed]),
        "unchanged" => (WindowState.Visible | WindowState.InputFocus, WindowState.Visible | WindowState.InputFocus, []),
        "every flag" => (WindowState.None, EveryFlag,
        [
            PlatformEventKind.WindowShown, PlatformEventKind.WindowMaximized, PlatformEventKind.WindowFocusGained,
            PlatformEventKind.WindowMouseEntered, PlatformEventKind.WindowOccluded,
        ]),
        "every flag off" => (EveryFlag, WindowState.None,
        [
            PlatformEventKind.WindowHidden, PlatformEventKind.WindowRestored, PlatformEventKind.WindowFocusLost,
            PlatformEventKind.WindowMouseLeft, PlatformEventKind.WindowExposed,
        ]),
        _ => null,
    };

    private static (WindowOptions? Options, Type Exception)? InvalidOptions(string name) => name switch
    {
        "null options" => (null, typeof(ArgumentNullException)),
        "null title" => (new WindowOptions { Title = null! }, typeof(ArgumentException)),
        "zero width" => (new WindowOptions { ContentSize = new WindowSize(0, 1) }, typeof(ArgumentOutOfRangeException)),
        "zero height" => (new WindowOptions { ContentSize = new WindowSize(1, 0) }, typeof(ArgumentOutOfRangeException)),
        "width above max" => (new WindowOptions { ContentSize = new WindowSize(16385, 1) }, typeof(ArgumentOutOfRangeException)),
        "height above max" => (new WindowOptions { ContentSize = new WindowSize(1, 16385) }, typeof(ArgumentOutOfRangeException)),
        "exclusive mode" => (new WindowOptions { Mode = WindowMode.ExclusiveFullscreen }, typeof(ArgumentException)),
        "negative mode" => (new WindowOptions { Mode = (WindowMode)(-1) }, typeof(ArgumentOutOfRangeException)),
        "mode above last" => (new WindowOptions { Mode = (WindowMode)3 }, typeof(ArgumentOutOfRangeException)),
        "negative surface" => (new WindowOptions { Surface = (WindowSurface)(-1) }, typeof(ArgumentOutOfRangeException)),
        "surface above last" => (new WindowOptions { Surface = (WindowSurface)2 }, typeof(ArgumentOutOfRangeException)),
        "default display" => (new WindowOptions { Display = default(DisplayId) }, typeof(ArgumentException)),
        _ => null,
    };

    private static Result CallSetter(FakePlatformWindow window, string setter) => setter switch
    {
        "SetTitle" => window.SetTitle("Title"),
        "SetContentSize" => window.SetContentSize(new WindowSize(800, 600)),
        "SetMode" => window.SetMode(WindowMode.BorderlessFullscreen),
        "SetExclusiveFullscreen" => window.SetExclusiveFullscreen(FakePlatformOptions.DefaultDisplay.CurrentMode),
        "StartTextInput" => window.StartTextInput(),
        "StopTextInput" => window.StopTextInput(),
        "SetRelativeMouseMode" => window.SetRelativeMouseMode(true),
        _ => throw new ArgumentOutOfRangeException(nameof(setter), setter, "Unknown setter."),
    };

    private static int RecordedCount(FakePlatformWindow window) => window.TitleCalls.Count + window.ContentSizeCalls.Count
        + window.ModeCalls.Count + window.ExclusiveFullscreenCalls.Count + window.TextInputCalls.Count + window.RelativeMouseModeCalls.Count;

    private static void Call(FakePlatformWindow window, FakeSurfaceSource surface, string member)
    {
        IWindow contract = window;
        Action call = member switch
        {
            "Options" => () => _ = window.Options,
            "Id" => () => _ = window.Id,
            "Size" => () => _ = window.Size,
            "PixelSize" => () => _ = window.PixelSize,
            "ContentSize" => () => _ = window.ContentSize,
            "PixelDensity" => () => _ = window.PixelDensity,
            "DisplayScale" => () => _ = window.DisplayScale,
            "State" => () => _ = window.State,
            "Mode" => () => _ = window.Mode,
            "Display" => () => _ = window.Display,
            "IsTextInputActive" => () => _ = window.IsTextInputActive,
            "IsRelativeMouseMode" => () => _ = window.IsRelativeMouseMode,
            "VulkanSurface" => () => _ = window.VulkanSurface,
            "IWindow.VulkanSurface" => () => _ = contract.VulkanSurface,
            "TitleCalls" => () => _ = window.TitleCalls,
            "ContentSizeCalls" => () => _ = window.ContentSizeCalls,
            "ModeCalls" => () => _ = window.ModeCalls,
            "ExclusiveFullscreenCalls" => () => _ = window.ExclusiveFullscreenCalls,
            "TextInputCalls" => () => _ = window.TextInputCalls,
            "RelativeMouseModeCalls" => () => _ = window.RelativeMouseModeCalls,
            "FailNext" => () => window.FailNext("SetTitle", Scripted),
            "ChangeSize" => () => window.ChangeSize(new WindowSize(1, 1)),
            "ChangePixelSize" => () => window.ChangePixelSize(new WindowSize(1, 1)),
            "ChangeDisplayScale" => () => window.ChangeDisplayScale(2f),
            "ChangeState" => () => window.ChangeState(WindowState.Minimized),
            "RequestClose" => window.RequestClose,
            "Dispose" => window.Dispose,
            "Surface.RequiredInstanceExtensionCount" => () => _ = surface.RequiredInstanceExtensionCount,
            "Surface.GetRequiredInstanceExtension" => () => _ = surface.GetRequiredInstanceExtension(0).Length,
            "Surface.CreateVulkanSurface" => () => _ = surface.CreateVulkanSurface(5),
            _ => () => _ = CallSetter(window, member),
        };
        call();
    }

    // Runs the action on a new thread and returns what it threw; bounded, so a hang fails the test instead of the run.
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

    private static List<(PlatformEventKind Kind, WindowId Window, long Timestamp)> Headers(PlatformEvent[] events) =>
        [.. events.Select(platformEvent => (platformEvent.Kind, platformEvent.Window, platformEvent.Timestamp))];

    private static DisplayInfo Second() => new()
    {
        Id = new DisplayId(7),
        Name = "Second",
        Bounds = new DisplayRect(1920, 0, 2560, 1440),
        UsableBounds = new DisplayRect(1920, 0, 2560, 1400),
        ContentScale = 1.5f,
        CurrentMode = new DisplayMode { Display = new DisplayId(7), Width = 2560, Height = 1440, PixelDensity = 1, RefreshRate = 144 },
    };

    private void AssertUnchanged(FakePlatformWindow window)
    {
        Assert.Equal((new WindowSize(1280, 720), new WindowSize(1280, 720), new WindowSize(1280, 720)), (window.Size, window.PixelSize, window.ContentSize));
        Assert.Equal((1f, WindowState.Visible), (window.DisplayScale, window.State));
        Assert.DoesNotContain(Pump(), platformEvent => platformEvent.Window == window.Id);
    }

    private void Fill(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 0)));
        }
    }

    private PlatformEvent[] Pump() => _platform.PumpEvents().Events.ToArray();

    private FakePlatformWindow Create(WindowOptions? options = null, FakePlatform? platform = null) =>
        Assert.IsType<FakePlatformWindow>((platform ?? _platform).CreateWindow(options ?? new WindowOptions()).Value);

    private FakePlatform Platform(FakePlatformOptions options) => new(options with { TemporaryRoot = _root.FullName });
}
