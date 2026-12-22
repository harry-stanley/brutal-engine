using System;
using System.Collections.Generic;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Platform.Sdl3;

/// <summary>
/// The SDL 3 platform backend's <see cref="IPlatform"/>, built from SDL's video subsystem, windows, displays, event
/// pump, paths, clipboard, cursors and message boxes (docs/design/platform.md sections 1 and 11).
/// </summary>
/// <remarks>
/// <para>
/// <b>One live platform per process,</b> because SDL's video subsystem is process-wide: see
/// <see cref="Create(PlatformOptions, SdlPlatformOptions?)"/>. The threads, allocation and failure rules are
/// <see cref="IPlatform"/>'s. Every main-thread member, <see cref="Dispose"/> included, checks the thread first, then
/// disposal, then its arguments.
/// </para>
/// <para>
/// <b>Ownership:</b> the host owns the platform and disposes it after every window and after the graphics device.
/// <see cref="Dispose"/> destroys each window the host forgot, with a warning that names its title logged to
/// <see cref="PlatformOptions.Logger"/> (category <c>Platform</c>).
/// </para>
/// <para>
/// <b>BRUTAL's own log messages:</b> while a platform created with <see cref="PlatformOptions.Logger"/> is live, what
/// BRUTAL's modules log at <c>Debug</c> and above reaches that logger under categories <c>Brutal.Sdl</c>,
/// <c>Brutal.Vulkan</c> and so on; BRUTAL's per-call traces stay off (docs/design/platform.md section 10).
/// </para>
/// </remarks>
public sealed class SdlPlatform : IPlatform
{
    private const string Backend = "SDL3";

    private readonly SdlVideoSession _session;
    private readonly ThreadAffinity _owner;
    private readonly TimeProvider _clock;
    private readonly string _baseDirectory;
    private readonly LogCategory _log;
    private readonly SdlPaths _paths;
    private readonly SdlCursors _cursors = new();
    private readonly WindowRegistry _windows = new();
    private readonly SdlGamepads _gamepads;
    private readonly SdlEventPump _pump;
    private readonly Func<Result<IReadOnlyList<DisplayInfo>>> _displaySource;
    private readonly Func<DisplayId, Result<IReadOnlyList<DisplayMode>>> _modeSource;
    private readonly bool _bridgesBrutalLog;
    private IReadOnlyList<DisplayInfo> _displays;

    // 1 once disposed. Written on the main thread; the immutable members read it from any thread.
    private int _disposed;

    private SdlPlatform(
        SdlVideoSession session,
        PlatformOptions options,
        string baseDirectory,
        IReadOnlyList<DisplayInfo> displays,
        (Func<Result<IReadOnlyList<DisplayInfo>>> Displays, Func<DisplayId, Result<IReadOnlyList<DisplayMode>>> Modes) sources)
    {
        _session = session;
        _owner = ThreadAffinity.CurrentThread();
        _clock = options.Clock;
        _baseDirectory = baseDirectory;
        _log = options.Logger?.CreateCategory("Platform") ?? default;
        _bridgesBrutalLog = options.Logger is not null;
        _paths = new SdlPaths(options);
        _gamepads = new SdlGamepads(_log);
        _pump = new SdlEventPump(options.EventCapacity, options.TextCapacityBytes, options.Clock, _windows, _gamepads);
        _displays = displays;
        (_displaySource, _modeSource) = sources;
    }

    /// <inheritdoc/>
    public string BackendName => ReadImmutable(Backend);

    /// <inheritdoc/>
    public string VideoDriver => ReadImmutable(_session.VideoDriver);

    /// <inheritdoc/>
    public HeadlessMode Headless => ReadImmutable(_session.Headless);

    /// <inheritdoc/>
    public TimeProvider Clock => ReadImmutable(_clock);

    /// <inheritdoc/>
    public string BaseDirectory => ReadImmutable(_baseDirectory);

    /// <inheritdoc/>
    public PlatformEventBatch Events
    {
        get
        {
            ThrowIfUnusable("IPlatform.Events");
            return _pump.Buffer.AsBatch();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Main thread only. The first read after a pumped display event rebuilds the list from SDL, which allocates; other
    /// reads return the same list and allocate nothing. A failed rebuild keeps the previous list and logs a warning with
    /// SDL's message; the next display event tries again.
    /// </remarks>
    public IReadOnlyList<DisplayInfo> Displays
    {
        get
        {
            ThrowIfUnusable("IPlatform.Displays");
            if (_pump.DisplaysChanged)
            {
                RebuildDisplays();
            }

            return _displays;
        }
    }

    /// <summary>Gets the connected gamepads, in the order they were connected.</summary>
    /// <value>
    /// The same list, with no allocation, until a pump takes a gamepad event. Empty before the first
    /// <see cref="PumpEvents"/>: a gamepad connected before the platform started arrives with it.
    /// </value>
    /// <exception cref="ObjectDisposedException">The platform has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    internal IReadOnlyList<GamepadInfo> Gamepads
    {
        get
        {
            ThrowIfUnusable("IPlatform.Gamepads");
            return _gamepads.Gamepads;
        }
    }

    /// <inheritdoc/>
    IReadOnlyList<GamepadInfo> IPlatform.Gamepads => Gamepads;

    /// <summary>Starts SDL video and creates the platform on the calling thread, which becomes its main thread.</summary>
    /// <param name="options">The backend-neutral options, validated first (see <see cref="PlatformOptions"/>).</param>
    /// <param name="sdlOptions">The SDL-specific options, or <see langword="null"/> for the defaults.</param>
    /// <returns>
    /// The platform, which the caller owns; or a failure, with SDL stopped and no platform live:
    /// <see cref="ErrorKind.Unsupported"/> when an <c>SDL_VIDEO_DRIVER</c> environment variable overrides the requested
    /// headless mode, or (macOS) when <c>cocoa</c> would start off the process's main thread;
    /// <see cref="ErrorKind.Native"/> with SDL's message when SDL can't start video, report its base path or list its
    /// displays.
    /// </returns>
    /// <remarks>
    /// In order: validates the options, checks the macOS main-thread rule, sets the hints, starts SDL video and SDL's
    /// gamepads, reads the base directory, lists the displays, allocates the event buffer and the pump, then, when
    /// <see cref="PlatformOptions.Logger"/> is set, forwards BRUTAL's log categories to it. A failed creation forwards
    /// nothing. When SDL can't start its gamepads, the platform is created without them and logs a warning. The user
    /// data directory is resolved later, on first use. Allocates.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// A name, the clock or a path option breaks its rule (see <see cref="PlatformOptions"/> and
    /// <see cref="SdlPlatformOptions"/>).
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The headless mode or a capacity is out of range.</exception>
    /// <exception cref="InvalidOperationException">Another platform is live in this process, on any thread.</exception>
    /// <exception cref="ObjectDisposedException"><see cref="PlatformOptions.Logger"/> is disposed.</exception>
    public static Result<SdlPlatform> Create(PlatformOptions options, SdlPlatformOptions? sdlOptions = null) =>
        Create(options, sdlOptions, SdlDisplays.Build);

    /// <summary>Shows a modal error box for a crash report, with no platform running and no <c>SDL_Init</c>.</summary>
    /// <param name="title">The box's title. <see langword="null"/> returns <see langword="false"/>.</param>
    /// <param name="message">The box's message. <see langword="null"/> returns <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="true"/> once the box was shown and dismissed; <see langword="false"/> if no box could be shown:
    /// <paramref name="title"/> or <paramref name="message"/> is <see langword="null"/> (SDL isn't called), SDL
    /// refused (for example under SDL's <c>dummy</c> video driver, which has no message system), or SDL's native
    /// library can't be loaded.
    /// </returns>
    /// <remarks>
    /// It catches only what a missing or broken SDL library raises (<see cref="DllNotFoundException"/>,
    /// <see cref="EntryPointNotFoundException"/>, <see cref="BadImageFormatException"/>,
    /// <see cref="TypeInitializationException"/>), so running out of memory while converting the text, the one other
    /// failure the call can raise, propagates. Call it on the main thread, as SDL asks of a box without a parent, after
    /// the crash report is on disk. Stateless; allocates.
    /// </remarks>
    public static bool TryShowFatalError(string title, string message) => SdlMessageBoxes.TryShowFatal(title, message);

    /// <inheritdoc/>
    public Result<string> GetUserDataDirectory()
    {
        ThrowIfUnusable("IPlatform.GetUserDataDirectory");
        return _paths.GetUserDataDirectory();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Main thread only. Allocates. The pump refreshes the window's snapshot from its events, and <see cref="Dispose"/>
    /// destroys it if the host forgot it; a window its owner disposed drops out of both.
    /// </remarks>
    public Result<IWindow> CreateWindow(WindowOptions options)
    {
        ThrowIfUnusable("IPlatform.CreateWindow");
        Result<SdlPlatformWindow> created = _session.CreateWindow(options);
        if (!created.TryGetValue(out SdlPlatformWindow? window))
        {
            return created.Error;
        }

        _windows.Add(window);
        return new Result<IWindow>(window);
    }

    /// <inheritdoc/>
    public PlatformEventBatch PumpEvents()
    {
        ThrowIfUnusable("IPlatform.PumpEvents");
        return _pump.Pump();
    }

    /// <inheritdoc/>
    public bool WaitForEvents(TimeSpan timeout)
    {
        ThrowIfUnusable("IPlatform.WaitForEvents");
        return _pump.WaitForEvents(timeout);
    }

    /// <inheritdoc/>
    /// <returns>
    /// The modes in SDL's order (largest first) without duplicates: SDL lists a mode once per pixel format, which
    /// <see cref="DisplayMode"/> doesn't carry, so entries that are equal as <see cref="DisplayMode"/> values are listed
    /// once, at the position of the first. Empty under SDL's <c>dummy</c> and <c>offscreen</c> drivers.
    /// <see cref="ErrorKind.NotFound"/> if the display isn't connected, or <see cref="ErrorKind.Native"/> with SDL's
    /// message.
    /// </returns>
    public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display)
    {
        ThrowIfUnusable("IPlatform.GetFullscreenModes");
        if (display == default)
        {
            throw new ArgumentException("default(DisplayId) names no display: pass an id from Displays.", nameof(display));
        }

        Result<IReadOnlyList<DisplayMode>> modes = _modeSource(display);
        return modes.TryGetValue(out IReadOnlyList<DisplayMode>? list) ? WithoutDuplicates(list) : modes;
    }

    /// <inheritdoc/>
    Result IPlatform.RumbleGamepad(GamepadId gamepad, GamepadRumble rumble)
    {
        ThrowIfUnusable("IPlatform.RumbleGamepad");
        return _gamepads.Rumble(gamepad, rumble);
    }

    /// <inheritdoc/>
    public Result<string> GetClipboardText()
    {
        ThrowIfUnusable("IPlatform.GetClipboardText");
        return SdlClipboard.GetText();
    }

    /// <inheritdoc/>
    public Result SetClipboardText(string text)
    {
        ThrowIfUnusable("IPlatform.SetClipboardText");
        return SdlClipboard.SetText(text);
    }

    /// <inheritdoc/>
    public Result SetCursor(SystemCursor cursor)
    {
        ThrowIfUnusable("IPlatform.SetCursor");
        return _cursors.Set(cursor);
    }

    /// <inheritdoc/>
    public Result SetCursorVisible(bool visible)
    {
        ThrowIfUnusable("IPlatform.SetCursorVisible");
        return _cursors.SetVisible(visible);
    }

    /// <inheritdoc/>
    /// <returns>
    /// Success once dismissed; <see cref="ErrorKind.Unavailable"/> at once, without calling SDL, when the platform is
    /// headless; or <see cref="ErrorKind.Native"/> with SDL's message if SDL refused, including a parent window SDL
    /// doesn't know.
    /// </returns>
    public Result ShowMessageBox(MessageBoxRequest request)
    {
        ThrowIfUnusable("IPlatform.ShowMessageBox");
        return SdlMessageBoxes.Show(request, _session.Headless);
    }

    /// <summary>
    /// Destroys every window the host didn't dispose, logging a warning naming each one's title, then frees the cursors,
    /// closes the gamepads and stops SDL's gamepad and video subsystems, in that order, and marks the platform disposed;
    /// SDL itself (<c>SDL_Quit</c>) is stopped only when no other SDL subsystem is running. Later calls do nothing. A
    /// platform created with <see cref="PlatformOptions.Logger"/> also stops forwarding BRUTAL's log messages to it and
    /// disables BRUTAL's logging; one created without leaves BRUTAL's logging as it is.
    /// </summary>
    /// <remarks>
    /// Main thread only, checked even when already disposed. Another platform can be created once this returns; every
    /// member but <c>Dispose</c> then throws <see cref="ObjectDisposedException"/>.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("IPlatform.Dispose");
        if (IsDisposed)
        {
            return;
        }

        _windows.DestroyForgotten(_log);
        _cursors.Dispose();
        _gamepads.Dispose();
        _session.Dispose();
        if (_bridgesBrutalLog)
        {
            BrutalLogBridge.Detach();
        }

        Volatile.Write(ref _disposed, 1);
    }

    /// <summary>
    /// <see cref="Create(PlatformOptions, SdlPlatformOptions?)"/> with display-list and mode-list sources, a test seam.
    /// A failure or an exception after SDL video started (a source's included) stops SDL video again, so no platform is
    /// left live.
    /// </summary>
    /// <param name="options">The backend-neutral options.</param>
    /// <param name="sdlOptions">The SDL-specific options, or <see langword="null"/>.</param>
    /// <param name="displaySource">
    /// Lists the displays at creation and on the first <see cref="Displays"/> read after a display event:
    /// <see cref="SdlDisplays.Build"/>, or a test's fake.
    /// </param>
    /// <param name="modeSource">
    /// Lists a display's fullscreen modes for <see cref="GetFullscreenModes"/>, before de-duplication;
    /// <see langword="null"/> for <see cref="SdlDisplays.GetFullscreenModes"/>.
    /// </param>
    /// <param name="startGamepads">
    /// Starts SDL's gamepad subsystem and returns SDL's status; <see langword="null"/> for SDL's own call.
    /// </param>
    /// <returns>As the public overload; a failure the source returns, as it returned it.</returns>
    internal static Result<SdlPlatform> Create(
        PlatformOptions options,
        SdlPlatformOptions? sdlOptions,
        Func<Result<IReadOnlyList<DisplayInfo>>> displaySource,
        Func<DisplayId, Result<IReadOnlyList<DisplayMode>>>? modeSource = null,
        Func<byte>? startGamepads = null)
    {
        Result<SdlVideoSession> started = SdlVideoSession.Start(options, sdlOptions, startGamepads);
        if (!started.TryGetValue(out SdlVideoSession? session))
        {
            return started.Error;
        }

        try
        {
            Result<SdlPlatform> platform = Assemble(session, options, (displaySource, modeSource ?? SdlDisplays.GetFullscreenModes));
            if (platform.IsFailure)
            {
                session.Dispose();
            }
            else if (options.Logger is not null)
            {
                BrutalLogBridge.Attach(options.Logger);
            }

            return platform;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Keeps the first occurrence of each distinct mode, in order: SDL lists a mode per pixel format.</summary>
    /// <param name="modes">The modes, in SDL's order.</param>
    /// <returns>The first occurrence of each distinct value, in order.</returns>
    /// <remarks>Values compare with <see cref="DisplayMode"/>'s equality, every field exact. Allocates the result.</remarks>
    internal static DisplayMode[] WithoutDuplicates(IReadOnlyList<DisplayMode> modes)
    {
        var distinct = new DisplayMode[modes.Count];
        int count = 0;
        for (int i = 0; i < modes.Count; i++)
        {
            if (Array.IndexOf(distinct, modes[i], 0, count) < 0)
            {
                distinct[count++] = modes[i];
            }
        }

        return count == distinct.Length ? distinct : distinct[..count];
    }

    private static Result<SdlPlatform> Assemble(
        SdlVideoSession session,
        PlatformOptions options,
        (Func<Result<IReadOnlyList<DisplayInfo>>> Displays, Func<DisplayId, Result<IReadOnlyList<DisplayMode>>> Modes) sources)
    {
        Result<string> baseDirectory = SdlPaths.ReadBaseDirectory();
        if (!baseDirectory.TryGetValue(out string? directory))
        {
            return baseDirectory.Error;
        }

        Result<IReadOnlyList<DisplayInfo>> displays = sources.Displays();
        if (!displays.TryGetValue(out IReadOnlyList<DisplayInfo>? list))
        {
            return displays.Error;
        }

        return new SdlPlatform(session, options, directory, list, sources);
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    // Acknowledges first, so a failing rebuild runs once per display event, not on every read.
    private void RebuildDisplays()
    {
        _pump.AcknowledgeDisplaysChanged();
        Result<IReadOnlyList<DisplayInfo>> rebuilt = _displaySource();
        if (rebuilt.TryGetValue(out IReadOnlyList<DisplayInfo>? displays))
        {
            _displays = displays;
        }
        else
        {
            _log.Warning($"The display list couldn't be rebuilt after a display event, so the previous one is kept: {rebuilt.Error.Message}");
        }
    }

    // Generic, so reading a value field neither boxes nor allocates.
    private T ReadImmutable<T>(T value)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        return value;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
    }

    // The platform's windows, which the event pump looks up by id. A window its owner disposed is skipped at once and
    // dropped from the list at the next Add.
    private sealed class WindowRegistry : SdlEventPump.IWindowLookup
    {
        private readonly List<SdlPlatformWindow> _windows = [];

        public void Add(SdlPlatformWindow window)
        {
            _ = _windows.RemoveAll(static candidate => candidate.IsDisposed);
            _windows.Add(window);
        }

        // Called by the pump on the main thread for each window event; a plain loop, so it allocates nothing.
        public SdlPlatformWindow.ISnapshotRefresh? Find(WindowId window)
        {
            for (int i = 0; i < _windows.Count; i++)
            {
                SdlPlatformWindow candidate = _windows[i];
                if (!candidate.IsDisposed && candidate.Id == window)
                {
                    return candidate;
                }
            }

            return null;
        }

        // Destroys every window still live, logging its current title, which SDL can report only while video runs.
        public void DestroyForgotten(LogCategory log)
        {
            foreach (SdlPlatformWindow window in _windows)
            {
                if (window.IsDisposed)
                {
                    continue;
                }

                uint id = window.Id.Value;
                string title = Sdl.PInvoke.GetWindowTitle(Sdl.PInvoke.GetWindowFromID(id)) ?? string.Empty;
                log.Warning($"Window '{title}' (id {id}) was still open when the platform was disposed, so the platform destroyed it. Dispose every window before the platform.");
                window.Dispose();
            }

            _windows.Clear();
        }
    }
}
