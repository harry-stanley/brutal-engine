using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging.Sinks;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// What the host already holds when it writes a crash report (docs/design/runtime.md section 6): the failure, where
/// the run was, the start-up facts, the frame timings and the logs. <see cref="CrashReportWriter"/> formats it.
/// </summary>
/// <remarks>
/// Exactly one of <see cref="Exception"/> and <see cref="Error"/> is set. The writer only reads the referenced objects
/// (the frame clock's counters, the ring, the memory sink's copy), never the platform or the device.
/// </remarks>
internal sealed record CrashReportInput
{
    /// <summary>The run's options: organisation, application, version, headless mode and fixed update rate.</summary>
    public required EngineOptions Options { get; init; }

    /// <summary>When the failure happened.</summary>
    public required DateTimeOffset Time { get; init; }

    /// <summary>The run's identifier.</summary>
    public required string RunId { get; init; }

    /// <summary>The host step the run had reached.</summary>
    public required HostStep Step { get; init; }

    /// <summary>The host phase the run was in.</summary>
    public required HostPhase Phase { get; init; }

    /// <summary>The frame number the run had reached.</summary>
    public required long FrameNumber { get; init; }

    /// <summary>The exception that ended the run, or <see langword="null"/> when <see cref="Error"/> is set.</summary>
    public Exception? Exception { get; init; }

    /// <summary>The fatal error that ended the run, or <see langword="null"/> when <see cref="Exception"/> is set.</summary>
    public HostFailure? Error { get; init; }

    /// <summary>The system facts captured at start-up.</summary>
    public required StartupFacts Facts { get; init; }

    /// <summary>The last frame deltas, or <see langword="null"/> before the loop's ring exists.</summary>
    public FrameTimingRing? FrameTimes { get; init; }

    /// <summary>The frame clock, for its spiral and step counts, or <see langword="null"/> before it exists.</summary>
    public FixedStepClock? Clock { get; init; }

    /// <summary>The memory log tail, or <see langword="null"/> before it exists.</summary>
    public MemoryLogSink? LogTail { get; init; }

    /// <summary>The log file's path, or <see langword="null"/> when there is no log file.</summary>
    public string? LogFilePath { get; init; }

    /// <summary>The log file sink's fault, or <see langword="null"/> when it hasn't faulted.</summary>
    public EngineError? LogFileFault { get; init; }
}
