using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// A window of <see cref="FakePlatform"/>: snapshots the test changes as the operating system would, each change queueing
/// the event SDL would send, and setters that are recorded and succeed unless the test scripts a failure.
/// </summary>
/// <remarks>
/// <para>
/// <b>Creation.</b> <see cref="FakePlatform.CreateWindow"/> creates it at display scale 1 and pixel density 1, so
/// <see cref="Size"/>, <see cref="PixelSize"/> and <see cref="ContentSize"/> all equal the requested content size, whatever
/// the mode. <see cref="State"/> is <see cref="WindowState.Visible"/>, <see cref="Mode"/> the requested mode, and
/// <see cref="Display"/> the requested display or the platform's primary one. <see cref="VulkanSurface"/> is a
/// <see cref="FakeSurfaceSource"/> for <see cref="WindowSurface.Vulkan"/> and <see langword="null"/> for
/// <see cref="WindowSurface.None"/>.
/// </para>
/// <para>
/// <b>What the OS does.</b> <see cref="ChangeSize"/>, <see cref="ChangePixelSize"/>, <see cref="ChangeDisplayScale"/>,
/// <see cref="ChangeState"/> and <see cref="RequestClose"/> queue their events on the platform for the next
/// <see cref="FakePlatform.PumpEvents"/>, timestamped with its clock, and change the snapshot at once. The real platform
/// changes its snapshot when it pumps the event; a host reads the window after pumping, so it sees the same values. A
/// change that doesn't fit in the platform's queue throws and changes nothing.
/// </para>
/// <para>
/// <b>Setters</b> (the <see cref="IWindow"/> ones) check their arguments as the contract requires, record the call, and
/// return success, or the error of <see cref="FailNext"/> once. A successful setter changes only the getters that have no
/// event to wait for: <see cref="IsTextInputActive"/>, <see cref="IsRelativeMouseMode"/> and <see cref="Mode"/>. Sizes
/// change only through the methods above, because what the OS makes of a request is the test's to script.
/// </para>
/// <para>
/// <b>Threads and disposal</b> follow <see cref="IWindow"/>: every member except <see cref="IsDisposed"/> runs on the
/// platform's main thread only and throws <see cref="WrongThreadException"/> on any other, checked first; every member
/// except <see cref="Dispose"/> and <see cref="IsDisposed"/> throws <see cref="ObjectDisposedException"/> once the window
/// is disposed. Disposing the platform disposes every window still alive.
/// </para>
/// </remarks>
public sealed class FakePlatformWindow : IWindow
{
    /// <summary>The largest side of a content size the window accepts, in content units, as on the real platform.</summary>
    public const int MaxContentSide = 16384;

    private const WindowState AllStates = WindowState.Visible | WindowState.Minimized | WindowState.Maximized
        | WindowState.InputFocus | WindowState.MouseFocus | WindowState.Occluded;

    private readonly FakePlatform _platform;
    private readonly ThreadAffinity _owner;
    private readonly WindowId _id;
    private readonly DisplayId _display;
    private readonly WindowOptions _options;
    private readonly FakeSurfaceSource? _surface;
    private readonly List<string> _titleCalls = [];
    private readonly List<WindowSize> _contentSizeCalls = [];
    private readonly List<WindowMode> _modeCalls = [];
    private readonly List<DisplayMode> _exclusiveFullscreenCalls = [];
    private readonly List<bool> _textInputCalls = [];
    private readonly List<bool> _relativeMouseModeCalls = [];

    // One pending scripted failure per setter, indexed by SetterIndex.
    private readonly EngineError?[] _failures = new EngineError?[7];
    private WindowSize _size;
    private WindowSize _pixelSize;
    private WindowSize _contentSize;
    private float _displayScale = 1;
    private WindowState _state = WindowState.Visible;
    private WindowMode _mode;
    private bool _isTextInputActive;
    private bool _isRelativeMouseMode;
    private volatile bool _disposed;

    internal FakePlatformWindow(FakePlatform platform, ThreadAffinity owner, WindowId id, DisplayId display, WindowOptions options)
    {
        _platform = platform;
        _owner = owner;
        _id = id;
        _display = display;
        _options = options;
        _size = _pixelSize = _contentSize = options.ContentSize;
        _mode = options.Mode;
        _surface = options.Surface == WindowSurface.Vulkan ? new FakeSurfaceSource(this, owner, id) : null;
    }

    /// <summary>The options the window was created with.</summary>
    public WindowOptions Options => Checked(_options, nameof(Options));

    /// <summary>Whether the window has been disposed. Any thread, also after disposal.</summary>
    public bool IsDisposed => _disposed;

    /// <inheritdoc/>
    public WindowId Id => Checked(_id, nameof(Id));

    /// <inheritdoc/>
    public WindowSize Size => Checked(_size, nameof(Size));

    /// <inheritdoc/>
    public WindowSize PixelSize => Checked(_pixelSize, nameof(PixelSize));

    /// <summary>
    /// The pixel size divided by the display scale, each side rounded to the nearest integer with midpoints away from
    /// zero; updated by <see cref="ChangePixelSize"/> and <see cref="ChangeDisplayScale"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public WindowSize ContentSize => Checked(_contentSize, nameof(ContentSize));

    /// <summary>Always 1: the fake has no high-density displays.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public float PixelDensity => Checked(1f, nameof(PixelDensity));

    /// <inheritdoc/>
    public float DisplayScale => Checked(_displayScale, nameof(DisplayScale));

    /// <inheritdoc/>
    public WindowState State => Checked(_state, nameof(State));

    /// <inheritdoc/>
    public WindowMode Mode => Checked(_mode, nameof(Mode));

    /// <inheritdoc/>
    public DisplayId Display => Checked(_display, nameof(Display));

    /// <inheritdoc/>
    public bool IsTextInputActive => Checked(_isTextInputActive, nameof(IsTextInputActive));

    /// <inheritdoc/>
    public bool IsRelativeMouseMode => Checked(_isRelativeMouseMode, nameof(IsRelativeMouseMode));

    /// <summary>The window's surface source, the same on every read; <see langword="null"/> for <see cref="WindowSurface.None"/>.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public FakeSurfaceSource? VulkanSurface => Checked(_surface, nameof(VulkanSurface));

    /// <inheritdoc/>
    IVulkanSurfaceSource? IWindow.VulkanSurface => VulkanSurface;

    /// <summary>Every title <see cref="SetTitle"/> accepted, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<string> TitleCalls => Checked(_titleCalls.AsReadOnly(), nameof(TitleCalls));

    /// <summary>Every size <see cref="SetContentSize"/> accepted, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<WindowSize> ContentSizeCalls => Checked(_contentSizeCalls.AsReadOnly(), nameof(ContentSizeCalls));

    /// <summary>Every mode <see cref="SetMode"/> accepted, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<WindowMode> ModeCalls => Checked(_modeCalls.AsReadOnly(), nameof(ModeCalls));

    /// <summary>Every mode <see cref="SetExclusiveFullscreen"/> accepted, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<DisplayMode> ExclusiveFullscreenCalls => Checked(_exclusiveFullscreenCalls.AsReadOnly(), nameof(ExclusiveFullscreenCalls));

    /// <summary>
    /// Every <see cref="StartTextInput"/> (<see langword="true"/>) and <see cref="StopTextInput"/>
    /// (<see langword="false"/>), in call order, whatever it returned.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<bool> TextInputCalls => Checked(_textInputCalls.AsReadOnly(), nameof(TextInputCalls));

    /// <summary>Every value <see cref="SetRelativeMouseMode"/> received, in call order, whatever it returned.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public IReadOnlyList<bool> RelativeMouseModeCalls => Checked(_relativeMouseModeCalls.AsReadOnly(), nameof(RelativeMouseModeCalls));

    /// <summary>
    /// Makes the next call of one setter that passes its argument checks return an error, once; the call after it
    /// behaves normally again. The failed call is still recorded, and changes no getter.
    /// </summary>
    /// <param name="setter">
    /// The setter's name, such as <c>nameof(IWindow.SetMode)</c>: <c>SetTitle</c>, <c>SetContentSize</c>, <c>SetMode</c>,
    /// <c>SetExclusiveFullscreen</c>, <c>StartTextInput</c>, <c>StopTextInput</c> or <c>SetRelativeMouseMode</c>.
    /// </param>
    /// <param name="error">The error to return, for example <see cref="ErrorKind.Native"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="setter"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="setter"/> names no setter.</exception>
    /// <exception cref="InvalidOperationException">A failure of that setter is already pending.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void FailNext(string setter, EngineError error)
    {
        Check(nameof(FailNext));
        ArgumentNullException.ThrowIfNull(setter);
        int index = SetterIndex(setter);
        if (index < 0)
        {
            throw new ArgumentException($"{setter} isn't a setter of IWindow.", nameof(setter));
        }

        if (_failures[index] is not null)
        {
            throw new InvalidOperationException($"A failure of {setter} is already pending.");
        }

        _failures[index] = error;
    }

    /// <summary>
    /// Changes <see cref="Size"/>, in window coordinates, and queues <see cref="PlatformEventKind.WindowResized"/> with it.
    /// An unchanged value still queues its event, as SDL's first event after a window's creation does (SDL itself drops other repeats).
    /// </summary>
    /// <param name="size">The new size; a side may be zero.</param>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative.</exception>
    /// <exception cref="InvalidOperationException">The platform's event queue is full.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void ChangeSize(WindowSize size)
    {
        Check(nameof(ChangeSize));
        RequireSides(size, nameof(size));
        Send([PlatformEvent.CreateSize(Header(PlatformEventKind.WindowResized), size)]);
        _size = size;
    }

    /// <summary>
    /// Changes <see cref="PixelSize"/> and the <see cref="ContentSize"/> computed from it, and queues
    /// <see cref="PlatformEventKind.WindowPixelSizeChanged"/> with the pixel size. An unchanged value still queues its event, as SDL's first event after a window's creation does (SDL itself drops other repeats).
    /// </summary>
    /// <param name="pixelSize">The new pixel size; a side may be zero, as a minimised window can report.</param>
    /// <exception cref="ArgumentOutOfRangeException">A side is negative.</exception>
    /// <exception cref="InvalidOperationException">The platform's event queue is full.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void ChangePixelSize(WindowSize pixelSize)
    {
        Check(nameof(ChangePixelSize));
        RequireSides(pixelSize, nameof(pixelSize));
        Send([PlatformEvent.CreateSize(Header(PlatformEventKind.WindowPixelSizeChanged), pixelSize)]);
        _pixelSize = pixelSize;
        _contentSize = ContentFromPixels(pixelSize, _displayScale);
    }

    /// <summary>
    /// Changes <see cref="DisplayScale"/> and the <see cref="ContentSize"/> computed with it, and queues
    /// <see cref="PlatformEventKind.WindowDisplayScaleChanged"/> with the scale. An unchanged value still queues its event, as SDL's first event after a window's creation does (SDL itself drops other repeats).
    /// </summary>
    /// <param name="displayScale">The new scale: finite and above 0.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="displayScale"/> isn't finite and above 0.</exception>
    /// <exception cref="InvalidOperationException">The platform's event queue is full.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void ChangeDisplayScale(float displayScale)
    {
        Check(nameof(ChangeDisplayScale));
        if (!(displayScale > 0) || float.IsPositiveInfinity(displayScale))
        {
            throw new ArgumentOutOfRangeException(nameof(displayScale), displayScale, "The display scale must be finite and above 0.");
        }

        Send([PlatformEvent.CreateScale(Header(PlatformEventKind.WindowDisplayScaleChanged), displayScale)]);
        _displayScale = displayScale;
        _contentSize = ContentFromPixels(_pixelSize, displayScale);
    }

    /// <summary>
    /// Changes <see cref="State"/> and queues one event per flag that changed, in this order: shown or hidden
    /// (<see cref="WindowState.Visible"/>), minimised, maximised, restored (when the window leaves minimised or maximised
    /// for neither), focus gained or lost (<see cref="WindowState.InputFocus"/>), mouse entered or left
    /// (<see cref="WindowState.MouseFocus"/>), occluded or exposed. An unchanged state queues nothing.
    /// </summary>
    /// <param name="state">
    /// The new state: any combination of the <see cref="WindowState"/> flags except <see cref="WindowState.Minimized"/>
    /// with <see cref="WindowState.Maximized"/>, which SDL never reports together (each clears the other).
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="state"/> has a bit no flag defines.</exception>
    /// <exception cref="ArgumentException"><paramref name="state"/> has both <see cref="WindowState.Minimized"/> and <see cref="WindowState.Maximized"/>.</exception>
    /// <exception cref="InvalidOperationException">The platform's event queue can't take every event.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void ChangeState(WindowState state)
    {
        Check(nameof(ChangeState));
        if ((state & ~AllStates) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "The state has a bit no WindowState flag defines.");
        }

        const WindowState sized = WindowState.Minimized | WindowState.Maximized;
        if ((state & sized) == sized)
        {
            throw new ArgumentException("A window can't be minimised and maximised at once: SDL never reports both.", nameof(state));
        }

        Span<PlatformEvent> events = stackalloc PlatformEvent[6];
        int count = 0;
        WindowState changed = _state ^ state;
        AddFlag(events, ref count, changed, state, WindowState.Visible, PlatformEventKind.WindowShown, PlatformEventKind.WindowHidden);
        AddFlag(events, ref count, changed & state, state, WindowState.Minimized, PlatformEventKind.WindowMinimized, default);
        AddFlag(events, ref count, changed & state, state, WindowState.Maximized, PlatformEventKind.WindowMaximized, default);
        if ((_state & sized) != 0 && (state & sized) == 0)
        {
            events[count++] = PlatformEvent.Create(Header(PlatformEventKind.WindowRestored));
        }

        AddFlag(events, ref count, changed, state, WindowState.InputFocus, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowFocusLost);
        AddFlag(events, ref count, changed, state, WindowState.MouseFocus, PlatformEventKind.WindowMouseEntered, PlatformEventKind.WindowMouseLeft);
        AddFlag(events, ref count, changed, state, WindowState.Occluded, PlatformEventKind.WindowOccluded, PlatformEventKind.WindowExposed);
        Send(events[..count]);
        _state = state;
    }

    /// <summary>Queues <see cref="PlatformEventKind.WindowCloseRequested"/>, as when the user closes the window.</summary>
    /// <exception cref="InvalidOperationException">The platform's event queue is full.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void RequestClose()
    {
        Check(nameof(RequestClose));
        Send([PlatformEvent.Create(Header(PlatformEventKind.WindowCloseRequested))]);
    }

    /// <summary>Records the title.</summary>
    /// <param name="title">The title.</param>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="title"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetTitle(string title)
    {
        Check(nameof(SetTitle));
        ArgumentNullException.ThrowIfNull(title);
        _titleCalls.Add(title);
        return TakeFailure(nameof(SetTitle));
    }

    /// <summary>Records the requested content size; <see cref="ChangePixelSize"/> scripts what the OS makes of it.</summary>
    /// <param name="contentSize">The size in content units, each side 1 to <see cref="MaxContentSide"/>.</param>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A side is outside 1 to <see cref="MaxContentSide"/>.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetContentSize(WindowSize contentSize)
    {
        Check(nameof(SetContentSize));
        RequireContentSize(contentSize, nameof(contentSize));
        _contentSizeCalls.Add(contentSize);
        return TakeFailure(nameof(SetContentSize));
    }

    /// <summary>Records the mode and, on success, makes it <see cref="Mode"/>.</summary>
    /// <param name="mode"><see cref="WindowMode.Windowed"/> or <see cref="WindowMode.BorderlessFullscreen"/>.</param>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ArgumentException"><paramref name="mode"/> is <see cref="WindowMode.ExclusiveFullscreen"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a <see cref="WindowMode"/> value.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetMode(WindowMode mode)
    {
        Check(nameof(SetMode));
        if (mode == WindowMode.ExclusiveFullscreen)
        {
            throw new ArgumentException("Exclusive fullscreen needs a display mode: use SetExclusiveFullscreen.", nameof(mode));
        }

        if ((uint)mode > (uint)WindowMode.ExclusiveFullscreen)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a WindowMode value.");
        }

        _modeCalls.Add(mode);
        Result result = TakeFailure(nameof(SetMode));
        if (result.IsSuccess)
        {
            _mode = mode;
        }

        return result;
    }

    /// <summary>
    /// Records the mode and, when it is one <see cref="FakePlatform.GetFullscreenModes"/> lists (its display's current
    /// mode), makes <see cref="Mode"/> <see cref="WindowMode.ExclusiveFullscreen"/>.
    /// </summary>
    /// <param name="mode">A mode from <see cref="FakePlatform.GetFullscreenModes"/>.</param>
    /// <returns>
    /// The scripted error once; otherwise <see cref="ErrorKind.NotFound"/> when the platform doesn't list the mode, and
    /// success when it does.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="mode"/>'s display is <c>default(DisplayId)</c>.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetExclusiveFullscreen(DisplayMode mode)
    {
        Check(nameof(SetExclusiveFullscreen));
        if (mode.Display == default)
        {
            throw new ArgumentException("The mode has display 0: pass a mode from a display's fullscreen-mode list.", nameof(mode));
        }

        _exclusiveFullscreenCalls.Add(mode);
        Result scripted = TakeFailure(nameof(SetExclusiveFullscreen));
        if (scripted.IsFailure)
        {
            return scripted;
        }

        Result<IReadOnlyList<DisplayMode>> listed = _platform.GetFullscreenModes(mode.Display);
        if (listed.TryGetValue(out IReadOnlyList<DisplayMode>? modes))
        {
            foreach (DisplayMode candidate in modes)
            {
                if (candidate == mode)
                {
                    _mode = WindowMode.ExclusiveFullscreen;
                    return Result.Success;
                }
            }
        }

        return new EngineError(ErrorKind.NotFound, "The mode matches no fullscreen mode the platform lists.");
    }

    /// <summary>Records the call and, on success, sets <see cref="IsTextInputActive"/>.</summary>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result StartTextInput()
    {
        Check(nameof(StartTextInput));
        _textInputCalls.Add(true);
        Result result = TakeFailure(nameof(StartTextInput));
        if (result.IsSuccess)
        {
            _isTextInputActive = true;
        }

        return result;
    }

    /// <summary>Records the call and, on success, clears <see cref="IsTextInputActive"/>.</summary>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result StopTextInput()
    {
        Check(nameof(StopTextInput));
        _textInputCalls.Add(false);
        Result result = TakeFailure(nameof(StopTextInput));
        if (result.IsSuccess)
        {
            _isTextInputActive = false;
        }

        return result;
    }

    /// <summary>Records the value and, on success, makes it <see cref="IsRelativeMouseMode"/>.</summary>
    /// <param name="enabled">Whether to turn relative mouse mode on.</param>
    /// <returns>Success, or the scripted error.</returns>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public Result SetRelativeMouseMode(bool enabled)
    {
        Check(nameof(SetRelativeMouseMode));
        _relativeMouseModeCalls.Add(enabled);
        Result result = TakeFailure(nameof(SetRelativeMouseMode));
        if (result.IsSuccess)
        {
            _isRelativeMouseMode = enabled;
        }

        return result;
    }

    /// <summary>Disposes the window and its surface source; a second call does nothing. Main thread only.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the main thread.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread(nameof(Dispose));
        _disposed = true;
    }

    private static int SetterIndex(string setter) => setter switch
    {
        nameof(SetTitle) => 0,
        nameof(SetContentSize) => 1,
        nameof(SetMode) => 2,
        nameof(SetExclusiveFullscreen) => 3,
        nameof(StartTextInput) => 4,
        nameof(StopTextInput) => 5,
        nameof(SetRelativeMouseMode) => 6,
        _ => -1,
    };

    private static void RequireSides(WindowSize size, string paramName)
    {
        if (size.Width < 0 || size.Height < 0)
        {
            throw new ArgumentOutOfRangeException(paramName, size, "A side must not be negative.");
        }
    }

    // Rounded to nearest with midpoints away from zero, as the platform note defines ContentSize. A side too large for
    // an int saturates (the double-to-int conversion saturates on .NET 9 and later).
    private static WindowSize ContentFromPixels(WindowSize pixels, float displayScale) => new(
        (int)Math.Round(pixels.Width / (double)displayScale, MidpointRounding.AwayFromZero),
        (int)Math.Round(pixels.Height / (double)displayScale, MidpointRounding.AwayFromZero));

    private void AddFlag(
        Span<PlatformEvent> events, ref int count, WindowState changed, WindowState state, WindowState flag, PlatformEventKind set, PlatformEventKind cleared)
    {
        if ((changed & flag) != 0)
        {
            events[count++] = PlatformEvent.Create(Header((state & flag) != 0 ? set : cleared));
        }
    }

    private PlatformEventHeader Header(PlatformEventKind kind) => new(kind, _id, _platform.Clock.GetTimestamp());

    // Queues every event or none, then the caller changes the snapshot: a full queue leaves the window as it was.
    private void Send(ReadOnlySpan<PlatformEvent> events) => _platform.EnqueueAll(events);

    private Result TakeFailure(string setter)
    {
        int index = SetterIndex(setter);
        EngineError? failure = _failures[index];
        _failures[index] = null;
        return failure is { } error ? error : Result.Success;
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

    // Throws if a content size side is outside 1 to MaxContentSide, for the platform's options check and SetContentSize.
    internal static void RequireContentSize(WindowSize contentSize, string paramName)
    {
        if (contentSize.Width is < 1 or > MaxContentSide || contentSize.Height is < 1 or > MaxContentSide)
        {
            throw new ArgumentOutOfRangeException(paramName, contentSize, $"Each side of the content size must be from 1 to {MaxContentSide}.");
        }
    }
}
