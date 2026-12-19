using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// Reports a run's fatal failure (docs/design/runtime.md section 2): one <see cref="LogLevel.Critical"/> line, the
/// message box that the "Which message box" rule picks, and the exit code. A failure before any options or logger exist
/// goes through <see cref="ReportBeforeOptions(PreOptionsFailure)"/> instead (section 16).
/// </summary>
/// <remarks>
/// <para>
/// <b>Which message box.</b> None when the platform is headless (the live platform's <see cref="IPlatform.Headless"/>,
/// or <see cref="EngineOptions.Headless"/> when there is no live platform), or when the <c>CI</c> environment variable is
/// set to a non-empty value. Otherwise a live platform, default or custom, gets <see cref="IPlatform.ShowMessageBox"/>
/// with <see cref="MessageBoxKind.Error"/>. With no live platform: <see cref="HostBackends.ShowFatalError"/> if set;
/// otherwise the SDL 3 platform's fatal-error box (<see cref="SdlPlatform.TryShowFatalError"/>) when the default platform
/// was requested (<see cref="HostBackends.CreatePlatform"/> is <see langword="null"/>); otherwise nothing.
/// </para>
/// <para>
/// <b>The box</b> has the title "&lt;Application&gt; failed to start" before <see cref="HostPhase.Running"/> and
/// "&lt;Application&gt; stopped" from it, and the error's message. A box that fails (an error or an exception from
/// <see cref="IPlatform.ShowMessageBox"/>, <see langword="false"/> from a fatal-error function, or an exception from
/// one, which counts as <see langword="false"/>) is logged at <see cref="LogLevel.Warning"/> and ignored. The crash path
/// shows its own box through the same rule (<see cref="ShowBox"/>).
/// </para>
/// <para>Used on the main thread by one run; holds no state beyond its settings. Reporting allocates.</para>
/// </remarks>
internal sealed class FatalErrorReporter
{
    /// <summary>The environment variable that marks a CI run, in which no box is shown.</summary>
    public const string CiVariable = "CI";

    private readonly EngineOptions _options;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly Func<string, string, bool> _showSdlFatalError;

    /// <summary>Creates the reporter for a run, reading the real environment and showing SDL's real box.</summary>
    /// <param name="options">The run's options.</param>
    public FatalErrorReporter(EngineOptions options)
        : this(options, Environment.GetEnvironmentVariable, SdlPlatform.TryShowFatalError)
    {
    }

    /// <summary>Creates the reporter with its environment and SDL's fatal-error box replaced, for tests.</summary>
    /// <param name="options">The run's options.</param>
    /// <param name="getEnvironmentVariable">Reads an environment variable: <see langword="null"/> when it isn't set.</param>
    /// <param name="showSdlFatalError">Stands in for <see cref="SdlPlatform.TryShowFatalError"/>.</param>
    public FatalErrorReporter(
        EngineOptions options,
        Func<string, string?> getEnvironmentVariable,
        Func<string, string, bool> showSdlFatalError)
    {
        _options = options;
        _getEnvironmentVariable = getEnvironmentVariable;
        _showSdlFatalError = showSdlFatalError;
    }

    /// <summary>Logs the failure at <see cref="LogLevel.Critical"/>, shows the message box the rule picks, and returns the exit code.</summary>
    /// <param name="failure">The fatal failure.</param>
    /// <param name="phase">The host's phase when it happened.</param>
    /// <param name="livePlatform">The platform, if it started and isn't disposed yet; otherwise <see langword="null"/>.</param>
    /// <param name="log">The host's log category.</param>
    /// <returns>
    /// <see cref="HostExitCode.StartupFailed"/> before <see cref="HostPhase.Running"/>, and
    /// <see cref="HostExitCode.RuntimeFailure"/> from it (also while shutting down).
    /// </returns>
    /// <remarks>A box that fails is logged and ignored (see the class remarks).</remarks>
    public HostExitCode Report(HostFailure failure, HostPhase phase, IPlatform? livePlatform, LogCategory log)
    {
        bool running = phase >= HostPhase.Running;
        if (running)
        {
            log.Critical($"The run failed at the {failure.Step} step: {failure.Error}");
        }
        else
        {
            log.Critical($"Start-up failed at the {failure.Step} step: {failure.Error}");
        }

        string title = running ? $"{_options.Application} stopped" : $"{_options.Application} failed to start";
        ShowBox(title, failure.Error.Message, livePlatform, reason => log.Warning($"The fatal error was shown in no message box: {reason}"));
        return running ? HostExitCode.RuntimeFailure : HostExitCode.StartupFailed;
    }

    /// <summary>
    /// Reports a failure before the host starts, when no <see cref="EngineOptions"/> or logger exists
    /// (docs/design/runtime.md section 16, "Failures before the options exist"), reading the real environment and showing
    /// SDL's real box when <see cref="PreOptionsFailure.ShowFatalError"/> is <see langword="null"/>.
    /// </summary>
    /// <param name="failure">The failure.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="failure"/>'s <see cref="PreOptionsFailure.Title"/>, <see cref="PreOptionsFailure.Message"/> or
    /// <see cref="PreOptionsFailure.Arguments"/> is <see langword="null"/>.
    /// </exception>
    /// <remarks>See <see cref="ReportBeforeOptions(PreOptionsFailure, Func{string, string?}, Func{string, string, bool})"/>.</remarks>
    public static void ReportBeforeOptions(PreOptionsFailure failure) =>
        ReportBeforeOptions(failure, Environment.GetEnvironmentVariable, SdlPlatform.TryShowFatalError);

    /// <summary>
    /// Writes <paramref name="failure"/>'s message and a line break to its standard error, then shows its box unless the
    /// <c>CI</c> environment variable is set to a non-empty value or its arguments hold <c>--headless</c> or
    /// <c>--no-graphics</c> (exact, case-sensitive matches of a whole argument).
    /// </summary>
    /// <param name="failure">The failure.</param>
    /// <param name="getEnvironmentVariable">Reads an environment variable: <see langword="null"/> when it isn't set.</param>
    /// <param name="showSdlFatalError">
    /// The box used when <see cref="PreOptionsFailure.ShowFatalError"/> is <see langword="null"/>; stands in for
    /// <see cref="SdlPlatform.TryShowFatalError"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="failure"/>'s <see cref="PreOptionsFailure.Title"/>, <see cref="PreOptionsFailure.Message"/> or
    /// <see cref="PreOptionsFailure.Arguments"/> is <see langword="null"/>; thrown before anything is written.
    /// </exception>
    /// <remarks>
    /// There is no logger, so a box that returns <see langword="false"/> or throws is ignored after one more line on
    /// standard error naming why (line breaks in an exception's message become spaces). Nothing else is caught: an
    /// exception from the writer propagates. Called on the thread that runs the game; holds no state. Allocates.
    /// </remarks>
    public static void ReportBeforeOptions(
        PreOptionsFailure failure,
        Func<string, string?> getEnvironmentVariable,
        Func<string, string, bool> showSdlFatalError)
    {
        string title = failure.Title ?? throw NullField(nameof(PreOptionsFailure.Title), nameof(failure));
        string message = failure.Message ?? throw NullField(nameof(PreOptionsFailure.Message), nameof(failure));
        IReadOnlyList<string> arguments = failure.Arguments ?? throw NullField(nameof(PreOptionsFailure.Arguments), nameof(failure));

        TextWriter standardError = failure.StandardError ?? Console.Error;
        standardError.WriteLine(message);
        if (!string.IsNullOrEmpty(getEnvironmentVariable(CiVariable)) || HoldsHeadlessOption(arguments))
        {
            return;
        }

        ShowFatalError(
            failure.ShowFatalError ?? showSdlFatalError,
            title,
            message,
            reason => standardError.WriteLine($"The fatal error was shown in no message box: {reason.ReplaceLineEndings(" ")}"));
    }

    /// <summary>
    /// Shows an error box with <paramref name="title"/> and <paramref name="message"/> if the rule picks one (see the
    /// class remarks), and hands the reason of a box that failed to <paramref name="onFailure"/>.
    /// </summary>
    /// <param name="title">The box's title.</param>
    /// <param name="message">The box's text.</param>
    /// <param name="livePlatform">The platform, if it started and isn't disposed yet; otherwise <see langword="null"/>.</param>
    /// <param name="onFailure">
    /// Told why no box was shown when one was asked for: the platform's box returned an error or threw, or the fatal-error
    /// function returned <see langword="false"/> or threw. Not called when the rule picks no box.
    /// </param>
    /// <remarks>An exception from the platform's box or the fatal-error function is caught and handed on as a reason.</remarks>
    public void ShowBox(string title, string message, IPlatform? livePlatform, Action<string> onFailure)
    {
        HeadlessMode headless = livePlatform?.Headless ?? _options.Headless;
        if (headless != HeadlessMode.None || !string.IsNullOrEmpty(_getEnvironmentVariable(CiVariable)))
        {
            return;
        }

        if (livePlatform is not null)
        {
            try
            {
                if (livePlatform.ShowMessageBox(new MessageBoxRequest(MessageBoxKind.Error, title, message)).TryGetError(out EngineError error))
                {
                    onFailure($"the platform's message box failed: {error}");
                }
            }
#pragma warning disable CA1031 // A throwing box is ignored like a failed one (docs/design/runtime.md sections 2 and 6): any exception is reported instead.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                onFailure($"the platform's message box threw {exception.GetType().FullName}: {exception.Message}");
            }

            return;
        }

        Func<string, string, bool>? showFatalError = _options.Backends.ShowFatalError
            ?? (_options.Backends.CreatePlatform is null ? _showSdlFatalError : null);
        if (showFatalError is not null)
        {
            ShowFatalError(showFatalError, title, message, onFailure);
        }
    }

    // The exception for a pre-options failure whose field is null.
    private static ArgumentException NullField(string field, string paramName) => new($"The failure's {field} is null.", paramName);

    // Calls a fatal-error function and hands the reason to onFailure when it returns false or throws.
    private static void ShowFatalError(Func<string, string, bool> showFatalError, string title, string message, Action<string> onFailure)
    {
        try
        {
            if (!showFatalError(title, message))
            {
                onFailure("the fatal-error function returned false.");
            }
        }
#pragma warning disable CA1031 // The rule treats a throwing ShowFatalError like false (docs/design/runtime.md sections 2 and 16): any exception is reported instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            onFailure($"the fatal-error function threw {exception.GetType().FullName}: {exception.Message}");
        }
    }

    // Whether the process arguments hold --headless or --no-graphics as a whole argument, matched as the command line
    // matches option names (ordinal, case-sensitive).
    private static bool HoldsHeadlessOption(IReadOnlyList<string> arguments)
    {
        foreach (string argument in arguments)
        {
            if (argument is "--headless" or "--no-graphics")
            {
                return true;
            }
        }

        return false;
    }
}
