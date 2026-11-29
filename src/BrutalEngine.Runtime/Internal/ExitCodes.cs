using System;

namespace BrutalEngine.Runtime.Internal;

/// <summary>The host's rules for combining exit codes (docs/design/runtime.md section 1).</summary>
/// <remarks>Stateless and thread-safe; allocates nothing unless it throws.</remarks>
internal static class ExitCodes
{
    /// <summary>
    /// Applies the graphics validation result to a run's exit code: <see cref="HostExitCode.ValidationMessages"/>
    /// replaces <see cref="HostExitCode.Success"/> only, so a run that already failed keeps its code.
    /// </summary>
    /// <param name="code">The exit code the run reached without validation.</param>
    /// <param name="validationReportedMessages">
    /// <see langword="true"/> when graphics validation was on and reported at least one error or warning.
    /// </param>
    /// <returns>
    /// <see cref="HostExitCode.ValidationMessages"/> when <paramref name="code"/> is <see cref="HostExitCode.Success"/>
    /// and <paramref name="validationReportedMessages"/> is <see langword="true"/>; otherwise <paramref name="code"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="code"/> isn't a <see cref="HostExitCode"/> member.
    /// </exception>
    public static HostExitCode WithValidation(HostExitCode code, bool validationReportedMessages)
    {
        // An explicit member list rather than Enum.IsDefined, which uses reflection: the values aren't contiguous.
        if (code is not (HostExitCode.Success or HostExitCode.ValidationMessages or HostExitCode.StartupFailed
            or HostExitCode.RuntimeFailure or HostExitCode.Usage or HostExitCode.Crashed))
        {
            throw new ArgumentOutOfRangeException(nameof(code), code, "The value isn't a HostExitCode member.");
        }

        return code == HostExitCode.Success && validationReportedMessages ? HostExitCode.ValidationMessages : code;
    }
}
