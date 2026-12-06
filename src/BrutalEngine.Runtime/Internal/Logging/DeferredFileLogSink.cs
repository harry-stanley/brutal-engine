using System;
using System.Globalization;
using System.Text;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;

namespace BrutalEngine.Runtime.Internal.Logging;

/// <summary>
/// The host's log-file sink, whose directory is known only after the logger exists (docs/design/runtime.md section 7):
/// it drops entries until <see cref="Attach"/> hands it the file, then forwards every entry to it.
/// </summary>
/// <remarks>
/// <para>
/// Until it is attached, the memory tail holds the entries it drops. <see cref="Attach"/> writes into the file, in
/// order: a line naming how many entries the tail had already overwritten (only when it had), then every entry the
/// tail holds, oldest first; only then does it forward. So each boot entry reaches the file once, before any later
/// entry, provided nothing logs from another thread while it attaches (the host attaches on the main thread, before
/// it starts anything that logs from another thread).
/// </para>
/// <para>
/// Thread-safe: every member takes the sink's lock. Owns the file sink once attached: <see cref="Dispose"/> disposes it.
/// <see cref="Write"/> and <see cref="Flush"/> allocate nothing themselves; <see cref="Attach"/> allocates.
/// </para>
/// </remarks>
internal sealed class DeferredFileLogSink : ILogSink, IDisposable
{
    // The category of the dropped-count line: the host's.
    private const string DroppedCategory = "Runtime";

    private readonly Lock _lock = new();
    private RotatingFileLogSink? _file;
    private bool _disposed;

    /// <summary>The sink's file, once attached; <see langword="null"/> before.</summary>
    public RotatingFileLogSink? File
    {
        get
        {
            lock (_lock)
            {
                return _file;
            }
        }
    }

    /// <summary>The file sink's <see cref="RotatingFileLogSink.Fault"/>; <see langword="null"/> before attaching.</summary>
    public EngineError? Fault => File?.Fault;

    /// <summary>Whether <see cref="Dispose"/> has run.</summary>
    public bool IsDisposed
    {
        get
        {
            lock (_lock)
            {
                return _disposed;
            }
        }
    }

    /// <summary>Replays the tail into the file, after the dropped-count line if the tail overflowed, then forwards to it.</summary>
    /// <param name="file">The file sink; owned by this sink from now on.</param>
    /// <param name="tail">The memory tail that holds the entries logged so far.</param>
    /// <param name="now">The time stamped on the dropped-count line.</param>
    /// <exception cref="InvalidOperationException">The sink is already attached.</exception>
    /// <exception cref="ObjectDisposedException">The sink is disposed.</exception>
    public void Attach(RotatingFileLogSink file, MemoryLogSink tail, DateTimeOffset now)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_file is not null)
            {
                throw new InvalidOperationException("The log file is already attached.");
            }

            long dropped = tail.DroppedCount;
            if (dropped > 0)
            {
                string message = string.Create(CultureInfo.InvariantCulture, $"{dropped} earlier boot entries didn't fit in the memory tail");
                file.Write(new LogEntry
                {
                    Level = LogLevel.Warning,
                    Category = DroppedCategory,
                    Timestamp = now,
                    ThreadId = Environment.CurrentManagedThreadId,
                    Message = Encoding.UTF8.GetBytes(message),
                });
            }

            var records = new MemoryLogRecord[tail.CapacityEntries];
            int count = tail.CopyTo(records, new byte[tail.CapacityBytes]);
            for (int i = 0; i < count; i++)
            {
                ref readonly MemoryLogRecord record = ref records[i];
                file.Write(new LogEntry
                {
                    Level = record.Level,
                    Category = record.Category,
                    Timestamp = record.Timestamp,
                    ThreadId = record.ThreadId,
                    Message = record.Message.Span,
                    CallerFilePath = record.CallerFilePath,
                    CallerLineNumber = record.CallerLineNumber,
                });
            }

            // Forwarding starts only now, after the replay, so no later entry is written before a boot entry.
            _file = file;
        }
    }

    /// <summary>Forwards the entry to the file once attached; drops it before.</summary>
    /// <param name="entry">The entry.</param>
    /// <exception cref="ObjectDisposedException">The sink is disposed.</exception>
    public void Write(scoped in LogEntry entry)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _file?.Write(in entry);
        }
    }

    /// <summary>Flushes the file once attached; does nothing before.</summary>
    /// <exception cref="ObjectDisposedException">The sink is disposed.</exception>
    public void Flush()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _file?.Flush();
        }
    }

    /// <summary>Disposes the file, if attached. Later calls do nothing.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _file?.Dispose();
        }
    }
}
