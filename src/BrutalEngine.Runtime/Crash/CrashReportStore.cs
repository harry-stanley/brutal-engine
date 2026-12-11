using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// The crash folder on disk (docs/design/runtime.md section 6, "Location"): the report's file name, the write with
/// <c>System.IO</c> (not the VFS, so it works while things are failing), and the retention of the newest reports.
/// </summary>
/// <remarks>
/// Reports are the files whose names start with <c>crash-</c> and end with <c>.txt</c>, compared ordinally (so with
/// case). Every method catches what the file system throws and returns it as an <see cref="ErrorKind.Io"/> error, so
/// the crash path never throws from here. Stateless; safe to call from any thread, though two calls trimming one folder
/// at once may both try to delete the same file (the second then fails). Allocates.
/// </remarks>
internal static class CrashReportStore
{
    /// <summary>The name of the crash folder under the user data directory or the fallback directory.</summary>
    public const string FolderName = "crashes";

    private const string Prefix = "crash-";
    private const string Extension = ".txt";

    /// <summary>The report's file name: <c>crash-&lt;yyyyMMdd-HHmmss&gt;-&lt;run id&gt;.txt</c>, the time in UTC.</summary>
    /// <param name="time">When the failure happened.</param>
    /// <param name="runId">The run's identifier.</param>
    /// <returns>The file name, without a directory.</returns>
    public static string FileName(DateTimeOffset time, string runId) =>
        Prefix + time.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + runId + Extension;

    /// <summary>Creates <paramref name="directory"/> if it is missing and writes <paramref name="text"/> as UTF-8 into the file.</summary>
    /// <param name="directory">The crash folder, fully qualified.</param>
    /// <param name="fileName">The report's file name (<see cref="FileName"/>); an existing file of that name is replaced.</param>
    /// <param name="text">The report's text.</param>
    /// <returns>The report's full path, or an <see cref="ErrorKind.Io"/> error naming it and what failed.</returns>
    public static Result<string> Write(string directory, string fileName, string text)
    {
        string path = Path.Join(directory, fileName);
        try
        {
            _ = Directory.CreateDirectory(directory);
            File.WriteAllText(path, text);
            return path;
        }
#pragma warning disable CA1031 // The crash path must not throw (docs/design/runtime.md section 6): every failure becomes the stage's error.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return new EngineError(ErrorKind.Io, $"Writing '{path}' failed: {exception.Message}", exception.HResult);
        }
    }

    /// <summary>
    /// Deletes the oldest reports in <paramref name="directory"/> until at most <paramref name="maxReports"/> remain,
    /// always keeping <paramref name="keep"/>: the others are ordered by name, which starts with the time they were
    /// written. Hidden and system files count too; directories and other files are left alone.
    /// </summary>
    /// <param name="directory">The crash folder.</param>
    /// <param name="keep">The file name of the report just written.</param>
    /// <param name="maxReports">How many reports may remain, from 1.</param>
    /// <returns>Success, or an <see cref="ErrorKind.Io"/> error for the first listing or deletion that failed.</returns>
    public static Result Trim(string directory, string keep, int maxReports)
    {
        try
        {
            List<string> others = [];
            foreach (string file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions { AttributesToSkip = 0 }))
            {
                string name = Path.GetFileName(file);
                if (name != keep && name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(Extension, StringComparison.Ordinal))
                {
                    others.Add(name);
                }
            }

            // Oldest first; the newest maxReports - 1 stay beside the report just written.
            others.Sort(StringComparer.Ordinal);
            for (int i = 0; i < others.Count - (maxReports - 1); i++)
            {
                File.Delete(Path.Join(directory, others[i]));
            }

            return Result.Success;
        }
#pragma warning disable CA1031 // The crash path must not throw (docs/design/runtime.md section 6): every failure becomes the stage's error.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            return new EngineError(ErrorKind.Io, $"Removing old crash reports from '{directory}' failed: {exception.Message}", exception.HResult);
        }
    }
}
