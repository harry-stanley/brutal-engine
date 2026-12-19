using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using BrutalEngine.Cook.Archive;
using BrutalEngine.Cook.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

/// <summary>One entry as an archive records it. Zip entries have no owner, so they read as 0 and empty names.</summary>
internal sealed record ArchivedEntry(
    string Name, DateTime Time, UnixFileMode Mode, int Uid, int Gid, string UserName, string GroupName, string? Content);

/// <summary>A scratch folder to archive, runs of the verb with a fake environment, and their captured output.</summary>
internal sealed class ArchiveScratch : IDisposable
{
    private readonly TempDirectory _temp = new();

    public ArchiveScratch()
    {
        Folder = _temp.Combine("in");
        Directory.CreateDirectory(Folder);
    }

    /// <summary>Gets the folder the runs archive.</summary>
    public string Folder { get; }

    public StringWriter Stdout { get; } = new();

    public StringWriter Stderr { get; } = new();

    /// <summary>Gets or sets what the fake environment holds for <c>SOURCE_DATE_EPOCH</c> (null: unset).</summary>
    public string? SourceDateEpoch { get; set; }

    /// <summary>Gets how many times the verb read the fake environment.</summary>
    public int EnvironmentReads { get; private set; }

    public string Combine(string relative) => _temp.Combine(relative);

    /// <summary>Creates a file holding its own relative path, and its directories.</summary>
    /// <returns>The file's full path.</returns>
    public string AddFile(string relative, string? folder = null)
    {
        string path = Path.Combine(folder ?? Folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative);
        return path;
    }

    public string AddDirectory(string relative) => Directory.CreateDirectory(Path.Combine(Folder, relative)).FullName;

    /// <summary>Sets a file's or directory's mode on disk; Windows has none, so there it does nothing.</summary>
    public static void SetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>Marks a dot-named entry hidden on Windows, as Unix reports dot names.</summary>
    public static void Hide(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
    }

    public CookExitCode Run(params string[] args) => ArchiveCommand.Run(args, Stdout, Stderr, ReadEnvironment);

    /// <summary>Archives <see cref="Folder"/> under the root <c>r</c>, with the extra options given.</summary>
    public CookExitCode Archive(string format, string output, params string[] options) =>
        Run(["--format", format, "--root", "r", "-o", output, .. options, Folder]);

    /// <summary>Asserts a run wrote neither the archive nor a <c>.tmp</c> file, and printed no path.</summary>
    public void AssertNothingWritten(string output)
    {
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".tmp"));
        Assert.Empty(Stdout.ToString());
    }

    public void Dispose()
    {
        _temp.Dispose();
        Stdout.Dispose();
        Stderr.Dispose();
    }

    private string? ReadEnvironment(string name)
    {
        EnvironmentReads++;
        return name == "SOURCE_DATE_EPOCH" ? SourceDateEpoch : null;
    }
}

/// <summary>Reads archives back with the BCL readers, and their raw header fields.</summary>
internal static class ArchiveReader
{
    public static List<ArchivedEntry> Read(string path, string format) => format == "zip" ? ReadZip(path) : ReadTar(path);

    /// <summary>The raw ustar name and prefix fields of each header, in order.</summary>
    public static List<(string Name, string Prefix)> TarNameFields(string path)
    {
        byte[] tar = Gunzip(path);
        var fields = new List<(string Name, string Prefix)>();
        // A directory's name field can be empty (its trailing '/' is where the split falls): headers end at a zero block.
        for (int offset = 0; tar.AsSpan(offset, 512).ContainsAnyExcept((byte)0);)
        {
            fields.Add((Field(tar, offset, 100), Field(tar, offset + 345, 155)));
            int size = Convert.ToInt32(Field(tar, offset + 124, 12).Trim(), 8);
            offset += 512 + ((size + 511) / 512 * 512);
        }

        return fields;
    }

    /// <summary>The offset of every central directory header signature in a zip whose data can't hold one.</summary>
    public static List<int> CentralHeaderOffsets(byte[] zip)
    {
        var offsets = new List<int>();
        for (int i = zip.AsSpan().IndexOf("PK\u0001\u0002"u8); i >= 0;)
        {
            offsets.Add(i);
            int next = zip.AsSpan(i + 4).IndexOf("PK\u0001\u0002"u8);
            i = next < 0 ? -1 : i + 4 + next;
        }

        return offsets;
    }

    private static List<ArchivedEntry> ReadZip(string path)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        return [.. zip.Entries.Select(entry => new ArchivedEntry(
            entry.FullName,
            entry.LastWriteTime.DateTime,
            (UnixFileMode)((entry.ExternalAttributes >> 16) & 0xFFF),
            0,
            0,
            string.Empty,
            string.Empty,
            entry.FullName.EndsWith('/') ? null : ReadText(entry)))];
    }

    private static List<ArchivedEntry> ReadTar(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new TarReader(gzip);
        var entries = new List<ArchivedEntry>();
        while (tar.GetNextEntry() is PosixTarEntry entry)
        {
            Assert.Equal(TarEntryFormat.Ustar, entry.Format);
            entries.Add(new ArchivedEntry(
                entry.Name,
                entry.ModificationTime.UtcDateTime,
                entry.Mode,
                entry.Uid,
                entry.Gid,
                entry.UserName,
                entry.GroupName,
                entry.DataStream is null ? null : new StreamReader(entry.DataStream).ReadToEnd()));
        }

        return entries;
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static byte[] Gunzip(string path)
    {
        using FileStream file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var tar = new MemoryStream();
        gzip.CopyTo(tar);
        return tar.ToArray();
    }

    private static string Field(byte[] header, int offset, int length)
    {
        ReadOnlySpan<byte> field = header.AsSpan(offset, length);
        int nul = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(nul < 0 ? field : field[..nul]);
    }
}
