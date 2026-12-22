using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// An <see cref="IPlatform"/> without SDL for tests: events the test enqueues, <see cref="FakePlatformWindow"/>s whose changes the
/// test scripts, a <see cref="ManualTimeProvider"/> clock, fresh temporary directories, scripted displays and gamepads,
/// and clipboard, cursor, rumble and message-box calls recorded instead of reaching the OS.
/// </summary>
/// <remarks>
/// <para>
/// <b>Identity.</b> <see cref="BackendName"/> is <c>Fake</c>, <see cref="VideoDriver"/> is <c>fake</c>, and
/// <see cref="Headless"/> is <see cref="FakePlatformOptions.Headless"/>. The fake only reports it, except where the
/// platform contract makes it matter: <see cref="HeadlessMode.NoSurface"/> refuses Vulkan windows, and every headless
/// mode refuses message boxes.
/// </para>
/// <para>
/// <b>Windows.</b> <see cref="CreateWindow"/> returns <see cref="FakePlatformWindow"/>s, listed in <see cref="Windows"/>, whose
/// sizes and states the test changes and whose surface source only a fake graphics backend accepts.
/// <see cref="Dispose"/> disposes every window the host forgot, as the real platform does.
/// </para>
/// <para>
/// <b>Time.</b> Nothing waits for real time. <see cref="PumpEvents"/> advances <see cref="Clock"/> by
/// <see cref="PumpAdvance"/>, and <see cref="WaitForEvents"/> with nothing pending advances it by the timeout and returns
/// at once.
/// </para>
/// <para>
/// <b>Directories.</b> <see cref="BaseDirectory"/> and the user data directory are created, empty, in a fresh folder
/// under <see cref="FakePlatformOptions.TemporaryRoot"/> when the platform is created; <see cref="Dispose"/> deletes that
/// folder with everything in it.
/// </para>
/// <para>
/// <b>Threads and disposal</b> follow <see cref="IPlatform"/>: the thread that creates the platform is its main thread,
/// every member except the five immutable ones throws <see cref="WrongThreadException"/> on any other thread, and every
/// member except <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the platform is disposed. The
/// thread is checked first, as the real backend does: on another thread a disposed platform still throws
/// <see cref="WrongThreadException"/>, <see cref="Dispose"/> included. The test-only members (<see cref="Enqueue"/>, the
/// scripts and the recorded calls) are main thread only too.
/// </para>
/// </remarks>
public sealed class FakePlatform : IPlatform
{
    /// <summary>How many events can be pending at once: enqueueing one more throws.</summary>
    public const int PendingEventCapacity = 1024;

    /// <summary>How many bytes of text the pending events can hold at once; longer text is cut, as the buffer cuts it.</summary>
    public const int PendingTextCapacityBytes = 65536;

    private readonly ThreadAffinity _owner;
    private readonly string _folder;
    private readonly string _userDataDirectory;
    private readonly ReadOnlyCollection<DisplayInfo> _displays;
    private readonly List<MessageBoxRequest> _messageBoxes = [];
    private readonly List<string> _clipboardWrites = [];
    private readonly List<SystemCursor> _cursorCalls = [];
    private readonly List<bool> _cursorVisibleCalls = [];
    private readonly List<FakePlatformWindow> _windows = [];
    private readonly List<(GamepadId Gamepad, GamepadRumble Rumble)> _rumbles = [];
    private IReadOnlyList<GamepadInfo> _gamepads = [];
    private PlatformEventBuffer _pending = new(PendingEventCapacity, PendingTextCapacityBytes);
    private PlatformEventBuffer _current = new(PendingEventCapacity, PendingTextCapacityBytes);
    private TimeSpan _pumpAdvance;
    private string _clipboard = string.Empty;
    private EngineError? _userDataFailure;
    private EngineError? _messageBoxFailure;
    private EngineError? _createWindowFailure;
    private volatile bool _disposed;

    /// <summary>Creates the platform and its directories; the calling thread becomes its main thread.</summary>
    /// <param name="options">What it reports and where its directories go.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="options"/>' headless mode isn't a <see cref="HeadlessMode"/> value.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/>' temporary root is empty or relative, or its display list or one of its entries is
    /// <see langword="null"/>.
    /// </exception>
    /// <exception cref="IOException">
    /// The directories can't be created. Nothing is left behind: the checks above run before anything is created, and the
    /// fresh folder is deleted again if one of its directories can't be created.
    /// </exception>
    public FakePlatform(FakePlatformOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if ((uint)options.Headless > (uint)HeadlessMode.NoSurface)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Headless, "Headless isn't a HeadlessMode value.");
        }

        if (options.TemporaryRoot is not null && !Path.IsPathFullyQualified(options.TemporaryRoot))
        {
            throw new ArgumentException("TemporaryRoot must be an absolute path.", nameof(options));
        }

        DisplayInfo[] displays = options.Displays is null
            ? throw new ArgumentException("Displays must not be null.", nameof(options))
            : [.. options.Displays];
        if (Array.IndexOf(displays, null) >= 0)
        {
            throw new ArgumentException("Displays must not contain null.", nameof(options));
        }

        _owner = ThreadAffinity.CurrentThread();
        _displays = Array.AsReadOnly(displays);
        Headless = options.Headless;
        _folder = Path.Join(options.TemporaryRoot ?? Path.GetTempPath(), "FakePlatform-" + Guid.NewGuid().ToString("N"));
        try
        {
            BaseDirectory = Directory.CreateDirectory(Path.Join(_folder, "base")).FullName;
            _userDataDirectory = Directory.CreateDirectory(Path.Join(_folder, "user")).FullName;
        }
        catch
        {
            // The base directory may already exist: remove the fresh folder, so a failed creation leaves nothing behind.
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }

            throw;
        }
    }

    /// <inheritdoc/>
    public string BackendName => Immutable("Fake");

    /// <inheritdoc/>
    public string VideoDriver => Immutable("fake");

    /// <inheritdoc/>
    public HeadlessMode Headless
    {
        get => Immutable(field);
    }

    /// <summary>
    /// The platform's clock, as a <see cref="ManualTimeProvider"/> the test advances. Reading this property is safe on
    /// any thread (it always returns the same instance); the clock itself isn't thread-safe, so advance and read it on the
    /// test's thread.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    public ManualTimeProvider Clock
    {
        get => Immutable(field);
    } = new();

    /// <inheritdoc/>
    TimeProvider IPlatform.Clock => Clock;

    /// <summary>The fresh, absolute application directory; deleted at <see cref="Dispose"/>. Any thread.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    public string BaseDirectory
    {
        get => Immutable(field);
    }

    /// <inheritdoc/>
    public PlatformEventBatch Events
    {
        get
        {
            Check(nameof(Events));
            return _current.AsBatch();
        }
    }

    /// <summary>The displays from <see cref="FakePlatformOptions.Displays"/>: the same list on every read.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<DisplayInfo> Displays => Checked(_displays, nameof(Displays));

    /// <summary>The gamepads of the last <see cref="SetGamepads"/>, the same list until the next one; empty at first.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<GamepadInfo> Gamepads => Checked(_gamepads, nameof(Gamepads));

    /// <summary>Every rumble <see cref="RumbleGamepad"/> accepted, in call order.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<(GamepadId Gamepad, GamepadRumble Rumble)> Rumbles => Checked(_rumbles.AsReadOnly(), nameof(Rumbles));

    /// <summary>How far each <see cref="PumpEvents"/> advances <see cref="Clock"/>, standing in for frame pacing; zero at first.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public TimeSpan PumpAdvance
    {
        get => Checked(_pumpAdvance, nameof(PumpAdvance));
        set
        {
            Check(nameof(PumpAdvance));
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _pumpAdvance = value;
        }
    }

    /// <summary>Every window <see cref="CreateWindow"/> returned, in creation order, disposed ones included.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<FakePlatformWindow> Windows => Checked(_windows.AsReadOnly(), nameof(Windows));

    /// <summary>Every request <see cref="ShowMessageBox"/> accepted, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<MessageBoxRequest> MessageBoxes => Checked(_messageBoxes.AsReadOnly(), nameof(MessageBoxes));

    /// <summary>Every text <see cref="SetClipboardText"/> received, in call order.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<string> ClipboardWrites => Checked(_clipboardWrites.AsReadOnly(), nameof(ClipboardWrites));

    /// <summary>Every shape <see cref="SetCursor"/> received, in call order.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<SystemCursor> CursorCalls => Checked(_cursorCalls.AsReadOnly(), nameof(CursorCalls));

    /// <summary>Every value <see cref="SetCursorVisible"/> received, in call order.</summary>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<bool> CursorVisibleCalls => Checked(_cursorVisibleCalls.AsReadOnly(), nameof(CursorVisibleCalls));

    /// <summary>Queues an event for the next <see cref="PumpEvents"/>, after the ones already queued.</summary>
    /// <param name="platformEvent">The event, copied. Any kind except <see cref="PlatformEventKind.TextInput"/>.</param>
    /// <exception cref="ArgumentException">It is a text event: use <see cref="EnqueueText"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="PendingEventCapacity"/> events are already queued.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void Enqueue(in PlatformEvent platformEvent)
    {
        Check(nameof(Enqueue));
        _pending.Add(platformEvent);
    }

    /// <summary>Queues a <see cref="PlatformEventKind.TextInput"/> event with its text for the next <see cref="PumpEvents"/>.</summary>
    /// <param name="window">The window the text is for.</param>
    /// <param name="timestamp">The event's timestamp.</param>
    /// <param name="utf8">The text as UTF-8, copied; cut as <see cref="PlatformEventBuffer.AddText"/> cuts it when the pending text space runs out.</param>
    /// <exception cref="ArgumentException"><paramref name="utf8"/> isn't valid UTF-8.</exception>
    /// <exception cref="InvalidOperationException"><see cref="PendingEventCapacity"/> events are already queued.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void EnqueueText(WindowId window, long timestamp, ReadOnlySpan<byte> utf8)
    {
        Check(nameof(EnqueueText));
        _pending.AddText(window, timestamp, utf8);
    }

    /// <summary>
    /// Replaces <see cref="Gamepads"/> at once. The fake adds no event for it, unlike the real platform, whose list
    /// changes in the pump that takes the gamepad's event: enqueue one when the code under test reads it.
    /// </summary>
    /// <param name="gamepads">The gamepads, in the order they were connected; copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="gamepads"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void SetGamepads(IReadOnlyList<GamepadInfo> gamepads)
    {
        Check(nameof(SetGamepads));
        ArgumentNullException.ThrowIfNull(gamepads);
        _gamepads = [.. gamepads];
    }

    /// <summary>Makes the next <see cref="GetUserDataDirectory"/> return an error, once; the call after it succeeds again.</summary>
    /// <param name="error">The error to return, for example <see cref="ErrorKind.Io"/>.</param>
    /// <exception cref="InvalidOperationException">A failure of it is already pending.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void FailNextGetUserDataDirectory(EngineError error)
    {
        Check(nameof(FailNextGetUserDataDirectory));
        Script(ref _userDataFailure, error, nameof(GetUserDataDirectory));
    }

    /// <summary>
    /// Makes the next <see cref="ShowMessageBox"/> that passes its argument checks return an error, once; the call
    /// after it behaves normally again. The failed request is still recorded in <see cref="MessageBoxes"/>.
    /// </summary>
    /// <param name="error">The error to return, for example <see cref="ErrorKind.Native"/>.</param>
    /// <exception cref="InvalidOperationException">A failure of it is already pending.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void FailNextShowMessageBox(EngineError error)
    {
        Check(nameof(FailNextShowMessageBox));
        Script(ref _messageBoxFailure, error, nameof(ShowMessageBox));
    }

    /// <summary>
    /// Makes the next <see cref="CreateWindow"/> that passes its argument checks return an error, once, before any other
    /// failure it could return; the call after it behaves normally again.
    /// </summary>
    /// <param name="error">The error to return, for example <see cref="ErrorKind.Native"/>.</param>
    /// <exception cref="InvalidOperationException">A failure of it is already pending.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void FailNextCreateWindow(EngineError error)
    {
        Check(nameof(FailNextCreateWindow));
        Script(ref _createWindowFailure, error, nameof(CreateWindow));
    }

    /// <summary>Gets the fresh user data directory, or the scripted failure once.</summary>
    /// <returns>The same absolute directory on every call; or the error of <see cref="FailNextGetUserDataDirectory"/>.</returns>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result<string> GetUserDataDirectory()
    {
        Check(nameof(GetUserDataDirectory));
        return Take(ref _userDataFailure, out EngineError error) ? error : _userDataDirectory;
    }

    /// <summary>
    /// Checks the options as the platform contract requires and creates a <see cref="FakePlatformWindow"/> with the next id,
    /// from 1, listed in <see cref="Windows"/>.
    /// </summary>
    /// <param name="options">The window's options; <see cref="WindowOptions.Display"/> <see langword="null"/> for the first primary display, or the first display when none is primary.</param>
    /// <returns>
    /// The window; or the error of <see cref="FailNextCreateWindow"/> once; or <see cref="ErrorKind.Unsupported"/> for a
    /// <see cref="WindowSurface.Vulkan"/> window under <see cref="HeadlessMode.NoSurface"/>; or
    /// <see cref="ErrorKind.NotFound"/> when the display isn't listed, or no display is.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/>' title is <see langword="null"/>, its mode is <see cref="WindowMode.ExclusiveFullscreen"/>,
    /// or its display is <c>default(DisplayId)</c>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A side of <paramref name="options"/>' content size is outside 1 to <see cref="FakePlatformWindow.MaxContentSide"/>, or its
    /// mode or surface isn't a value of its enum.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result<IWindow> CreateWindow(WindowOptions options)
    {
        Check(nameof(CreateWindow));
        ValidateWindowOptions(options);
        if (Take(ref _createWindowFailure, out EngineError error))
        {
            return error;
        }

        if (options.Surface == WindowSurface.Vulkan && Headless == HeadlessMode.NoSurface)
        {
            return new EngineError(ErrorKind.Unsupported, "HeadlessMode.NoSurface has no Vulkan: create the window with WindowSurface.None.");
        }

        DisplayInfo? display = FindDisplay(options.Display);
        if (display is null)
        {
            return new EngineError(ErrorKind.NotFound, "The requested display isn't listed, or no display is.");
        }

        FakePlatformWindow window = new(this, _owner, new WindowId((uint)_windows.Count + 1), display.Id, options);
        _windows.Add(window);
        return new Result<IWindow>(window);
    }

    /// <summary>
    /// Advances <see cref="Clock"/> by <see cref="PumpAdvance"/>, then hands out every queued event, in order, as the new
    /// batch. The fake never defers events: the queue holds at most one batch.
    /// </summary>
    /// <returns>The new batch, also <see cref="Events"/> until the next pump; events queued after it go to the next one.</returns>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public PlatformEventBatch PumpEvents()
    {
        Check(nameof(PumpEvents));
        Clock.Advance(_pumpAdvance);
        (_current, _pending) = (_pending, _current);
        _pending.Clear();
        return _current.AsBatch();
    }

    /// <summary>
    /// Returns <see langword="true"/> at once if events are queued; otherwise advances <see cref="Clock"/> by
    /// <paramref name="timeout"/> and returns <see langword="false"/>, without waiting for real time.
    /// </summary>
    /// <param name="timeout">How far to advance the clock when nothing is queued.</param>
    /// <returns>Whether events are queued for the next <see cref="PumpEvents"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="timeout"/> is negative (other than <see cref="Timeout.InfiniteTimeSpan"/>) or longer than
    /// <see cref="int.MaxValue"/> milliseconds.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="timeout"/> is <see cref="Timeout.InfiniteTimeSpan"/> and nothing is queued: only the test's thread
    /// can enqueue, so the wait would never end.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public bool WaitForEvents(TimeSpan timeout)
    {
        Check(nameof(WaitForEvents));
        if ((timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan) || timeout > TimeSpan.FromMilliseconds(int.MaxValue))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The timeout must be from 0 to int.MaxValue milliseconds, or infinite.");
        }

        if (_pending.Count > 0)
        {
            return true;
        }

        if (timeout == Timeout.InfiniteTimeSpan)
        {
            throw new InvalidOperationException("WaitForEvents would never return: nothing is queued and the timeout is infinite.");
        }

        Clock.Advance(timeout);
        return false;
    }

    /// <summary>Gets the modes of a listed display: its current mode only.</summary>
    /// <param name="display">The display.</param>
    /// <returns>A one-entry list with the display's <see cref="DisplayInfo.CurrentMode"/>; or <see cref="ErrorKind.NotFound"/> if it isn't listed.</returns>
    /// <exception cref="ArgumentException"><paramref name="display"/> is <c>default(DisplayId)</c>.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display)
    {
        Check(nameof(GetFullscreenModes));
        if (display == default)
        {
            throw new ArgumentException("default(DisplayId) is no display.", nameof(display));
        }

        foreach (DisplayInfo info in _displays)
        {
            if (info.Id == display)
            {
                return new DisplayMode[] { info.CurrentMode };
            }
        }

        return new EngineError(ErrorKind.NotFound, string.Create(CultureInfo.InvariantCulture, $"Display {display.Value} isn't listed."));
    }

    /// <summary>Checks the arguments as the platform contract requires and records the rumble in <see cref="Rumbles"/>.</summary>
    /// <param name="gamepad">The gamepad.</param>
    /// <param name="rumble">The rumble, recorded as given.</param>
    /// <returns>
    /// Success; or, recording nothing, <see cref="ErrorKind.NotFound"/> if <see cref="Gamepads"/> doesn't list the gamepad
    /// and <see cref="ErrorKind.Unsupported"/> if it has no rumble.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="gamepad"/> is <c>default(GamepadId)</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A strength of <paramref name="rumble"/> is outside 0 to 1 or NaN, or its duration is negative.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble)
    {
        Check(nameof(RumbleGamepad));
        if (gamepad == default)
        {
            throw new ArgumentException("default(GamepadId) is no gamepad.", nameof(gamepad));
        }

        if (rumble.LowFrequency is not (>= 0f and <= 1f) || rumble.HighFrequency is not (>= 0f and <= 1f) || rumble.Duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(rumble), rumble, "The strengths must be from 0 to 1 and the duration not negative.");
        }

        foreach (GamepadInfo info in _gamepads)
        {
            if (info.Id == gamepad)
            {
                if (!info.HasRumble)
                {
                    return new EngineError(ErrorKind.Unsupported, string.Create(CultureInfo.InvariantCulture, $"Gamepad {gamepad.Value} has no rumble."));
                }

                _rumbles.Add((gamepad, rumble));
                return Result.Success;
            }
        }

        return new EngineError(ErrorKind.NotFound, string.Create(CultureInfo.InvariantCulture, $"Gamepad {gamepad.Value} isn't listed."));
    }

    /// <summary>Gets the text of the last <see cref="SetClipboardText"/>.</summary>
    /// <returns>That text, or an empty string before any; never fails.</returns>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result<string> GetClipboardText() => Checked(_clipboard, nameof(GetClipboardText));

    /// <summary>Records the text in <see cref="ClipboardWrites"/> and keeps it for <see cref="GetClipboardText"/>.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Success.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetClipboardText(string text)
    {
        Check(nameof(SetClipboardText));
        ArgumentNullException.ThrowIfNull(text);
        _clipboardWrites.Add(text);
        _clipboard = text;
        return Result.Success;
    }

    /// <summary>Records the shape in <see cref="CursorCalls"/>.</summary>
    /// <param name="cursor">The shape.</param>
    /// <returns>Success.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cursor"/> isn't a <see cref="SystemCursor"/> value.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetCursor(SystemCursor cursor)
    {
        Check(nameof(SetCursor));
        if ((uint)cursor > (uint)SystemCursor.Pointer)
        {
            throw new ArgumentOutOfRangeException(nameof(cursor), cursor, "Not a SystemCursor value.");
        }

        _cursorCalls.Add(cursor);
        return Result.Success;
    }

    /// <summary>Records the value in <see cref="CursorVisibleCalls"/>.</summary>
    /// <param name="visible">Whether to show the cursor.</param>
    /// <returns>Success.</returns>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetCursorVisible(bool visible)
    {
        Check(nameof(SetCursorVisible));
        _cursorVisibleCalls.Add(visible);
        return Result.Success;
    }

    /// <summary>
    /// Checks the request as the contract requires, records it in <see cref="MessageBoxes"/>, and returns without
    /// showing anything.
    /// </summary>
    /// <param name="request">The kind, title, message and optional parent window.</param>
    /// <returns>
    /// The error of <see cref="FailNextShowMessageBox"/> once; otherwise <see cref="ErrorKind.Unavailable"/> when
    /// <see cref="Headless"/> isn't <see cref="HeadlessMode.None"/>, and success when it is.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/>'s title or message is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="request"/>'s kind isn't a <see cref="MessageBoxKind"/> value.</exception>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result ShowMessageBox(MessageBoxRequest request)
    {
        Check(nameof(ShowMessageBox));
        ArgumentNullException.ThrowIfNull(request);
        if (request.Title is null || request.Message is null)
        {
            throw new ArgumentException("A message box needs a title and a message.", nameof(request));
        }

        if ((uint)request.Kind > (uint)MessageBoxKind.Error)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Not a MessageBoxKind value.");
        }

        _messageBoxes.Add(request);
        if (Take(ref _messageBoxFailure, out EngineError error))
        {
            return error;
        }

        return Headless == HeadlessMode.None
            ? Result.Success
            : new EngineError(ErrorKind.Unavailable, "The platform is headless: no message box is shown.");
    }

    /// <summary>Deletes the platform's folder with its directories; a second call does nothing. Main thread only.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    /// <exception cref="IOException">A file in the folder is still open (Windows). The platform is disposed anyway.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread(nameof(Dispose));
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (FakePlatformWindow window in _windows)
        {
            window.Dispose();
        }

        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>Queues every event or, when they don't all fit, none, for a window's scripted change.</summary>
    internal void EnqueueAll(ReadOnlySpan<PlatformEvent> events)
    {
        Check(nameof(Enqueue));
        if (PendingEventCapacity - _pending.Count < events.Length)
        {
            throw new InvalidOperationException("The platform's event queue can't take the window's events.");
        }

        foreach (PlatformEvent platformEvent in events)
        {
            _pending.Add(platformEvent);
        }
    }

    private static void ValidateWindowOptions(WindowOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Title is null)
        {
            throw new ArgumentException("WindowOptions.Title must not be null.", nameof(options));
        }

        FakePlatformWindow.RequireContentSize(options.ContentSize, nameof(options));
        if ((uint)options.Mode > (uint)WindowMode.ExclusiveFullscreen)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Mode, "WindowOptions.Mode isn't a WindowMode value.");
        }

        if (options.Mode == WindowMode.ExclusiveFullscreen)
        {
            throw new ArgumentException("WindowOptions.Mode must not be ExclusiveFullscreen: use SetExclusiveFullscreen.", nameof(options));
        }

        if ((uint)options.Surface > (uint)WindowSurface.Vulkan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Surface, "WindowOptions.Surface isn't a WindowSurface value.");
        }

        if (options.Display is { Value: 0 })
        {
            throw new ArgumentException("WindowOptions.Display must not be default(DisplayId): use null for the primary display.", nameof(options));
        }
    }

    private DisplayInfo? FindDisplay(DisplayId? requested)
    {
        foreach (DisplayInfo info in _displays)
        {
            if (requested is { } id ? info.Id == id : info.IsPrimary)
            {
                return info;
            }
        }

        return requested is null && _displays.Count > 0 ? _displays[0] : null;
    }

    private static void Script(ref EngineError? slot, EngineError error, string operation)
    {
        if (slot is not null)
        {
            throw new InvalidOperationException($"A failure of {operation} is already pending.");
        }

        slot = error;
    }

    private static bool Take(ref EngineError? slot, out EngineError error)
    {
        error = slot.GetValueOrDefault();
        bool pending = slot.HasValue;
        slot = null;
        return pending;
    }

    private T Immutable<T>(T value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return value;
    }

    private T Checked<T>(T value, string apiName)
    {
        Check(apiName);
        return value;
    }

    private void Check(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
