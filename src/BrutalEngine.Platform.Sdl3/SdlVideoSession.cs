using System;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Platform.Sdl3;

/// <summary>
/// SDL's video and gamepad subsystems, started for one platform (docs/design/platform.md sections 3, 9 and 11):
/// validates the options, picks the video driver for the headless mode, starts SDL video, reports the driver really in
/// use, then starts the gamepads.
/// </summary>
/// <remarks>
/// <para>
/// One per process: SDL is process-wide, so a second <see cref="Start"/> while a session is live throws. The count
/// is a primitive static updated with <see cref="Interlocked"/>, so concurrent starts can't both win.
/// </para>
/// <para>
/// <b>Gamepads are optional.</b> When SDL can't start its gamepad subsystem, the session logs a warning with SDL's
/// message and starts without gamepads. The session sets <c>SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS</c>, because by
/// default SDL disables gamepad input while the game is in the background; the input system applies its own focus rule.
/// When the hint has a value already, from the environment or another user of SDL, the session logs that at
/// <c>Information</c> and leaves it alone. When it stops, it resets the hint only if it set it and the value is still its
/// own, <c>1</c>. A <c>1</c> that another user set during the run looks the same, so that one is reset too.
/// </para>
/// <para>
/// Stopping (<see cref="Dispose"/>, or a failed start) undoes only what the session did: it releases the subsystem
/// references it took and resets the hints it set, and stops SDL (<c>SDL_Quit</c>) only when no other SDL subsystem is
/// running, so a subsystem another module started (an audio backend's) keeps running.
/// </para>
/// <para>
/// Not thread-safe otherwise. The owner starts and disposes it on its main thread (on macOS with <c>cocoa</c>, the
/// process's main thread) and makes every other SDL video call there. Starting allocates (the driver name, the
/// session, error and log text); <see cref="VideoDriver"/> and <see cref="Headless"/> don't.
/// </para>
/// </remarks>
internal sealed class SdlVideoSession : IDisposable
{
    private const string VideoDriverVariable = Sdl.Constants.HintVideoDriver;

    // The session's own value of SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS.
    private const string BackgroundEventsAllowed = "1";

    // 1 while a session is live, otherwise 0. A primitive, as the architecture tests require of static state.
    private static int _liveSessions;

    private readonly StartSteps _steps;
    private readonly LogCategory _log;
    private int _disposed;

    private SdlVideoSession(string videoDriver, HeadlessMode headless, StartSteps steps, LogCategory log)
    {
        VideoDriver = videoDriver;
        Headless = headless;
        _steps = steps;
        _log = log;
    }

    // What a start has done so far, so that stopping undoes exactly that and nothing another module started.
    [Flags]
    private enum StartSteps
    {
        None = 0,
        VideoDriverHint = 1,
        VulkanLibraryHint = 2,
        Video = 4,
        BackgroundEventsHint = 8,
        Gamepad = 16,
    }

    /// <summary>The name of the video driver SDL is using, from <c>SDL_GetCurrentVideoDriver</c>.</summary>
    public string VideoDriver { get; }

    /// <summary>The headless mode the driver in use gives, which can differ from the one requested.</summary>
    public HeadlessMode Headless { get; }

    /// <summary>Starts SDL video, then SDL's gamepads, for <paramref name="options"/>.</summary>
    /// <param name="options">The platform options; validated first.</param>
    /// <param name="sdlOptions">The SDL-specific options, or <see langword="null"/> for the defaults.</param>
    /// <param name="startGamepads">
    /// Starts SDL's gamepad subsystem and returns SDL's status: a test seam. <see langword="null"/> for
    /// <c>SDL_InitSubSystem(SDL_INIT_GAMEPAD)</c>.
    /// </param>
    /// <returns>
    /// The session, or a failure: <see cref="ErrorKind.Unsupported"/> when the requested headless mode isn't the one
    /// the driver in use gives, or (on macOS) when the <c>cocoa</c> driver would start off the process's main thread;
    /// <see cref="ErrorKind.Native"/> with SDL's message when an SDL call fails. A failed start, or one that throws,
    /// leaves SDL's video and gamepad subsystems stopped, the hints it set reset and no session live; any other SDL
    /// subsystem keeps running, and SDL itself is stopped only when none is. A gamepad subsystem that can't start isn't
    /// a failure.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An option breaks its rule (see <see cref="OptionsValidator"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">A capacity or the headless mode is out of range.</exception>
    /// <exception cref="InvalidOperationException">Another session is live.</exception>
    /// <exception cref="ObjectDisposedException">
    /// <see cref="PlatformOptions.Logger"/> is disposed. No session is left live.
    /// </exception>
    /// <exception cref="Exception">
    /// Whatever the logger's <see cref="LoggerOptions.TimeProvider"/> throws while the start or its undo writes a log
    /// line, propagated after SDL video is stopped as for a failed start; no session is left live.
    /// </exception>
    public static Result<SdlVideoSession> Start(PlatformOptions options, SdlPlatformOptions? sdlOptions, Func<byte>? startGamepads = null)
    {
        OptionsValidator.Validate(options, sdlOptions);
        if (Interlocked.CompareExchange(ref _liveSessions, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                "SDL video is already started: one platform per process. Dispose the live platform before creating another.");
        }

        StartSteps steps = StartSteps.None;
        LogCategory log = default;
        Result<SdlVideoSession> result;
        try
        {
            result = StartVideo(options, sdlOptions, startGamepads, ref steps, ref log);
        }
        catch
        {
            // Undoes the steps done before whichever one threw, so a failed start leaves SDL video stopped by
            // construction. The session ends even when the undo's log line throws.
            try
            {
                Stop(steps, log);
            }
            finally
            {
                _ = Interlocked.Exchange(ref _liveSessions, 0);
            }

            throw;
        }

        if (result.IsFailure)
        {
            _ = Interlocked.Exchange(ref _liveSessions, 0);
        }

        return result;
    }

    /// <summary>Creates a window on the calling thread, which becomes the window's owner thread.</summary>
    /// <param name="options">The window's options; validated first.</param>
    /// <returns>
    /// The window, or a failure: <see cref="ErrorKind.Unsupported"/> when this session's headless mode can't give the
    /// requested surface, <see cref="ErrorKind.NotFound"/> when the requested display isn't connected, or
    /// <see cref="ErrorKind.Native"/> with SDL's message (see <see cref="SdlPlatformWindow.Create"/>).
    /// </returns>
    /// <remarks>
    /// The session stores no thread: the platform that owns it checks its own main thread before calling. The caller
    /// disposes the window before this session. Allocates.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An option breaks its rule (see <see cref="WindowOptionsValidator"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">A content size side or an enum option is out of range.</exception>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    public Result<SdlPlatformWindow> CreateWindow(WindowOptions options)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return SdlPlatformWindow.Create(options, VideoDriver, Headless);
    }

    /// <summary>
    /// Stops SDL's gamepad and video subsystems (<c>SDL_QuitSubSystem</c>), resets the hints the session set
    /// (<c>SDL_ResetHint</c>), the gamepads' background hint only while it still has the session's value, then stops SDL
    /// (<c>SDL_Quit</c>) only when no other SDL subsystem is running, and ends the session; once, later calls do nothing.
    /// A video driver or Vulkan library hint that SDL doesn't have to reset (the environment variable of the same name
    /// refused it) is logged at <see cref="LogLevel.Debug"/>, after every SDL call. Whatever the logger's
    /// <see cref="LoggerOptions.TimeProvider"/> throws for that line propagates, after SDL video is stopped and the
    /// session ended, so another session can start.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Stop(_steps, _log);
        }
        finally
        {
            _ = Interlocked.Exchange(ref _liveSessions, 0);
        }
    }

    // Releases the subsystem references the start took and resets the hints it set, the gamepads' first, then stops SDL
    // only when no subsystem is left: SDL_Quit stops every subsystem, another module's included. Teardown returns
    // nothing to check (section 10). Every SDL call comes before the log lines, so a log call that throws (the logger's
    // TimeProvider) can't skip one.
    private static void Stop(StartSteps steps, LogCategory log)
    {
        if ((steps & StartSteps.Gamepad) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Gamepad);
        }

        // SDL_ResetHint deletes any value, whoever set it, so only while it is still the session's.
        if ((steps & StartSteps.BackgroundEventsHint) != 0 && Sdl.PInvoke.GetHint(Sdl.Constants.HintJoystickAllowBackgroundEvents) == BackgroundEventsAllowed)
        {
            // SDL has just given the value, so it has one to reset and the status says nothing new.
            _ = Sdl.PInvoke.ResetHint(Sdl.Constants.HintJoystickAllowBackgroundEvents);
        }

        if ((steps & StartSteps.Video) != 0)
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Video);
        }

        // SDL_ResetHint returns false when SDL has no such hint: the environment variable of the same name refused it
        // when it was set.
        bool videoDriverHintMissing = (steps & StartSteps.VideoDriverHint) != 0 && Sdl.PInvoke.ResetHint(VideoDriverVariable) == 0;
        bool vulkanLibraryHintMissing = (steps & StartSteps.VulkanLibraryHint) != 0 && Sdl.PInvoke.ResetHint(Sdl.Constants.HintVulkanLibrary) == 0;
        if (Sdl.PInvoke.WasInit(0) == 0)
        {
            Sdl.PInvoke.Quit();
        }

        if (videoDriverHintMissing)
        {
            LogNoHintToReset(VideoDriverVariable, log);
        }

        if (vulkanLibraryHintMissing)
        {
            LogNoHintToReset(Sdl.Constants.HintVulkanLibrary, log);
        }
    }

    private static void LogNoHintToReset(string name, LogCategory log) =>
        log.Debug($"SDL had no hint {name} to reset: the {name} environment variable overrides it.");

    private static Result<SdlVideoSession> StartVideo(
        PlatformOptions options,
        SdlPlatformOptions? sdlOptions,
        Func<byte>? startGamepads,
        ref StartSteps steps,
        ref LogCategory log)
    {
        string? requestedDriver = VideoDriverRules.HintFor(options.Headless);

        // Cocoa aborts the process when it starts off the main thread, so the check comes before SDL_Init.
        if (OperatingSystem.IsMacOS())
        {
            Result<string?> environmentDriver = ReadEnvironmentVariable(VideoDriverVariable);
            if (!environmentDriver.TryGetValue(out string? driver))
            {
                return environmentDriver.Error;
            }

            if (VideoDriverRules.MustCheckMainThread(isMacOS: true, driver, requestedDriver) && Sdl.PInvoke.IsMainThread() == 0)
            {
                return new EngineError(
                    ErrorKind.Unsupported,
                    "SDL's cocoa video driver must start on the process's main thread. Create the platform there, or use a headless mode.");
            }
        }

        log = options.Logger?.CreateCategory("Platform") ?? default;
        if (requestedDriver is not null)
        {
            // Recorded before the call: a hint set but not recorded would never be reset, while resetting one SDL refused
            // only logs.
            steps |= StartSteps.VideoDriverHint;
            _ = SetHint(VideoDriverVariable, requestedDriver, log);
        }

        if (sdlOptions?.VulkanLibraryPath is { } vulkanLibrary)
        {
            steps |= StartSteps.VulkanLibraryHint;
            _ = SetHint(Sdl.Constants.HintVulkanLibrary, vulkanLibrary, log);
        }

        Result init = SdlCheck.Check(Sdl.PInvoke.Init(SdlInitFlags.Video), "SDL_Init");
        if (init.IsFailure)
        {
            // A failed SDL_Init took no video reference, so the stop only resets the hints set above.
            Stop(steps, log);
            return init.Error;
        }

        steps |= StartSteps.Video;
        string? videoDriver = Sdl.PInvoke.GetCurrentVideoDriver();
        if (videoDriver is null)
        {
            EngineError error = SdlCheck.Error("SDL_GetCurrentVideoDriver");
            Stop(steps, log);
            return error;
        }

        HeadlessMode headless = VideoDriverRules.HeadlessFrom(videoDriver);
        if (options.Headless != HeadlessMode.None && headless != options.Headless)
        {
            Stop(steps, log);
            return new EngineError(
                ErrorKind.Unsupported,
                $"The requested headless mode needs SDL's '{requestedDriver}' video driver, but SDL is using '{videoDriver}': the {VideoDriverVariable} environment variable overrides the request. Unset it, or request HeadlessMode.None.");
        }

        StartGamepads(startGamepads, ref steps, log);
        return new SdlVideoSession(videoDriver, headless, steps, log);
    }

    // Runs last, so a start refused for its video never touches the gamepads.
    private static void StartGamepads(Func<byte>? start, ref StartSteps steps, LogCategory log)
    {
        // A value that is there already is somebody's choice, the environment's or another user's: SDL_SetHint would replace
        // one of its own priority. Recorded only when SDL took the session's, so that no other one is reset.
        if (Sdl.PInvoke.GetHint(Sdl.Constants.HintJoystickAllowBackgroundEvents) is not null)
        {
            // Not the value itself: it can be any text, line breaks included.
            string state = Sdl.PInvoke.GetHintBoolean(Sdl.Constants.HintJoystickAllowBackgroundEvents, 0) != 0 ? "on" : "off";
            log.Information($"Gamepad events in the background are {state}: the hint {Sdl.Constants.HintJoystickAllowBackgroundEvents} has a value already, from the environment or another user of SDL, and keeps it.");
        }
        else if (SetHint(Sdl.Constants.HintJoystickAllowBackgroundEvents, BackgroundEventsAllowed, log))
        {
            steps |= StartSteps.BackgroundEventsHint;
        }

        byte status = start is null ? Sdl.PInvoke.InitSubSystem(SdlInitFlags.Gamepad) : start();
        if (SdlCheck.Check(status, "SDL_InitSubSystem").TryGetError(out EngineError error))
        {
            log.Warning($"Gamepads won't work, because SDL can't start its gamepad subsystem: {error.Message}");
            return;
        }

        // Recorded only on success: a failed call took no reference, and releasing one would stop another module's.
        steps |= StartSteps.Gamepad;
    }

    // Returns whether SDL took it. A refused hint is not an error: the environment variable of the same name overrides it
    // (section 3), or another user of SDL set it with a higher priority. Logs only a refused one.
    private static bool SetHint(string name, string value, LogCategory log)
    {
        if (Sdl.PInvoke.SetHint(name, value) != 0)
        {
            return true;
        }

        log.Information($"SDL refused the hint {name}={value}: the {name} environment variable, or another user of SDL, overrides it.");
        return false;
    }

    private static Result<string?> ReadEnvironmentVariable(string name)
    {
        Result<nint> environment = SdlCheck.NotNull(Sdl.PInvoke.GetEnvironment(), "SDL_GetEnvironment");
        return environment.TryGetValue(out nint handle)
            ? Sdl.PInvoke.GetEnvironmentVariable(handle, name)
            : environment.Error;
    }
}
