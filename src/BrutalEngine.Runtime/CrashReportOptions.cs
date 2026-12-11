namespace BrutalEngine.Runtime;

/// <summary>
/// The crash reports a run writes (docs/design/runtime.md section 6): whether they are written, how many are kept, and
/// whether a crash shows a message box.
/// </summary>
/// <remarks>
/// <para>
/// A report goes to <c>&lt;user data&gt;/crashes/crash-&lt;yyyyMMdd-HHmmss&gt;-&lt;run id&gt;.txt</c>, or under the
/// temporary fallback directory when the run has no user data directory. The host writes one when an unhandled
/// exception ends the run (exit code <see cref="HostExitCode.Crashed"/>), when a failed device recovery ends it, and,
/// with no message box, when an exception on another thread is about to end the process.
/// </para>
/// <para>
/// The host validates it with the rest of <see cref="EngineOptions"/> and throws
/// <see cref="System.ArgumentOutOfRangeException"/> for a <see cref="MaxReports"/> outside 1 to 1000, naming the
/// property. An immutable record, safe to share between threads. Creating one allocates; reading it doesn't.
/// </para>
/// </remarks>
public sealed record CrashReportOptions
{
    /// <summary>
    /// Whether the host writes crash reports. Default <see langword="true"/>. With <see langword="false"/> a crash still
    /// ends the run with <see cref="HostExitCode.Crashed"/>, and <see cref="HostRunResult.CrashReportPath"/> is
    /// <see langword="null"/>.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// How many reports the crash folder keeps, from 1 to 1000. Default 10. After each write, only the newest
    /// <see cref="MaxReports"/> files named <c>crash-*.txt</c> remain: newest by the time in their names, with the report
    /// just written always kept.
    /// </summary>
    public int MaxReports { get; init; } = 10;

    /// <summary>
    /// Whether a crash on the main thread shows a message box after the report is written. Default
    /// <see langword="true"/>. Even then, no box is shown when the platform is headless or the <c>CI</c> environment
    /// variable is set (docs/design/runtime.md section 2, "Which message box").
    /// </summary>
    public bool ShowMessageBox { get; init; } = true;
}
