using System.Collections.Generic;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Runtime;

/// <summary>
/// The host logger's settings: its minimum level and which sinks it writes to (docs/design/runtime.md section 7).
/// </summary>
/// <remarks>
/// <para>
/// The host always keeps the memory tail (<see cref="EngineContext.LogTail"/>); the console and the log file can be
/// turned off. The log file is <c>engine.log</c> in the <c>logs</c> folder of the user data directory, or of
/// <c>Path.Join(Path.GetTempPath(), Organization, Application)</c> when the run has no user data directory. It
/// receives every entry logged before that directory was known, from the memory tail.
/// </para>
/// <para>
/// An immutable record: the host reads it once, at the <see cref="HostStep.Logging"/> step. Safe to share between
/// threads. Creating one allocates; reading it doesn't. Equality compares <see cref="AdditionalSinks"/> by reference.
/// </para>
/// </remarks>
public sealed record LoggingOptions
{
    /// <summary>
    /// The host logger's minimum level. Default <see cref="LogLevel.Information"/>; any defined <see cref="LogLevel"/>.
    /// The command line's <c>--log-level</c> wins over it.
    /// </summary>
    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;

    /// <summary>Whether the host writes to standard output and error (a console sink). Default <see langword="true"/>.</summary>
    public bool Console { get; init; } = true;

    /// <summary>Whether the host writes the rotating log file. Default <see langword="true"/>.</summary>
    public bool File { get; init; } = true;

    /// <summary>The most entries the memory tail keeps. Default 1000; at least 1.</summary>
    public int MemoryTailEntries { get; init; } = 1000;

    /// <summary>
    /// The most message bytes the memory tail keeps, over all its entries. Default 256 KiB; at least 64.
    /// </summary>
    public int MemoryTailBytes { get; init; } = 256 * 1024;

    /// <summary>
    /// The game's own sinks, which receive every entry the host logger accepts. Default empty. No entry may be
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// Not owned: the host never disposes them. The logger flushes them when it is disposed, last at shutdown, so the
    /// caller keeps them usable until the run returns. The list is held by reference, not copied, until the
    /// <see cref="HostStep.Logging"/> step.
    /// </remarks>
    public IReadOnlyList<ILogSink> AdditionalSinks { get; init; } = [];
}
