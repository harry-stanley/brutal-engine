using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;

namespace BrutalEngine.Runtime.Internal.Logging;

/// <summary>
/// The host's logger and the sinks it creates from <see cref="LoggingOptions"/> (docs/design/runtime.md section 7).
/// </summary>
/// <remarks>
/// <para>
/// The logger writes to the console sink (if <see cref="LoggingOptions.Console"/>), the memory tail, the deferred file
/// sink (if <see cref="LoggingOptions.File"/>) and then each of <see cref="LoggingOptions.AdditionalSinks"/>, in that
/// order. Its minimum level is the command line's, else <see cref="LoggingOptions.MinimumLevel"/>.
/// </para>
/// <para>
/// <see cref="Dispose"/> flushes and disposes the logger, then disposes the sinks created here (the console and file
/// sinks); never the additional sinks, and the memory tail stays readable. Used on the host's main thread.
/// </para>
/// </remarks>
internal sealed class HostLogging : IDisposable
{
    /// <summary>Creates the logger and its sinks.</summary>
    /// <param name="options">The logging options, already validated.</param>
    /// <param name="commandLineLevel">The command line's <c>--log-level</c>; <see langword="null"/> without it.</param>
    /// <param name="console">The console sink's options; <see langword="null"/> for the standard streams.</param>
    public HostLogging(LoggingOptions options, LogLevel? commandLineLevel, ConsoleLogSinkOptions? console = null)
    {
        List<ILogSink> sinks = [];
        if (options.Console)
        {
            Console = new ConsoleLogSink(console ?? new ConsoleLogSinkOptions());
            sinks.Add(Console);
        }

        Tail = new MemoryLogSink(options.MemoryTailEntries, options.MemoryTailBytes);
        sinks.Add(Tail);
        if (options.File)
        {
            File = new DeferredFileLogSink();
            sinks.Add(File);
        }

        sinks.AddRange(options.AdditionalSinks);
        Logger = new Logger(new LoggerOptions { MinimumLevel = commandLineLevel ?? options.MinimumLevel, Sinks = sinks });
    }

    /// <summary>The host's logger.</summary>
    public Logger Logger { get; }

    /// <summary>The memory tail, with the capacities from the options.</summary>
    public MemoryLogSink Tail { get; }

    /// <summary>The console sink; <see langword="null"/> when <see cref="LoggingOptions.Console"/> is off.</summary>
    public ConsoleLogSink? Console { get; }

    /// <summary>The deferred file sink; <see langword="null"/> when <see cref="LoggingOptions.File"/> is off.</summary>
    public DeferredFileLogSink? File { get; }

    /// <summary>The log file's fault; <see langword="null"/> while it is healthy, unattached or off.</summary>
    public EngineError? FileFault => File?.Fault;

    /// <summary>
    /// Attaches the log file in <c>Path.Join(directory, "logs")</c>, replaying the memory tail into it; does nothing
    /// when <see cref="LoggingOptions.File"/> is off. An I/O failure leaves the file faulted (<see cref="FileFault"/>).
    /// </summary>
    /// <param name="directory">A fully qualified directory: the user data directory, or the fallback.</param>
    public void AttachFile(string directory) =>
        File?.Attach(
            new RotatingFileLogSink(new RotatingFileLogSinkOptions { Directory = Path.Join(directory, "logs") }),
            Tail,
            TimeProvider.System.GetUtcNow());

    /// <summary>Flushes and disposes the logger, then the console and file sinks. Later calls do nothing.</summary>
    public void Dispose()
    {
        Logger.Dispose();
        Console?.Dispose();
        File?.Dispose();
    }
}
