using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveDeterminismTests : IDisposable
{
    private static readonly string[] _files = ["bin/game", "bin/lib/native.so", "data/a.txt", "data/b.txt", "readme.txt"];

    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void TwoCopies_DifferentTimesAndOrder_IdenticalBytes(string format)
    {
        string first = Copy("first", _files, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc), (UnixFileMode)0x180);
        string second = Copy("second", [.. _files.Reverse()], new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), (UnixFileMode)0x1FF);
        string firstOutput = _scratch.Combine("first." + format);
        string secondOutput = _scratch.Combine("second." + format);

        Assert.Equal(CookExitCode.Success, Archive(format, first, firstOutput));
        Assert.Equal(CookExitCode.Success, Archive(format, second, secondOutput));

        Assert.Equal(File.ReadAllBytes(firstOutput), File.ReadAllBytes(secondOutput));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void Extract_RoundTrips(string format)
    {
        foreach (string file in _files)
        {
            _scratch.AddFile(file);
        }

        _scratch.AddDirectory("empty");
        string output = _scratch.Combine("out." + format);
        string extracted = _scratch.Combine("extracted");
        Assert.Equal(CookExitCode.Success, Archive(format, _scratch.Folder, output));

        Extract(format, output, extracted);

        string root = Path.Combine(extracted, "r");
        Assert.Equal(["r"], Directory.GetFileSystemEntries(extracted).Select(Path.GetFileName));
        Assert.Equal(
            ["bin", "bin/game", "bin/lib", "bin/lib/native.so", "data", "data/a.txt", "data/b.txt", "empty", "readme.txt"],
            Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .Order(StringComparer.Ordinal));
        Assert.All(_files, file => Assert.Equal(file, File.ReadAllText(Path.Combine(root, file))));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(root, "bin/game")).HasFlag(UnixFileMode.UserExecute));
            Assert.False(File.GetUnixFileMode(Path.Combine(root, "readme.txt")).HasFlag(UnixFileMode.UserExecute));
        }
    }

    private static void Extract(string format, string archive, string destination)
    {
        Directory.CreateDirectory(destination);
        if (format == "zip")
        {
            ZipFile.ExtractToDirectory(archive, destination);
            return;
        }

        using FileStream file = File.OpenRead(archive);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gzip, destination, overwriteFiles: false);
    }

    private CookExitCode Archive(string format, string folder, string output) =>
        _scratch.Run("--format", format, "--root", "r", "-o", output, "--executable", "bin/game", folder);

    // Creates the files in the given order, then gives every file and directory the same time and mode.
    private string Copy(string name, string[] files, DateTime time, UnixFileMode mode)
    {
        string folder = _scratch.Combine(name);
        foreach (string file in files)
        {
            _scratch.AddFile(file, folder);
        }

        foreach (string path in Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories))
        {
            ArchiveScratch.SetMode(path, mode | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (Directory.Exists(path))
            {
                Directory.SetLastWriteTimeUtc(path, time);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, time);
            }
        }

        return folder;
    }
}
