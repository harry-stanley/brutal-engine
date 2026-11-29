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
/// An <see cref="IPlatform"/> without SDL for tests: events the test enqueues, a <see cref="ManualTimeProvider"/>
/// clock, fresh temporary directories, scripted displays, and clipboard and cursor calls recorded instead of reaching
/// the OS.
/// </summary>
/// <remarks>
/// <para>
/// <b>Identity.</b> <see cref="BackendName"/> is <c>Fake</c>, <see cref="VideoDriver"/> is <c>fake</c>, and
/// <see cref="Headless"/> is <see cref="FakePlatformOptions.Headless"/>, which the fake only reports: it has no windows
/// yet, so <see cref="CreateWindow"/> returns <see cref="ErrorKind.Unsupported"/>.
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
/// <b>Threads.</b> Not thread-safe: use it on the thread that created it. The members don't check the calling thread
/// or whether the platform has been disposed.
/// </para>
/// </remarks>
public sealed class FakePlatform : IPlatform
{
    /// <summary>How many events can be pending at once: enqueueing one more throws.</summary>
    public const int PendingEventCapacity = 1024;

    /// <summary>How many bytes of text the pending events can hold at once; longer text is cut, as the buffer cuts it.</summary>
    public const int PendingTextCapacityBytes = 65536;

    private readonly string _folder;
    private readonly string _userDataDirectory;
    private readonly ReadOnlyCollection<DisplayInfo> _displays;
    private readonly List<string> _clipboardWrites = [];
    private readonly List<SystemCursor> _cursorCalls = [];
    private readonly List<bool> _cursorVisibleCalls = [];
    private PlatformEventBuffer _pending = new(PendingEventCapacity, PendingTextCapacityBytes);
    private PlatformEventBuffer _current = new(PendingEventCapacity, PendingTextCapacityBytes);
    private TimeSpan _pumpAdvance;
    private string _clipboard = string.Empty;
    private bool _disposed;

    /// <summary>Creates the platform and its directories.</summary>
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
    public string BackendName => "Fake";

    /// <inheritdoc/>
    public string VideoDriver => "fake";

    /// <inheritdoc/>
    public HeadlessMode Headless { get; }

    /// <summary>
    /// The platform's clock, as a <see cref="ManualTimeProvider"/> the test advances. Reading this property is safe on
    /// any thread (it always returns the same instance); the clock itself isn't thread-safe, so advance and read it on the
    /// test's thread.
    /// </summary>
    public ManualTimeProvider Clock { get; } = new();

    /// <inheritdoc/>
    TimeProvider IPlatform.Clock => Clock;

    /// <summary>The fresh, absolute application directory; deleted at <see cref="Dispose"/>. Any thread.</summary>
    public string BaseDirectory { get; }

    /// <inheritdoc/>
    public PlatformEventBatch Events => _current.AsBatch();

    /// <summary>The displays from <see cref="FakePlatformOptions.Displays"/>: the same list on every read.</summary>
    public IReadOnlyList<DisplayInfo> Displays => _displays;

    /// <summary>How far each <see cref="PumpEvents"/> advances <see cref="Clock"/>, standing in for frame pacing; zero at first.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan PumpAdvance
    {
        get => _pumpAdvance;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            _pumpAdvance = value;
        }
    }

    /// <summary>Every text <see cref="SetClipboardText"/> received, in call order.</summary>
    public IReadOnlyList<string> ClipboardWrites => _clipboardWrites.AsReadOnly();

    /// <summary>Every shape <see cref="SetCursor"/> received, in call order.</summary>
    public IReadOnlyList<SystemCursor> CursorCalls => _cursorCalls.AsReadOnly();

    /// <summary>Every value <see cref="SetCursorVisible"/> received, in call order.</summary>
    public IReadOnlyList<bool> CursorVisibleCalls => _cursorVisibleCalls.AsReadOnly();

    /// <summary>Queues an event for the next <see cref="PumpEvents"/>, after the ones already queued.</summary>
    /// <param name="platformEvent">The event, copied. Any kind except <see cref="PlatformEventKind.TextInput"/>.</param>
    /// <exception cref="ArgumentException">It is a text event: use <see cref="EnqueueText"/>.</exception>
    /// <exception cref="InvalidOperationException"><see cref="PendingEventCapacity"/> events are already queued.</exception>
    public void Enqueue(in PlatformEvent platformEvent)
    {
        _pending.Add(platformEvent);
    }

    /// <summary>Queues a <see cref="PlatformEventKind.TextInput"/> event with its text for the next <see cref="PumpEvents"/>.</summary>
    /// <param name="window">The window the text is for.</param>
    /// <param name="timestamp">The event's timestamp.</param>
    /// <param name="utf8">The text as UTF-8, copied; cut as <see cref="PlatformEventBuffer.AddText"/> cuts it when the pending text space runs out.</param>
    /// <exception cref="ArgumentException"><paramref name="utf8"/> isn't valid UTF-8.</exception>
    /// <exception cref="InvalidOperationException"><see cref="PendingEventCapacity"/> events are already queued.</exception>
    public void EnqueueText(WindowId window, long timestamp, ReadOnlySpan<byte> utf8)
    {
        _pending.AddText(window, timestamp, utf8);
    }

    /// <summary>Gets the fresh user data directory.</summary>
    /// <returns>The same absolute directory on every call.</returns>
    public Result<string> GetUserDataDirectory() => _userDataDirectory;

    /// <summary>Creates nothing: the fake has no windows yet.</summary>
    /// <param name="options">The window's options.</param>
    /// <returns>Always <see cref="ErrorKind.Unsupported"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public Result<IWindow> CreateWindow(WindowOptions options)
    {
        // TODO(#359): fake windows and their surface source.
        ArgumentNullException.ThrowIfNull(options);
        return new EngineError(ErrorKind.Unsupported, "FakePlatform has no windows.");
    }

    /// <summary>
    /// Advances <see cref="Clock"/> by <see cref="PumpAdvance"/>, then hands out every queued event, in order, as the new
    /// batch. The fake never defers events: the queue holds at most one batch.
    /// </summary>
    /// <returns>The new batch, also <see cref="Events"/> until the next pump; events queued after it go to the next one.</returns>
    public PlatformEventBatch PumpEvents()
    {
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
    public bool WaitForEvents(TimeSpan timeout)
    {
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
    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display)
    {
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

    /// <summary>Gets the text of the last <see cref="SetClipboardText"/>.</summary>
    /// <returns>That text, or an empty string before any; never fails.</returns>
    public Result<string> GetClipboardText() => _clipboard;

    /// <summary>Records the text in <see cref="ClipboardWrites"/> and keeps it for <see cref="GetClipboardText"/>.</summary>
    /// <param name="text">The text.</param>
    /// <returns>Success.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public Result SetClipboardText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _clipboardWrites.Add(text);
        _clipboard = text;
        return Result.Success;
    }

    /// <summary>Records the shape in <see cref="CursorCalls"/>.</summary>
    /// <param name="cursor">The shape.</param>
    /// <returns>Success.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cursor"/> isn't a <see cref="SystemCursor"/> value.</exception>
    public Result SetCursor(SystemCursor cursor)
    {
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
    public Result SetCursorVisible(bool visible)
    {
        _cursorVisibleCalls.Add(visible);
        return Result.Success;
    }

    /// <summary>Checks the request as the contract requires and returns without showing anything.</summary>
    /// <param name="request">The kind, title, message and optional parent window.</param>
    /// <returns>
    /// <see cref="ErrorKind.Unavailable"/> when <see cref="Headless"/> isn't <see cref="HeadlessMode.None"/>, and success
    /// when it is.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/>'s title or message is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="request"/>'s kind isn't a <see cref="MessageBoxKind"/> value.</exception>
    public Result ShowMessageBox(MessageBoxRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Title is null || request.Message is null)
        {
            throw new ArgumentException("A message box needs a title and a message.", nameof(request));
        }

        if ((uint)request.Kind > (uint)MessageBoxKind.Error)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Kind, "Not a MessageBoxKind value.");
        }

        return Headless == HeadlessMode.None
            ? Result.Success
            : new EngineError(ErrorKind.Unavailable, "The platform is headless: no message box is shown.");
    }

    /// <summary>Deletes the platform's folder with its directories; a second call does nothing.</summary>
    /// <exception cref="IOException">A file in the folder is still open (Windows). The platform is disposed anyway.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
