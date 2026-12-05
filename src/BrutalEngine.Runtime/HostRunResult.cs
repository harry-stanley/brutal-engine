using System;
using System.Collections.Generic;

namespace BrutalEngine.Runtime;

/// <summary>
/// How a run of the host ended: the exit code, the fatal failure or crash if there was one, how many frames ran, the
/// steady-state allocation measurement and the degradations the run continued after (docs/design/runtime.md
/// section 1).
/// </summary>
/// <remarks>
/// <para>
/// The host creates one when a run ends. Only <see cref="ExitCode"/> is required; the other properties default to no
/// failure, no crash, no frames and no degradations. Equality is the record's: it compares
/// <see cref="CrashException"/> and <see cref="Degradations"/> by reference.
/// </para>
/// <para>
/// An immutable record, safe to share between threads, as long as nobody modifies the <see cref="Degradations"/> list
/// it holds (see there). Creating one allocates; reading it doesn't. Its
/// <see cref="object.ToString"/> is the compiler-generated record form, which formats the numbers with the current
/// culture.
/// </para>
/// </remarks>
public sealed record HostRunResult
{
    /// <summary>The process exit code of the run.</summary>
    public required HostExitCode ExitCode { get; init; }

    /// <summary>The fatal failure that ended the run, or <see langword="null"/> when there was none.</summary>
    public HostFailure? Failure { get; init; }

    /// <summary>
    /// The unhandled exception that ended the run (with <see cref="HostExitCode.Crashed"/>), or <see langword="null"/>
    /// when it didn't crash.
    /// </summary>
    public Exception? CrashException { get; init; }

    /// <summary>
    /// The full path of the crash report the host wrote, or <see langword="null"/>: no crash, crash reports disabled, or
    /// the report couldn't be written.
    /// </summary>
    public string? CrashReportPath { get; init; }

    /// <summary>The number of frames the frame loop ran. Default 0.</summary>
    public long FramesRun { get; init; }

    /// <summary>
    /// The managed bytes the main thread allocated over the measured steady-state frames (docs/design/runtime.md
    /// section 4). Default 0.
    /// </summary>
    public long SteadyStateAllocatedBytes { get; init; }

    /// <summary>
    /// The number of steady-state frames <see cref="SteadyStateAllocatedBytes"/> was measured over: the frames that
    /// weren't marked non-steady (docs/design/runtime.md section 4). Default 0.
    /// </summary>
    public long SteadyStateFrames { get; init; }

    /// <summary>
    /// The degradable failures the run continued after, in the order they happened. Default empty.
    /// </summary>
    /// <remarks>
    /// Held by reference: the result doesn't copy the list, so whoever creates the result must not modify the list
    /// afterwards. The host builds it from an array of its own.
    /// </remarks>
    public IReadOnlyList<HostFailure> Degradations { get; init; } = [];
}
