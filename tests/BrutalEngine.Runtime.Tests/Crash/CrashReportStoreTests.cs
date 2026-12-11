using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Crash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>
/// The crash folder on disk (docs/design/runtime.md section 6, "Location"): the file name, the write, and the retention
/// that keeps only the newest <see cref="CrashReportOptions.MaxReports"/> reports.
/// </summary>
public sealed class CrashReportStoreTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("brutal-crash-store-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void FileName_UtcInvariant()
    {
        // 03:04:05 at +05:00 is 22:04:05 UTC the day before; the Thai culture's Buddhist calendar would write 2569.
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("th-TH");
        try
        {
            string name = CrashReportStore.FileName(new DateTimeOffset(2026, 1, 2, 3, 4, 5, 678, TimeSpan.FromHours(5)), "abc");

            Assert.Equal("crash-20260101-220405-abc.txt", name);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Write_MissingDirectory_CreatedAndUtf8WithoutBom()
    {
        string directory = Path.Join(_root, "user", "crashes");

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-a.txt", "Crash in caf\u00e9\n");

        Assert.Equal(Path.Join(directory, "crash-20260101-000000-a.txt"), written.Value);
        Assert.Equal(Encoding.UTF8.GetBytes("Crash in caf\u00e9\n"), File.ReadAllBytes(written.Value));
    }

    [Fact]
    public void Write_DirectoryIsAFile_IoError()
    {
        string directory = Path.Join(_root, "crashes");
        File.WriteAllText(directory, "");

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-a.txt", "text");

        Assert.Equal(ErrorKind.Io, written.Error.Kind);
        Assert.StartsWith($"Writing '{Path.Join(directory, "crash-20260101-000000-a.txt")}' failed: ", written.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 3)] // two old reports go, the newest two stay with the new one
    [InlineData(2, 3)] // an exact fit: nothing goes
    [InlineData(4, 1)] // only the new one stays
    [InlineData(0, 1)]
    [InlineData(25, 10)] // well past the default
    public void Retention_KeepsNewest(int existing, int maxReports)
    {
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;
        List<string> old = [.. Enumerable.Range(1, existing).Select(day => $"crash-2025{day / 28 + 1:00}{day % 28 + 1:00}-120000-{day:x32}.txt")];
        foreach (string name in old)
        {
            File.WriteAllText(Path.Join(directory, name), name);
        }

        // On Windows, a hidden report counts too (the listing must not skip hidden or system files).
        if (OperatingSystem.IsWindows() && old.Count > 0)
        {
            File.SetAttributes(Path.Join(directory, old[0]), FileAttributes.Hidden | FileAttributes.System);
        }

        // Files that aren't reports, and a directory named like one, are never touched.
        string[] others = ["crash-20200101-000000-x.log", "Crash-20200101-000000-x.txt", "notes.txt", "crash-20200101-000000-x.txt.bak", "acrash-20200101-000000-x.txt"];
        foreach (string name in others)
        {
            File.WriteAllText(Path.Join(directory, name), name);
        }

        _ = Directory.CreateDirectory(Path.Join(directory, "crash-20190101-000000-d.txt"));
        string current = CrashReportStore.Write(directory, "crash-20260101-000000-new.txt", "new").Value;

        Result trimmed = CrashReportStore.Trim(directory, Path.GetFileName(current), maxReports);

        Assert.True(trimmed.IsSuccess);
        List<string> kept = [.. old.Order(StringComparer.Ordinal).TakeLast(maxReports - 1), "crash-20260101-000000-new.txt"];
        Assert.Equal([.. kept, .. others, "crash-20190101-000000-d.txt"], Names(directory));
    }

    [Fact]
    public void Retention_CurrentOlderThanOthers_StillKept()
    {
        // A clock set back: the report just written sorts first, and the oldest of the others goes instead.
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;
        foreach (string name in (string[])["crash-20270101-000000-a.txt", "crash-20270102-000000-b.txt"])
        {
            File.WriteAllText(Path.Join(directory, name), name);
        }

        _ = CrashReportStore.Write(directory, "crash-20260101-000000-new.txt", "new").Value;

        Assert.True(CrashReportStore.Trim(directory, "crash-20260101-000000-new.txt", 2).IsSuccess);
        Assert.Equal(["crash-20260101-000000-new.txt", "crash-20270102-000000-b.txt"], Names(directory));
    }

    [Fact]
    public void Trim_MissingDirectory_IoError()
    {
        string directory = Path.Join(_root, "missing");

        Result trimmed = CrashReportStore.Trim(directory, "crash-20260101-000000-new.txt", 2);

        Assert.Equal(ErrorKind.Io, trimmed.Error.Kind);
        Assert.StartsWith($"Removing old crash reports from '{directory}' failed: ", trimmed.Error.Message, StringComparison.Ordinal);
    }

    // The folder's entries (files and directories) by name, the reports first in name order, then the rest as listed in
    // the test.
    private static List<string> Names(string directory)
    {
        List<string> names = [.. Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions { AttributesToSkip = 0 }).Select(entry => Path.GetFileName(entry))];
        static bool IsReport(string name) => name.StartsWith("crash-", StringComparison.Ordinal) && name.EndsWith(".txt", StringComparison.Ordinal) && name != "crash-20190101-000000-d.txt";
        string[] rest = ["crash-20200101-000000-x.log", "Crash-20200101-000000-x.txt", "notes.txt", "crash-20200101-000000-x.txt.bak", "acrash-20200101-000000-x.txt", "crash-20190101-000000-d.txt"];
        return [.. names.Where(IsReport).Order(StringComparer.Ordinal), .. rest.Where(names.Contains)];
    }
}
