using System;
using System.IO;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Internal.CommandLine;

namespace BrutalEngine.Runtime;

/// <summary>
/// Runs a game: starts the engine in the documented order, runs the frame loop until the game or the user asks to exit,
/// and shuts down in reverse (docs/design/runtime.md sections 1, 2 and 4). A game's <c>Main</c> is one line:
/// <c>return GameHost.Run&lt;MyGame&gt;(new EngineOptions { Organization = "Acme", Application = "Rocket" });</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Misuse</b> throws before anything starts: <see langword="null"/> or invalid options, and a second run with the
/// default SDL 3 platform while one is live in the process (SDL allows one platform per process). Every other way a run
/// can end is reported in its <see cref="HostRunResult"/>: a fatal
/// start-up step that fails ends it with <see cref="HostExitCode.StartupFailed"/> and <see cref="HostRunResult.Failure"/>
/// naming the step, after the steps that completed were undone in reverse.
/// </para>
/// <para>
/// <b>The command line.</b> After the options are checked, the host parses <see cref="EngineOptions.CommandLine"/>
/// against the engine's options (<c>--headless</c>, <c>--no-graphics</c>, <c>--frames &lt;n&gt;</c>,
/// <c>--size &lt;w&gt;x&lt;h&gt;</c>, <c>--gpu &lt;selection&gt;</c>, <c>--validation</c>,
/// <c>--vulkan-loader &lt;path&gt;</c>, <c>--log-level &lt;level&gt;</c> and <c>--user-data &lt;dir&gt;</c>) and applies
/// them over the options from code; the run, and <see cref="EngineContext.Options"/>, use the result. An unknown,
/// repeated or bad option, a missing value, or <c>--headless</c> with <c>--no-graphics</c> is a usage error: the host
/// writes one line naming the argument and the usage text to standard error and returns
/// <see cref="HostExitCode.Usage"/> with a <see cref="HostRunResult.Failure"/> at <see cref="HostStep.Configure"/>
/// (<see cref="ErrorKind.InvalidData"/>) before anything starts. <c>--log-level</c> sets the minimum level of the host's logger
/// over <see cref="LoggingOptions.MinimumLevel"/>.
/// </para>
/// <para>
/// <b>Graphics.</b> Unless the run is <see cref="HeadlessMode.NoSurface"/>, the host creates the graphics backend (the
/// Vulkan backend unless <see cref="HostBackends.Graphics"/> gives one) before the platform, which gets its Vulkan loader
/// (the default platform only), then the main window from <see cref="EngineOptions.Window"/>, then the graphics device
/// with that window and its swapchain. Shutdown destroys the swapchain, runs the device's leak check (with the leak check
/// on), disposes the device, then the window, then the platform. Graphics validation that reported an error or a warning
/// turns a run that otherwise succeeded into <see cref="HostExitCode.ValidationMessages"/>.
/// </para>
/// <para>
/// <b>The frame loop</b> starts in <see cref="HostPhase.Running"/>, with the frame clock rebased so start-up time isn't
/// simulated. Each frame pumps the platform's events, advances <see cref="EngineContext.FrameClock"/> to the platform
/// clock's time, runs the world's <c>FixedUpdate</c> schedule once per fixed step with the fixed delta, then
/// <c>Update</c> and <c>PostUpdate</c> once with the frame's delta. With a window it then renders (below), and the present
/// paces the loop; without a surface it waits for events (<see cref="IPlatform.WaitForEvents"/>) until the next fixed
/// step is due: the rest of the step that remained at the frame's timestamp, less the time the frame took since. A frame
/// that took longer waits zero, which only checks for events; the loop never sleeps on the wall clock. A pumped
/// <see cref="PlatformEventKind.QuitRequested"/>, a pumped <see cref="PlatformEventKind.WindowCloseRequested"/> for the
/// main window (not for another window, nor for any window when the run has no main window), or
/// <see cref="EngineContext.RequestExit"/> ends the run after the current frame, and so does reaching
/// <see cref="EngineOptions.FrameLimit"/> frames, counted in <see cref="HostRunResult.FramesRun"/>.
/// </para>
/// <para>
/// <b>Frame modules.</b> Each started module that also implements <see cref="IFrameModule"/> gets its frame hooks, in
/// start order: <see cref="IFrameModule.BeginFrame"/> after the frame's event pump, before the schedules run, and
/// <see cref="IFrameModule.EndFrame"/> at the end of the frame. With a window, each frame renders after the schedules:
/// the device's <c>BeginFrame</c>, every frame module's <see cref="IFrameModule.Extract"/>, then every
/// <see cref="IFrameModule.Prepare"/>, the swapchain image's acquire, every <see cref="IFrameModule.Record"/> with its
/// <see cref="RenderTarget"/> (also without an image, for a minimised or skipped frame), and <c>SubmitFrame</c>. After an
/// acquire reports a lost surface, the host destroys and recreates the swapchain; a failed recreation ends the run with
/// <see cref="HostExitCode.RuntimeFailure"/> and a <see cref="HostRunResult.Failure"/> at <see cref="HostStep.Running"/>.
/// </para>
/// <para>
/// <b>Fatal failures</b> are logged at <see cref="Core.Logging.LogLevel.Critical"/> and shown in a message box with the
/// error before the completed steps are undone: through the live platform's <see cref="IPlatform.ShowMessageBox"/>,
/// or, with no live platform, <see cref="HostBackends.ShowFatalError"/> if set, otherwise, for the default platform,
/// <see cref="SdlPlatform.TryShowFatalError"/> (docs/design/runtime.md section 2, "Which message box"). No box is shown
/// when the platform is headless or the <c>CI</c> environment variable is set to a non-empty value. The run ends with
/// <see cref="HostExitCode.StartupFailed"/> for a failure before the frame loop and
/// <see cref="HostExitCode.RuntimeFailure"/> for one from it.
/// </para>
/// <para>
/// <b>The leak check</b> (<see cref="EngineOptions.LeakCheck"/>) tracks the engine allocator, which the world and the
/// graphics device use. Native memory still allocated after both are disposed, and GPU objects still alive when the
/// device's check runs, are logged at <see cref="Core.Logging.LogLevel.Error"/> and turn a run that otherwise succeeded,
/// or only had validation messages, into <see cref="HostExitCode.RuntimeFailure"/>; a run that already failed keeps its
/// code and failure. <see cref="HostExitCode"/> describes every code.
/// </para>
/// <para>
/// <b>Crashes.</b> An exception from the game, a module, a system, the shutdown or the engine itself (also
/// <see cref="OutOfMemoryException"/>, on a best-effort basis) ends the run with <see cref="HostExitCode.Crashed"/> and
/// <see cref="HostRunResult.CrashException"/>. Nothing that could touch game state, the GPU or the platform runs after
/// one: no <see cref="IGame.Shutdown"/>, no module stop, no disposal of the world, the device or the platform. The host
/// writes a crash report from what it already holds (<see cref="EngineOptions.CrashReports"/>,
/// <see cref="HostRunResult.CrashReportPath"/>), shows a message box by the rule above, titled "&lt;Application&gt;
/// stopped unexpectedly" (unless <see cref="CrashReportOptions.ShowMessageBox"/> is off), then flushes and disposes its
/// log sinks. Each of those stages is guarded, so a crash never throws out of <c>Run</c> or <c>Execute</c>; a stage
/// that fails writes one line to standard error. An exception that no code catches on another thread gets a report too,
/// with no box, from a handler the run registers on <see cref="AppDomain.UnhandledException"/> after the logger starts
/// and removes when it ends; the runtime then ends the process.
/// </para>
/// <para>
/// <b>Threads.</b> The thread that calls <c>Run</c> or <c>Execute</c> is the run's main thread: every game and module
/// callback and every schedule runs on it, and the call returns when the run ends. Runs with a custom
/// <see cref="HostBackends.CreatePlatform"/> may run on several threads at once; each has its own state. The only state
/// shared between runs is the count of live runs with the default platform. Start-up and shutdown allocate.
/// </para>
/// </remarks>
public static class GameHost
{
    // The runs with the default SDL 3 platform that are live in this process. The one static field the static-state rule
    // allows the host (docs/design/runtime.md section 10): a primitive, changed only with Interlocked.
    private static int _liveSdlRuns;

    /// <summary>Creates a <typeparamref name="TGame"/>, runs it with <see cref="Execute(IGame, EngineOptions)"/>, and returns the exit code.</summary>
    /// <typeparam name="TGame">The game type, created with its parameterless constructor before the options are checked.</typeparam>
    /// <param name="options">The run's options.</param>
    /// <returns>The run's <see cref="HostRunResult.ExitCode"/> as an <see langword="int"/>, the process exit code.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    public static int Run<TGame>(EngineOptions options)
        where TGame : IGame, new() => (int)Execute<TGame>(options).ExitCode;

    /// <summary>Creates a <typeparamref name="TGame"/> and runs it with <see cref="Execute(IGame, EngineOptions)"/>.</summary>
    /// <typeparam name="TGame">The game type, created with its parameterless constructor before the options are checked.</typeparam>
    /// <param name="options">The run's options.</param>
    /// <returns>How the run ended.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Execute(IGame, EngineOptions)"/>.</exception>
    public static HostRunResult Execute<TGame>(EngineOptions options)
        where TGame : IGame, new() => Execute(new TGame(), options);

    /// <summary>
    /// Runs <paramref name="game"/> on the calling thread: the start-up steps of <see cref="HostStep"/> in order, the
    /// frame loop until an exit is requested or <see cref="EngineOptions.FrameLimit"/> frames ran, then shutdown in
    /// reverse.
    /// </summary>
    /// <param name="game">The game. Not owned: the host never disposes it.</param>
    /// <param name="options">
    /// The run's options, checked before anything starts; its command line is applied over them (see the class remarks).
    /// </param>
    /// <returns>How the run ended; <see cref="HostExitCode.Usage"/> for a bad command line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="game"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">An option breaks its rule (see <see cref="EngineOptions"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">A numeric option is out of range (see <see cref="EngineOptions"/>).</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="HostBackends.CreatePlatform"/> is <see langword="null"/> (the default SDL 3 platform) and another run
    /// with the default platform is live in this process.
    /// </exception>
    public static HostRunResult Execute(IGame game, EngineOptions options) =>
        Execute(game, options, ref _liveSdlRuns, CreateSdlPlatform, HostRun.CreateVulkanBackend);

    /// <summary>
    /// <see cref="Execute(IGame, EngineOptions)"/> with the live-run count, the default platform's factory and standard
    /// error passed in, so tests can count runs of a stand-in for the default platform without starting SDL and capture
    /// what a usage error prints. The stand-in gets no SDL options, and the default graphics backend is the Vulkan backend.
    /// </summary>
    /// <param name="game">The game.</param>
    /// <param name="options">The run's options.</param>
    /// <param name="liveSdlRuns">The count of live runs with the default platform, changed only with <see cref="Interlocked"/>.</param>
    /// <param name="createSdlPlatform">Creates the default platform when <see cref="HostBackends.CreatePlatform"/> is <see langword="null"/>.</param>
    /// <param name="standardError">
    /// Where a usage error and the usage text go; <see langword="null"/> for <see cref="Console.Error"/>.
    /// </param>
    /// <returns>How the run ended.</returns>
    internal static HostRunResult Execute(
        IGame game,
        EngineOptions options,
        ref int liveSdlRuns,
        Func<PlatformOptions, Result<IPlatform>> createSdlPlatform,
        TextWriter? standardError = null) =>
        Execute(game, options, ref liveSdlRuns, (platformOptions, _) => createSdlPlatform(platformOptions), HostRun.CreateVulkanBackend, standardError);

    /// <summary>
    /// <see cref="Execute(IGame, EngineOptions)"/> with the live-run count, both default backends' factories and standard
    /// error passed in, so tests can see the options the host builds for the default backends.
    /// </summary>
    /// <param name="game">The game.</param>
    /// <param name="options">The run's options.</param>
    /// <param name="liveSdlRuns">The count of live runs with the default platform, changed only with <see cref="Interlocked"/>.</param>
    /// <param name="createSdlPlatform">
    /// Creates the default platform when <see cref="HostBackends.CreatePlatform"/> is <see langword="null"/>, with the SDL
    /// options that carry the graphics backend's Vulkan loader path.
    /// </param>
    /// <param name="createVulkanBackend">
    /// Creates the default graphics backend when <see cref="HostBackends.Graphics"/> is <see langword="null"/>, returning it
    /// with its loader path.
    /// </param>
    /// <param name="standardError">
    /// Where a usage error, the usage text and the crash path's failed stages go; <see langword="null"/> for
    /// <see cref="Console.Error"/>.
    /// </param>
    /// <param name="listProjectOption">
    /// Whether the usage text printed after a usage error lists <c>--project &lt;dir&gt;</c>
    /// (<see cref="UsageText.WithProject"/>), for a run through a project entry point that takes that option out of the
    /// arguments; <see langword="false"/> prints <see cref="UsageText.Text"/>, as <see cref="Run{TGame}"/> and the other
    /// <c>Execute</c> overloads do.
    /// </param>
    /// <returns>How the run ended.</returns>
    internal static HostRunResult Execute(
        IGame game,
        EngineOptions options,
        ref int liveSdlRuns,
        Func<PlatformOptions, SdlPlatformOptions, Result<IPlatform>> createSdlPlatform,
        Func<VulkanBackendOptions, Result<(IGraphicsBackend Backend, string? LoaderPath)>> createVulkanBackend,
        TextWriter? standardError = null,
        bool listProjectOption = false)
    {
        ArgumentNullException.ThrowIfNull(game);
        OptionsValidator.Validate(options);

        // Configure: the command line over the code's options, before the headless check sees them and before any
        // platform is created or the live-run count claimed.
        if (!EngineCommandLine.TryParse(options, out EngineCommandLine? commandLine, out CommandLineError? usageError))
        {
            TextWriter error = standardError ?? Console.Error;
            error.WriteLine(usageError.Message);
            error.WriteLine(listProjectOption ? UsageText.WithProject : UsageText.Text);
            return new HostRunResult
            {
                ExitCode = HostExitCode.Usage,
                Failure = new HostFailure(HostStep.Configure, usageError.ToEngineError()),
            };
        }

        options = commandLine.Options;

        // A custom platform gets no Vulkan loader path; the default one gets the graphics backend's in its SDL options.
        Func<PlatformOptions, Result<IPlatform>>? createPlatform = options.Backends.CreatePlatform;
        if (createPlatform is not null)
        {
            return new HostRun(game, options, (platformOptions, _) => createPlatform(platformOptions), createVulkanBackend, logLevel: commandLine.LogLevel)
            {
                StandardError = standardError ?? Console.Error,
            }.Run();
        }

        // Claimed only from 0 to 1, so a rejected run never changes the count and can't turn away a later run.
        if (Interlocked.CompareExchange(ref liveSdlRuns, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                "Another run with the default SDL 3 platform is live in this process; SDL allows one platform per process.");
        }

        try
        {
            return new HostRun(
                game,
                options,
                (platformOptions, loaderPath) => createSdlPlatform(platformOptions, new SdlPlatformOptions { VulkanLibraryPath = loaderPath }),
                createVulkanBackend,
                logLevel: commandLine.LogLevel)
            {
                StandardError = standardError ?? Console.Error,
            }.Run();
        }
        finally
        {
            _ = Interlocked.Decrement(ref liveSdlRuns);
        }
    }

    private static Result<IPlatform> CreateSdlPlatform(PlatformOptions options, SdlPlatformOptions sdlOptions)
    {
        Result<SdlPlatform> created = SdlPlatform.Create(options, sdlOptions);
        return created.TryGetValue(out SdlPlatform? platform) ? platform : created.Error;
    }
}
