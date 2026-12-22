using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

/// <summary>
/// A <see cref="FakePlatform"/> that journals the calls the host's lifecycle and loop make (user data, pump, wait,
/// dispose), and can report a scripted user data directory.
/// </summary>
internal sealed class RecordingPlatform(FakePlatform inner, HostHarness harness) : IPlatform
{
    public FakePlatform Inner { get; } = inner;

    /// <summary>When set, <see cref="GetUserDataDirectory"/> returns this path instead of the fake's directory.</summary>
    public string? UserDataDirectory { get; set; }

    public string BackendName => Inner.BackendName;

    public string VideoDriver => Inner.VideoDriver;

    public HeadlessMode Headless => Inner.Headless;

    public TimeProvider Clock => Inner.Clock;

    public string BaseDirectory => Inner.BaseDirectory;

    public PlatformEventBatch Events => Inner.Events;

    public IReadOnlyList<DisplayInfo> Displays => Inner.Displays;

    public IReadOnlyList<GamepadInfo> Gamepads => Inner.Gamepads;

    public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => Inner.RumbleGamepad(gamepad, rumble);

    public Result<string> GetUserDataDirectory()
    {
        harness.Journal.Add("user data");
        Result<string> directory = Inner.GetUserDataDirectory();
        return UserDataDirectory is null || directory.IsFailure ? directory : UserDataDirectory;
    }

    public PlatformEventBatch PumpEvents()
    {
        harness.Journal.Add("pump");
        return Inner.PumpEvents();
    }

    public bool WaitForEvents(TimeSpan timeout)
    {
        harness.Journal.Add($"wait {timeout.Ticks}");
        return Inner.WaitForEvents(timeout);
    }

    public void Dispose()
    {
        harness.Journal.Add($"dispose platform, world {harness.WorldState()}, logger {harness.LoggerState()}");
        Inner.Dispose();
    }

    public Result<IWindow> CreateWindow(WindowOptions options) => throw Unexpected();

    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => throw Unexpected();

    public Result<string> GetClipboardText() => throw Unexpected();

    public Result SetClipboardText(string text) => throw Unexpected();

    public Result SetCursor(SystemCursor cursor) => throw Unexpected();

    public Result SetCursorVisible(bool visible) => throw Unexpected();

    public Result ShowMessageBox(MessageBoxRequest request) => throw Unexpected();

    // A run without a surface never makes these calls.
    private static InvalidOperationException Unexpected() => new("The host called a platform member it has no use for.");
}
