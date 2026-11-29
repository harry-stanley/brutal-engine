namespace BrutalEngine.Runtime;

/// <summary>
/// The process exit code a run of the host ends with, reported in <see cref="HostRunResult.ExitCode"/>. The numbers
/// are HelloWindow's (<c>samples/HelloWindow/ExitCode.cs</c>), so the samples' CI checks keep working, plus
/// <see cref="Crashed"/>. The host's <c>Run</c> entry point returns it as an <c>int</c> (docs/design/runtime.md
/// section 1).
/// </summary>
/// <remarks>
/// <see cref="ValidationMessages"/> replaces <see cref="Success"/> only: a run that already failed keeps its code.
/// Converting a value allocates nothing.
/// </remarks>
public enum HostExitCode
{
    /// <summary>The run completed and graphics validation, when it was on, reported nothing.</summary>
    Success = 0,

    /// <summary>Graphics validation was on and reported at least one error or warning; the run itself succeeded.</summary>
    ValidationMessages = 2,

    /// <summary>A fatal start-up step failed (see <see cref="HostStep"/>); the run never reached its frame loop.</summary>
    StartupFailed = 3,

    /// <summary>
    /// A fatal failure after start-up, such as a lost device that couldn't be recovered, or the leak check found leaks.
    /// </summary>
    RuntimeFailure = 4,

    /// <summary>The command line was invalid (sysexits <c>EX_USAGE</c>); nothing started.</summary>
    Usage = 64,

    /// <summary>
    /// An unhandled exception ended the run, and the host tried to write a crash report (sysexits
    /// <c>EX_SOFTWARE</c>).
    /// </summary>
    Crashed = 70,
}
