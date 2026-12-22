using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Tests.Clipboard;

/// <summary>
/// An <see cref="IPlatform"/> that forwards every member to another, except that its clipboard and cursor calls can be
/// made to fail with <see cref="ErrorKind.Native"/> or, for the clipboard, to throw. Doesn't own the inner platform.
/// </summary>
internal sealed class ScriptedPlatform(IPlatform inner) : IPlatform
{
    private static readonly EngineError _refused = new(ErrorKind.Native, "the OS refused");

    /// <summary>When set, the clipboard calls return a failure without reaching the inner platform.</summary>
    public bool FailClipboard { get; set; }

    /// <summary>When set, the clipboard calls throw this, without reaching the inner platform.</summary>
    public Exception? ThrowFromClipboard { get; set; }

    /// <summary>When set, the cursor calls return a failure without reaching the inner platform.</summary>
    public bool FailCursor { get; set; }

    /// <summary>The clipboard and cursor calls refused or thrown from, by member name, in order.</summary>
    public List<string> Refused { get; } = [];

    public string BackendName => inner.BackendName;

    public string VideoDriver => inner.VideoDriver;

    public HeadlessMode Headless => inner.Headless;

    public TimeProvider Clock => inner.Clock;

    public string BaseDirectory => inner.BaseDirectory;

    public PlatformEventBatch Events => inner.Events;

    public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

    public IReadOnlyList<GamepadInfo> Gamepads => inner.Gamepads;

    public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => inner.RumbleGamepad(gamepad, rumble);

    public Result<string> GetUserDataDirectory() => inner.GetUserDataDirectory();

    public Result<IWindow> CreateWindow(WindowOptions options) => inner.CreateWindow(options);

    public PlatformEventBatch PumpEvents() => inner.PumpEvents();

    public bool WaitForEvents(TimeSpan timeout) => inner.WaitForEvents(timeout);

    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => inner.GetFullscreenModes(display);

    public Result<string> GetClipboardText() => Clipboard(nameof(GetClipboardText)) ? _refused : inner.GetClipboardText();

    public Result SetClipboardText(string text) => Clipboard(nameof(SetClipboardText)) ? _refused : inner.SetClipboardText(text);

    public Result SetCursor(SystemCursor cursor) => Cursor(nameof(SetCursor)) ? _refused : inner.SetCursor(cursor);

    public Result SetCursorVisible(bool visible) => Cursor(nameof(SetCursorVisible)) ? _refused : inner.SetCursorVisible(visible);

    public Result ShowMessageBox(MessageBoxRequest request) => inner.ShowMessageBox(request);

    /// <summary>Does nothing: the inner platform belongs to the fixture.</summary>
    public void Dispose()
    {
    }

    private bool Clipboard(string call)
    {
        if (ThrowFromClipboard is not null)
        {
            Refused.Add(call);
            throw ThrowFromClipboard;
        }

        return Refuse(FailClipboard, call);
    }

    private bool Cursor(string call) => Refuse(FailCursor, call);

    private bool Refuse(bool fail, string call)
    {
        if (fail)
        {
            Refused.Add(call);
        }

        return fail;
    }
}
