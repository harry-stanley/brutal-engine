using System;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// The game: a clear-colour scene (<see cref="SceneModule"/>) after the host's BRUTAL splash, plus the modules for the
/// sample's options. Main thread only, as the host calls it.
/// </summary>
/// <param name="options">The sample's options.</param>
internal sealed class HelloWindowGame(SampleOptions options) : Game
{
    private ResizeExerciser? _resizer;

    /// <summary>Whether <c>--exercise-resize</c> ran and didn't make both of its resizes (<see cref="ResizeExerciser.Failed"/>).</summary>
    public bool ResizeFailed => _resizer?.Failed == true;

    /// <summary>The host's options for a run of the sample: its names and the engine's share of the command line.</summary>
    /// <param name="options">The sample's options.</param>
    /// <returns>New options; everything else keeps the engine's defaults. Allocates.</returns>
    public static EngineOptions CreateEngineOptions(SampleOptions options) => new()
    {
        Organization = "BrutalEngine",
        Application = "HelloWindow",
        CommandLine = options.EngineArguments,
    };

    /// <summary>
    /// The process's exit code: <paramref name="host"/>, except that a failed resize exerciser turns a passing run, or one
    /// with only validation messages, into <see cref="HostExitCode.RuntimeFailure"/> (the run didn't do what its options
    /// required). A run that failed otherwise keeps its code.
    /// </summary>
    /// <param name="host">The host's exit code.</param>
    /// <param name="resizeFailed"><see cref="ResizeFailed"/> after the run.</param>
    /// <returns>The exit code.</returns>
    public static HostExitCode ExitCode(HostExitCode host, bool resizeFailed) =>
        resizeFailed && host is HostExitCode.Success or HostExitCode.ValidationMessages ? HostExitCode.RuntimeFailure : host;

    /// <summary>
    /// Registers the modules: <see cref="DriverCheck"/> first with <c>--require-driver</c>, so a mismatch fails before any
    /// other module starts; then the scene; then <see cref="ResizeExerciser"/> with <c>--exercise-resize</c>.
    /// </summary>
    /// <param name="modules">The run's module registry.</param>
    public override void ConfigureModules(ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        if (options.RequireDriver is { } driver)
        {
            modules.Add(new DriverCheck(driver));
        }

        modules.Add(new SceneModule());
        if (options.ExerciseResize)
        {
            _resizer = new ResizeExerciser();
            modules.Add(_resizer);
        }
    }
}
