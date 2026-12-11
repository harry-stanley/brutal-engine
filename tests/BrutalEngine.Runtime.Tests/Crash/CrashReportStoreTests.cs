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

    [Fact]
    public void SameSecond_SecondReportGetsSuffix()
    {
        string directory = Path.Join(_root, "crashes");

        Result<string> first = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "first");
        Result<string> second = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "second caf\u00e9");
        Result<string> third = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "third");

        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r.txt"), first.Value);
        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r-2.txt"), second.Value);
        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r-3.txt"), third.Value);
        Assert.Equal("first", File.ReadAllText(first.Value));
        Assert.Equal(Encoding.UTF8.GetBytes("second caf\u00e9"), File.ReadAllBytes(second.Value));
        Assert.Equal("third", File.ReadAllText(third.Value));
        Assert.Equal(3, Directory.GetFiles(directory).Length);
    }

    [Theory]
    [InlineData(1, "crash-20260101-000000-r-2.txt")]
    [InlineData(4, "crash-20260101-000000-r-5.txt")]
    [InlineData(8, "crash-20260101-000000-r-9.txt")] // the last name inside the bound
    public void Write_NamesTaken_UsesTheNextFreeSuffix(int taken, string expected)
    {
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;
        List<string> names = TakenNames(directory, taken);

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report");

        Assert.Equal(Path.Join(directory, expected), written.Value);
        Assert.Equal("report", File.ReadAllText(written.Value));
        Assert.All(names, name => Assert.Equal(name, File.ReadAllText(Path.Join(directory, name))));
        Assert.Equal(taken + 1, Directory.GetFiles(directory).Length);
    }

    [Fact]
    public void Write_AllNineNamesTaken_IoErrorNamingTheLast()
    {
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;
        List<string> names = TakenNames(directory, 9);

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report");

        Assert.Equal(ErrorKind.Io, written.Error.Kind);
        Assert.Equal(
            $"Writing '{Path.Join(directory, "crash-20260101-000000-r-9.txt")}' failed: crash-20260101-000000-r.txt and its suffixed names up to -9 are all taken.",
            written.Error.Message);
        Assert.All(names, name => Assert.Equal(name, File.ReadAllText(Path.Join(directory, name))));
        Assert.Equal(9, Directory.GetFiles(directory).Length);
    }

    [Fact]
    public void Write_DirectoryTakesTheName_UsesNextSuffix()
    {
        string directory = Path.Join(_root, "crashes");
        _ = Directory.CreateDirectory(Path.Join(directory, "crash-20260101-000000-r.txt"));

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report");

        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r-2.txt"), written.Value);
        Assert.Equal("report", File.ReadAllText(written.Value));
    }

    [Fact]
    public void NameTakenBetweenCheckAndCreate_UsesNextSuffix()
    {
        // Another writer creates the name after the store saw it free and before the store opens it.
        string directory = Path.Join(_root, "crashes");
        List<string> creating = [];

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report", path =>
        {
            creating.Add(path);
            if (creating.Count == 1)
            {
                File.WriteAllText(path, "racer");
            }
        });

        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r-2.txt"), written.Value);
        Assert.Equal("report", File.ReadAllText(written.Value));
        Assert.Equal("racer", File.ReadAllText(Path.Join(directory, "crash-20260101-000000-r.txt")));
        Assert.Equal([Path.Join(directory, "crash-20260101-000000-r.txt"), Path.Join(directory, "crash-20260101-000000-r-2.txt")], creating);
    }

    [Fact]
    public void Write_NameAlreadyTaken_SkippedBeforeCreate()
    {
        // A name that exists at the check is skipped there: the create (and the seam before it) only sees free names.
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;
        File.WriteAllText(Path.Join(directory, "crash-20260101-000000-r.txt"), "earlier");
        List<string> creating = [];

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report", creating.Add);

        Assert.Equal(Path.Join(directory, "crash-20260101-000000-r-2.txt"), written.Value);
        Assert.Equal([Path.Join(directory, "crash-20260101-000000-r-2.txt")], creating);
        Assert.Equal("earlier", File.ReadAllText(Path.Join(directory, "crash-20260101-000000-r.txt")));
    }

    [Theory]
    [InlineData("crash-20260101-000000-r.txt", "crash-20260101-000000-r-2.txt")]
    [InlineData("crash-20260101-000000-r-2.txt", "crash-20260101-000000-r-3.txt")]
    [InlineData("crash-20260101-000000-r-2.txt", "crash-20260101-000000-r-9.txt")]
    [InlineData("crash-20251231-235959-q-2.txt", "crash-20260101-000000-r.txt")]
    public void CompareReportNames_OlderFirstInBothArgumentOrders(string older, string newer)
    {
        Assert.True(CrashReportStore.CompareReportNames(older, newer) < 0);
        Assert.True(CrashReportStore.CompareReportNames(newer, older) > 0);
        Assert.Equal(0, CrashReportStore.CompareReportNames(newer, newer));
    }

    [Fact]
    public void Write_CreateFailsForAnotherReason_IoErrorWithoutRetry()
    {
        // The folder disappears before the open: that failure isn't a taken name, so no other name is tried.
        string directory = Path.Join(_root, "crashes");
        List<string> creating = [];

        Result<string> written = CrashReportStore.Write(directory, "crash-20260101-000000-r.txt", "report", path =>
        {
            creating.Add(path);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        });

        Assert.Equal(ErrorKind.Io, written.Error.Kind);
        Assert.StartsWith($"Writing '{Path.Join(directory, "crash-20260101-000000-r.txt")}' failed: ", written.Error.Message, StringComparison.Ordinal);
        Assert.Equal([Path.Join(directory, "crash-20260101-000000-r.txt")], creating);
        Assert.False(Directory.Exists(directory));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // only the newest other, the -2 of the same second, stays
    [InlineData(3)]
    [InlineData(4)] // the unsuffixed report of the earlier second goes before its -2
    [InlineData(5)] // an exact fit: nothing goes
    public void Retention_CountsSuffixedReports(int maxReports)
    {
        string directory = Directory.CreateDirectory(Path.Join(_root, "crashes")).FullName;

        // Oldest first: within one second, a run's unsuffixed report came before its -2, which came before its -3.
        string[] oldestFirst = ["crash-20251231-235959-q.txt", "crash-20251231-235959-q-2.txt", "crash-20260101-000000-r.txt", "crash-20260101-000000-r-2.txt"];
        foreach (string name in oldestFirst)
        {
            File.WriteAllText(Path.Join(directory, name), name);
        }

        File.WriteAllText(Path.Join(directory, "crash-20260101-000000-r-3.txt"), "new");

        Result trimmed = CrashReportStore.Trim(directory, "crash-20260101-000000-r-3.txt", maxReports);

        Assert.True(trimmed.IsSuccess);
        List<string> kept = [.. oldestFirst.TakeLast(maxReports - 1), "crash-20260101-000000-r-3.txt"];
        Assert.Equal(kept.Order(StringComparer.Ordinal), Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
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

    // Writes the first `count` names of crash-20260101-000000-r.txt (the unsuffixed name, then -2, -3, ...), each holding
    // its own name.
    private static List<string> TakenNames(string directory, int count)
    {
        List<string> names = [.. Enumerable.Range(1, count).Select(n => n == 1 ? "crash-20260101-000000-r.txt" : $"crash-20260101-000000-r-{n}.txt")];
        foreach (string name in names)
        {
            File.WriteAllText(Path.Join(directory, name), name);
        }

        return names;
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
