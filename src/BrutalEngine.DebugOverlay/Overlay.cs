using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// The in-game debug overlay: a Dear ImGui context of its own, configured for the engine, that draws frame timings and
/// the log over the game (docs/design/debug-overlay.md).
/// </summary>
/// <remarks>
/// <para>
/// <b>Ownership.</b> The overlay owns its ImGui context and its GPU objects (shader modules, layouts, a sampler, a
/// pipeline per target format, and the textures ImGui asks for, each with a bind group), and releases them in
/// <see cref="Dispose"/>. It owns none of the objects in its <see cref="OverlayOptions"/>, which must outlive it. As the
/// device's GPU resource owner, it drops its GPU objects without device calls on a loss and creates them again in
/// <see cref="GraphicsDevice.Recover"/>, failing it if it can't; its textures come back when ImGui asks for them again.
/// </para>
/// <para>
/// <b>Threading.</b> The thread that calls <see cref="Create(OverlayOptions)"/> is the owner thread; it must be the device's owner thread
/// and the platform's main thread. Every member checks it and throws <see cref="WrongThreadException"/> on any other
/// thread. Any number of overlays may live in one process, on any threads: ImGui's current context is a process global,
/// so every ImGui call an overlay makes runs under one process-wide lock, with the overlay's context made current and the
/// previous current context restored afterwards.
/// </para>
/// <para>
/// <b>Allocation.</b> <see cref="Create(OverlayOptions)"/> and <see cref="Dispose"/> allocate.
/// </para>
/// </remarks>
public sealed partial class Overlay : IDisposable
{
    internal const string LogCategoryName = "DebugOverlay";

    private readonly IImGuiNative _native;
    private readonly ThreadAffinity _owner;
    private readonly IWindow _window;
    private readonly TextInputControl _textInput;
    private readonly TimingWindow _timings;
    private readonly LogWindow _log;
    private OverlayGpuObjects? _gpu;
    private nint _context;

    // Allocates the frame history, the text buffers, the log tail's copy, the clipboard buffer and handle; the context comes later, so until then the overlay reads as disposed.
    private Overlay(OverlayOptions options, IImGuiNative native, INativeAllocator allocator, ThreadAffinity owner, LogCategory log)
    {
        _native = native;
        _owner = owner;
        _window = options.Window;
        _textInput = new TextInputControl(options.Window, log);
        _timings = new TimingWindow(options.FrameHistory, options.Device);
        _log = new LogWindow(options.LogTail);
        _cursor = new CursorControl(options.Platform, log);
        _clipboard = new ClipboardBridge(options.Platform, allocator, log);
        try
        {
            _clipboardHandle = GCHandle.ToIntPtr(GCHandle.Alloc(this));
        }
        catch
        {
            _clipboard.Dispose();
            throw;
        }

        _visible = options.StartVisible;
        _requestedVisible = options.StartVisible;
        ToggleKey = options.ToggleKey;
        Allocator = allocator;
        Log = log;
    }

    /// <summary>The allocator for the overlay's native buffers: Core's heap allocator, or the one a test passed.</summary>
    internal INativeAllocator Allocator { get; }

    /// <summary>The overlay's log category, <c>DebugOverlay</c>.</summary>
    internal LogCategory Log { get; }

    /// <summary>The overlay's ImGui context (an <c>ImGuiContext*</c>); 0 once disposed.</summary>
    internal nint Context => _context;

    /// <summary>The overlay's GPU objects and pipelines; <see langword="null"/> once disposed.</summary>
    internal OverlayGpuObjects? Gpu => _gpu;

    /// <summary>Creates an overlay with its own ImGui context.</summary>
    /// <param name="options">The device, platform, window and logger to use, none of which the overlay owns.</param>
    /// <returns>
    /// The overlay; or a failure, with nothing left behind: <see cref="ErrorKind.Unavailable"/> when the native ImGui
    /// library is missing or can't be loaded, <see cref="ErrorKind.Unsupported"/> when it doesn't match the binding's
    /// version and data layout, or the device's error, unchanged, when one of the overlay's GPU objects can't be created
    /// (<see cref="ErrorKind.OutOfMemory"/>, <see cref="ErrorKind.Unavailable"/> on a lost device,
    /// <see cref="ErrorKind.InvalidData"/> when the driver rejects the shader).
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or one of its members is <see langword="null"/>; the message names the member.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="OverlayOptions.ToggleKey"/> is <see cref="Scancode.Unknown"/> or not a defined <see cref="Scancode"/>;
    /// the message names it.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="OverlayOptions.FrameHistory"/> is outside 16..4096; the message names it. Derives from
    /// <see cref="ArgumentException"/>.
    /// </exception>
    /// <exception cref="WrongThreadException">
    /// The calling thread isn't the device's owner thread (named <c>GraphicsDevice.Statistics</c>) or the window's thread,
    /// the platform's main thread (named after the window's <c>State</c>). So a device and a window owned by different
    /// threads always fail.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device, the window or the logger has been disposed.</exception>
    /// <remarks>
    /// The checks run in this order before anything is created: <paramref name="options"/> and each of its members for
    /// <see langword="null"/>, <see cref="OverlayOptions.ToggleKey"/>, <see cref="OverlayOptions.FrameHistory"/>, the device's thread and disposal, the window's
    /// thread and disposal, then the logger, which creates the <c>DebugOverlay</c> category.
    /// Only then does the overlay call ImGui, under the process-wide lock, restoring whichever context was current
    /// before. The clipboard buffer and the handle ImGui's clipboard callbacks find the overlay by are allocated just
    /// before, and the callbacks registered with the new context (section 2 of the design note, "Clipboard and cursors").
    /// Then come the GPU objects: the two shader modules from the embedded SPIR-V, the bind group layout, the pipeline
    /// layout and the sampler, then the registration as the device's GPU resource owner; pipelines wait for their first
    /// use. A failure from then on destroys, newest first, the GPU objects already created, destroys the context once it
    /// exists, and frees the buffer and the handle, before returning or throwing. Allocates, among the rest, the log
    /// window's copy of <see cref="OverlayOptions.LogTail"/>, when set: a record array and a message buffer at the sink's
    /// capacities and the filter's index buffer, so no frame allocates them.
    /// </remarks>
    public static Result<Overlay> Create(OverlayOptions options) => Create(options, new ImGuiNative(), new HeapAllocator());

    /// <summary>
    /// <see cref="Create(OverlayOptions)"/> with the native calls and the native-buffer allocator given: the test seam.
    /// </summary>
    /// <param name="options">As for <see cref="Create(OverlayOptions)"/>.</param>
    /// <param name="native">The native ImGui calls; the overlay keeps them for its lifetime.</param>
    /// <param name="allocator">The allocator for the overlay's native buffers, kept for its lifetime. Not owned.</param>
    /// <returns>As for <see cref="Create(OverlayOptions)"/>.</returns>
    internal static Result<Overlay> Create(OverlayOptions options, IImGuiNative native, INativeAllocator allocator)
    {
        ArgumentNullException.ThrowIfNull(options);
        GraphicsDevice device = options.Device ?? throw new ArgumentNullException(nameof(options), "OverlayOptions.Device is null.");
        _ = options.Platform ?? throw new ArgumentNullException(nameof(options), "OverlayOptions.Platform is null.");
        IWindow window = options.Window ?? throw new ArgumentNullException(nameof(options), "OverlayOptions.Window is null.");
        Logger logger = options.Logger ?? throw new ArgumentNullException(nameof(options), "OverlayOptions.Logger is null.");
        if (options.ToggleKey is { } toggleKey && (toggleKey == Scancode.Unknown || !Enum.IsDefined(toggleKey)))
        {
            throw new ArgumentException($"OverlayOptions.ToggleKey is {toggleKey}: not a defined Scancode other than Unknown.", nameof(options));
        }

        if (options.FrameHistory is < OverlayOptions.MinFrameHistory or > OverlayOptions.MaxFrameHistory)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), options.FrameHistory, $"OverlayOptions.FrameHistory must be {OverlayOptions.MinFrameHistory}..{OverlayOptions.MaxFrameHistory}.");
        }

        // Each read throws WrongThreadException off its owner's thread (naming itself) and ObjectDisposedException once
        // disposed, so a device and a window owned by different threads always fail here, before anything is created.
        _ = device.Statistics;
        _ = window.State;
        var owner = ThreadAffinity.CurrentThread();
        LogCategory log = logger.CreateCategory(LogCategoryName);

        var overlay = new Overlay(options, native, allocator, owner, log);
        Result<nint> context;
        try
        {
            context = CreateContext(native, overlay);
        }
        catch
        {
            overlay.ReleaseClipboard();
            throw;
        }

        if (!context.TryGetValue(out nint created))
        {
            overlay.ReleaseClipboard();
            return context.Error;
        }

        // The GPU objects last, so a failure undoes everything in reverse: they clean up after themselves, then the context.
        Result<OverlayGpuObjects> gpu;
        try
        {
            gpu = OverlayGpuObjects.Create(device, native, created, log);
        }
        catch
        {
            overlay.Undo(created);
            throw;
        }

        if (!gpu.TryGetValue(out OverlayGpuObjects? objects))
        {
            overlay.Undo(created);
            return gpu.Error;
        }

        (overlay._gpu, overlay._context) = (objects, created);
        return overlay;
    }

    /// <summary>
    /// Destroys the overlay's GPU objects and ImGui context, frees its clipboard buffer, stops the window's text input if
    /// the overlay started it and restores the cursor if it changed it. A second call does nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <remarks>
    /// Under the process-wide lock, unregisters ImGui's clipboard callbacks, destroys the context and restores whichever
    /// context was current before (none, when that was this overlay's context). Then frees the clipboard buffer and the
    /// handle the callbacks found the overlay by. Then calls <see cref="IWindow.StopTextInput"/> only if the overlay
    /// started the window's text input; a failure is logged at <see cref="LogLevel.Warning"/> (unless an earlier failed
    /// stop was), not thrown. Last, if the overlay changed the cursor, sets <see cref="SystemCursor.Default"/> and shows it
    /// (a failure logged once, like the cursor step's). Doesn't dispose anything in the options. The window and the
    /// platform must outlive the overlay: otherwise their <see cref="ObjectDisposedException"/> from those calls
    /// propagates, after the context is destroyed. Should destroying the context throw, the buffer and the handle are
    /// still freed and the text input still released before the exception propagates; the cursor is restored even when
    /// destroying the context, freeing the clipboard or stopping the text input throws. Last, whatever threw before,
    /// unregisters the overlay as the device's GPU resource owner and destroys its textures and their bind groups, its
    /// pipelines, sampler, layouts and shader modules; the device must outlive the overlay too, or its <see cref="ObjectDisposedException"/> propagates. The
    /// overlay counts as disposed either way, so a second call does nothing.
    /// </remarks>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(Dispose));
        if (_context == 0)
        {
            return;
        }

        (nint context, OverlayGpuObjects? gpu) = (_context, _gpu);
        (_context, _gpu) = (0, null);
        try
        {
            DestroyContext(_native, context);
        }
        finally
        {
            // Also after a throw: the overlay already counts as disposed, so no later call would free these.
            try
            {
                ReleaseClipboard();
                _textInput.Release();
            }
            finally
            {
                try
                {
                    // Even when stopping the text input throws (a window disposed first), the cursor is given back.
                    _cursor.Restore();
                }
                finally
                {
                    gpu!.Dispose();
                }
            }
        }
    }

    // A failed Create's last step: destroys the context it made and frees the clipboard buffer and handle.
    private void Undo(nint context)
    {
        try
        {
            DestroyContext(_native, context);
        }
        finally
        {
            ReleaseClipboard();
        }
    }

    /// <summary>
    /// The frame-finish step <see cref="Layout(in OverlayStats)"/> runs after building its panels: ends the ImGui frame the last
    /// <see cref="BeginFrame(in OverlayInput)"/> started with <c>ImGui.Render</c>, so its draw data and texture requests are
    /// ready, and marks the frame laid out, so the next <see cref="BeginFrame(in OverlayInput)"/> doesn't discard it.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// Under the process-wide lock. When no ImGui frame is open (before the first <see cref="BeginFrame(in OverlayInput)"/>,
    /// after a hidden or minimised one, or a second call), it makes no ImGui call.
    /// </remarks>
    internal void FinishFrame()
    {
        using ImGuiScope scope = EnterScope();
        if (_frameOpen)
        {
            ImGui.Render();
            _frameOpen = false;
            _rendered = true;
        }
    }

    /// <summary>
    /// The texture step <see cref="Record"/> runs after creating the target format's pipeline: honours the texture
    /// requests in the draw data ImGui last rendered (docs/design/debug-overlay.md section 4, "Textures").
    /// </summary>
    /// <returns>As for <see cref="TextureTable.Update"/>: success, or the first failure, logged once per kind.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <exception cref="InvalidOperationException">A request names a texture id the overlay didn't issue: an overlay bug.</exception>
    /// <remarks>Under the process-wide lock. Before the first <see cref="FinishFrame"/> there is no draw data: nothing to do.</remarks>
    internal Result UpdateTextures()
    {
        using ImGuiScope scope = EnterScope();
        return _gpu!.Textures.Update(ImGui.GetDrawData());
    }

    /// <summary>Starts one serialised use of the overlay's context; dispose the result to end it.</summary>
    /// <returns>The scope, with the overlay's context current.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    internal ImGuiScope EnterScope()
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(EnterScope));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        return new ImGuiScope(_native, _context);
    }

    /// <summary>
    /// Under the ImGui lock: unregisters <paramref name="context"/>'s clipboard callbacks and destroys it, restoring whichever
    /// context was current before.
    /// </summary>
    private static void DestroyContext(IImGuiNative native, nint context)
    {
        using Lock.Scope held = ImGuiSerialisation.Lock.EnterScope();
        nint saved = native.GetCurrentContext();
        native.SetCurrentContext(context);
        UnregisterClipboard();
        native.DestroyContext(context);

        // Destroying the current context leaves none current; never make the destroyed one current again.
        native.SetCurrentContext(saved == context ? 0 : saved);
    }

    /// <summary>
    /// Under the ImGui lock: the first native call, the version and layout check, then a new context set up as the design
    /// note says, with <paramref name="overlay"/>'s clipboard callbacks. Restores whichever context was current before, and
    /// destroys the new context on any failure.
    /// </summary>
    private static Result<nint> CreateContext(IImGuiNative native, Overlay overlay)
    {
        using Lock.Scope held = ImGuiSerialisation.Lock.EnterScope();
        nint saved = 0;
        bool restore = false;
        nint context = 0;
        try
        {
            saved = native.GetCurrentContext();
            restore = true;
            if (!native.CheckVersionAndDataLayout())
            {
                return new EngineError(
                    ErrorKind.Unsupported,
                    "Overlay.Create: the ImGui native library doesn't match the binding's version and data layout "
                    + $"(ImGui {Encoding.UTF8.GetString(ImGuiNative.Version)}).");
            }

            context = native.CreateContext();
            native.SetCurrentContext(context);
            ContextSetup.Apply();
            overlay.RegisterClipboard();
            nint created = context;
            context = 0;
            return created;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return new EngineError(
                ErrorKind.Unavailable,
                $"Overlay.Create: the ImGui native library couldn't be loaded ({e.GetType().Name}: {e.Message}).");
        }
        finally
        {
            if (context != 0)
            {
                native.DestroyContext(context);
            }

            if (restore)
            {
                native.SetCurrentContext(saved);
            }
        }
    }
}
