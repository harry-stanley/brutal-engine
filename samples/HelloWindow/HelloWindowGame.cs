using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// The game: a clear-colour scene (<see cref="SceneModule"/>) after the host's BRUTAL splash, plus the sample options'
/// checks. Main thread only, as the host calls it.
/// </summary>
/// <param name="options">The sample's options.</param>
internal sealed class HelloWindowGame(SampleOptions options) : Game
{
    private ResizeExerciser? _resizer;

    /// <summary>Whether <c>--exercise-resize</c> ran and the platform refused one of its resizes.</summary>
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
    /// The process's exit code: <paramref name="host"/>, except that a refused resize turns a passing run, or one with
    /// only validation messages, into <see cref="HostExitCode.RuntimeFailure"/> (the run didn't do what its options
    /// required). A run that failed otherwise keeps its code.
    /// </summary>
    /// <param name="host">The host's exit code.</param>
    /// <param name="resizeFailed"><see cref="ResizeFailed"/> after the run.</param>
    /// <returns>The exit code.</returns>
    public static HostExitCode ExitCode(HostExitCode host, bool resizeFailed) =>
        resizeFailed && host is HostExitCode.Success or HostExitCode.ValidationMessages ? HostExitCode.RuntimeFailure : host;

    /// <inheritdoc/>
    public override void ConfigureModules(ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules.Add(new SceneModule());
        if (options.ExerciseResize)
        {
            _resizer = new ResizeExerciser();
            modules.Add(_resizer);
        }
    }

    /// <summary>Checks <c>--require-driver</c> against the device's driver; a mismatch fails start-up (exit code 3).</summary>
    /// <param name="context">The run's context.</param>
    /// <returns>Success, or a <see cref="ErrorKind.NotFound"/> naming both drivers.</returns>
    public override Result Initialize(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (options.RequireDriver is not { } required)
        {
            return Result.Success;
        }

        string? driver = context.Graphics?.Adapter.Driver;
        return string.Equals(driver, required, StringComparison.OrdinalIgnoreCase)
            ? Result.Success
            : new EngineError(ErrorKind.NotFound, $"--require-driver {required}: the device's driver is {driver ?? "none (no graphics device)"}.");
    }
}
