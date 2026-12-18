using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Platform.Sdl3;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// A failure before the host starts and before any <see cref="EngineOptions"/> or logger exists, for
/// <see cref="FatalErrorReporter.ReportBeforeOptions(PreOptionsFailure)"/> (docs/design/runtime.md section 16,
/// "Failures before the options exist").
/// </summary>
/// <param name="Title">The message box's title, such as "&lt;name&gt; failed to start". Must not be <see langword="null"/>.</param>
/// <param name="Message">The failure's message, written to standard error and shown in the box. Must not be <see langword="null"/>.</param>
/// <param name="Arguments">
/// The process arguments, read only for <c>--headless</c> and <c>--no-graphics</c>, which suppress the box. Must not be
/// <see langword="null"/>. Not copied: the report reads it once, on the calling thread.
/// </param>
/// <param name="ShowFatalError">
/// Shows the box with a title and a message and returns whether it was shown; <see langword="null"/> for SDL 3's
/// fatal-error box (<see cref="SdlPlatform.TryShowFatalError"/>).
/// </param>
/// <param name="StandardError">Where the message and a failed box's line go; <see langword="null"/> for <see cref="Console.Error"/>.</param>
/// <remarks>An immutable value; <c>default</c> holds <see langword="null"/> references, which the report rejects.</remarks>
internal readonly record struct PreOptionsFailure(
    string Title,
    string Message,
    IReadOnlyList<string> Arguments,
    Func<string, string, bool>? ShowFatalError,
    TextWriter? StandardError);
