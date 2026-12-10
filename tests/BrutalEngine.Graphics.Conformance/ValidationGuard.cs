using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics.Vulkan;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The suite's validation and log rules (docs/design/graphics.md section 15, "Validation-clean"), applied by
/// <see cref="ConformanceFixture"/> after every test: each check appends one line per violation to a list.
/// </summary>
internal static class ValidationGuard
{
    /// <summary>The category backends log validation messages under (the Vulkan backend's <c>ValidationSink</c>).</summary>
    public const string ValidationCategory = "Graphics.Validation";

    /// <summary>
    /// Gets the Vulkan validation messages every conformance device tolerates: the explicit allow-list the testing
    /// strategy requires (docs/05-testing-strategy.md, "GPU testing without GPUs"). The backend logs an allowed message
    /// at <c>Debug</c> and never counts it as an error or a warning, so nothing here sees it.
    /// </summary>
    /// <remarks>
    /// One entry per line, each with the reason as its <see cref="ValidationAllowance.Reason"/> and a comment naming the
    /// message (its VUID or name, the layer versions and drivers that report it). The number is the layer's
    /// <c>messageIdNumber</c>, read from the message's log line, never computed. Empty: no message is tolerated.
    /// </remarks>
    public static ReadOnlyMemory<ValidationAllowance> VulkanAllowList => Array.Empty<ValidationAllowance>();

    /// <summary>Appends a violation when a device's validation counters aren't both zero.</summary>
    /// <param name="device">The device's description for the message.</param>
    /// <param name="statistics">The device's counters, read before it is disposed.</param>
    /// <param name="violations">The list to append to.</param>
    public static void CheckCounters(string device, GraphicsStatistics statistics, List<string> violations)
    {
        if (statistics.ValidationErrors != 0 || statistics.ValidationWarnings != 0)
        {
            violations.Add($"{device}: {statistics.ValidationErrors} validation errors and {statistics.ValidationWarnings} validation warnings.");
        }
    }

    /// <summary>
    /// Appends a violation for every validation message at <see cref="LogLevel.Warning"/> or above, for every other
    /// record at <see cref="LogLevel.Error"/> or above (a device's <c>Dispose</c> logs each object it found alive, the
    /// backend its own leaks), and for records the sink dropped, which could have been either.
    /// </summary>
    /// <param name="records">Every record the fixture's sink kept, oldest first.</param>
    /// <param name="dropped">The number of records the sink overwrote.</param>
    /// <param name="violations">The list to append to.</param>
    public static void CheckLog(ReadOnlySpan<MemoryLogRecord> records, long dropped, List<string> violations)
    {
        foreach (MemoryLogRecord record in records)
        {
            bool validation = record.Category == ValidationCategory;
            if (record.Level >= LogLevel.Error || (validation && record.Level >= LogLevel.Warning))
            {
                string kind = validation ? "validation message" : "error logged";
                violations.Add($"{kind} ({record.Level} {record.Category}): {Encoding.UTF8.GetString(record.Message.Span)}");
            }
        }

        if (dropped != 0)
        {
            violations.Add($"the log sink dropped {dropped} records, which could have been validation messages or errors.");
        }
    }
}
