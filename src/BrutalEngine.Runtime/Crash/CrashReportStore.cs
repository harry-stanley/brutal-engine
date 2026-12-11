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

    // The unsuffixed name and -2 to -9: single-digit suffixes keep the name order (without the extension) oldest first.
    private const int MaxNames = 9;

    /// <summary>
    /// The report's file name: <c>crash-&lt;yyyyMMdd-HHmmss&gt;-&lt;run id&gt;.txt</c>, the time in UTC. When that name is
    /// taken, <see cref="Write(string, string, string)"/> adds a suffix before the extension.
    /// </summary>
    /// <param name="time">When the failure happened.</param>
    /// <param name="runId">The run's identifier.</param>
    /// <returns>The file name, without a directory.</returns>
    public static string FileName(DateTimeOffset time, string runId) =>
        Prefix + time.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + runId + Extension;

    /// <summary>
    /// Creates <paramref name="directory"/> if it is missing and writes <paramref name="text"/> as UTF-8 into a new file
    /// named <paramref name="fileName"/>, or, when that name is taken, the first free name of <c>-2</c> to <c>-9</c> added
    /// before the extension (<c>crash-20260101-120000-&lt;run id&gt;-2.txt</c>). Each file is created only if it doesn't
    /// exist, so a report never replaces another, even one created by a writer racing this one.
    /// </summary>
    /// <param name="directory">The crash folder, fully qualified.</param>
    /// <param name="fileName">The report's file name (<see cref="FileName"/>).</param>
    /// <param name="text">The report's text.</param>
    /// <returns>
    /// The report's full path, or an <see cref="ErrorKind.Io"/> error naming the path and what failed: all nine names
    /// taken (naming the last), or the first failure that isn't a taken name, after which no other name is tried.
    /// </returns>
    public static Result<string> Write(string directory, string fileName, string text) =>
        Write(directory, fileName, text, static _ => { });

    /// <summary>
    /// <see cref="Write(string, string, string)"/>, calling <paramref name="beforeCreate"/> with each free-looking path
    /// after the check that it doesn't exist and before the file is created: the tests' seam for a racing writer.
    /// </summary>
    /// <param name="directory">The crash folder, fully qualified.</param>
    /// <param name="fileName">The report's file name (<see cref="FileName"/>).</param>
    /// <param name="text">The report's text.</param>
    /// <param name="beforeCreate">Called with the full path about to be created.</param>
    /// <returns>As <see cref="Write(string, string, string)"/>.</returns>
    internal static Result<string> Write(string directory, string fileName, string text, Action<string> beforeCreate)
    {
        string path = Path.Join(directory, fileName);
        try
        {
            _ = Directory.CreateDirectory(directory);
            string stem = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            for (int n = 1; n <= MaxNames; n++)
            {
                path = n == 1 ? Path.Join(directory, fileName) : Path.Join(directory, stem + "-" + n.ToString(CultureInfo.InvariantCulture) + extension);
                if (Path.Exists(path))
                {
                    continue;
                }

                beforeCreate(path);
                FileStream stream;
                try
                {
                    stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (Path.Exists(path))
                {
                    // Taken between the check and the create: try the next name.
                    continue;
                }

                // StreamWriter's default encoding is UTF-8 without a byte order mark, as File.WriteAllText writes.
                using (StreamWriter writer = new(stream))
                {
                    writer.Write(text);
                }

                return path;
            }

            return new EngineError(ErrorKind.Io, $"Writing '{path}' failed: {fileName} and its suffixed names up to -{MaxNames} are all taken.");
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
    /// always keeping <paramref name="keep"/>: the others are ordered by name without the extension, which starts with the
    /// time they were written, and puts a name's suffixed reports after it in suffix order (<c>-2</c> after the unsuffixed
    /// name, <c>-3</c> after <c>-2</c>). Hidden and system files count too; directories and other files are left alone.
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

            // Oldest first; the newest maxReports - 1 stay beside the report just written. Compared without the extension,
            // a name sorts before its own suffixed names; with it, "x-2.txt" would sort before "x.txt" ('-' is below '.').
            others.Sort(CompareReportNames);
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

    /// <summary>
    /// Trim's order of two report names, oldest first: ordinal, without the <c>.txt</c> extension, so a name sorts before
    /// its own suffixed names and <c>-2</c> before <c>-3</c>.
    /// </summary>
    /// <param name="a">A report's file name, ending with <c>.txt</c>.</param>
    /// <param name="b">Another report's file name, ending with <c>.txt</c>.</param>
    /// <returns>Negative when <paramref name="a"/> is older, positive when it is newer, zero when the names are equal.</returns>
    internal static int CompareReportNames(string a, string b) =>
        a.AsSpan(0, a.Length - Extension.Length).CompareTo(b.AsSpan(0, b.Length - Extension.Length), StringComparison.Ordinal);
}
