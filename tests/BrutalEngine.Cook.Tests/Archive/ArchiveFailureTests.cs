using System;
using System.IO;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveFailureTests : IDisposable
{
    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Exit3(bool directoryLink)
    {
        _scratch.AddFile("a.txt");
        string target = _scratch.AddFile("sub/b.txt");
        string link = Path.Combine(_scratch.Folder, "sub", "z-link");
        if (directoryLink)
        {
            Directory.CreateSymbolicLink(link, Directory.CreateDirectory(_scratch.Combine("elsewhere")).FullName);
        }
        else
        {
            File.CreateSymbolicLink(link, target);
        }

        string output = _scratch.Combine("out.zip");

        CookExitCode exit = _scratch.Archive("zip", output);

        Assert.Equal(CookExitCode.InputNotFound, exit);
        Assert.Equal(
            $"brutal-cook archive: '{link}' is a symbolic link; the folder must hold only files and directories.{Environment.NewLine}",
            _scratch.Stderr.ToString());
        _scratch.AssertNothingWritten(output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingFolder_Exit3(bool fileInstead)
    {
        string folder = fileInstead ? _scratch.AddFile("a.txt") : _scratch.Combine("missing");
        string output = _scratch.Combine("out.zip");

        CookExitCode exit = _scratch.Run("--format", "zip", "--root", "r", "-o", output, folder);

        Assert.Equal(CookExitCode.InputNotFound, exit);
        Assert.Equal($"brutal-cook archive: folder '{folder}' not found.{Environment.NewLine}", _scratch.Stderr.ToString());
        _scratch.AssertNothingWritten(output);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void WriteFails_NoArchiveNoTmp(string format)
    {
        // The archive is complete when the rename onto a directory fails.
        _scratch.AddFile("a.txt");
        string output = Directory.CreateDirectory(_scratch.Combine("out")).FullName;

        CookExitCode exit = _scratch.Archive(format, output);

        Assert.Equal(CookExitCode.OutputFailed, exit);
        Assert.StartsWith($"brutal-cook archive: can't write '{output}': ", _scratch.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFileSystemEntries(output));
        Assert.False(File.Exists(output + ".tmp"));
        Assert.Empty(_scratch.Stdout.ToString());
    }

    [Fact]
    public void OutputFolderMissing_Exit4()
    {
        _scratch.AddFile("a.txt");
        string output = _scratch.Combine(Path.Combine("missing", "out.zip"));

        CookExitCode exit = _scratch.Archive("zip", output);

        Assert.Equal(CookExitCode.OutputFailed, exit);
        Assert.StartsWith($"brutal-cook archive: can't write '{output}.tmp': ", _scratch.Stderr.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_scratch.Combine("missing")));
        Assert.Empty(_scratch.Stdout.ToString());
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void UnreadableFile_Exit3_KeepsExistingArchive(string format)
    {
        // a.txt is written before b.txt fails, so the .tmp file holds a partial archive when it's deleted.
        _scratch.AddFile("a.txt");
        string locked = _scratch.AddFile("b.txt");
        string output = _scratch.Combine("out." + format);
        File.WriteAllText(output, "previous");

        CookExitCode exit;
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            exit = _scratch.Archive(format, output);
        }

        Assert.Equal(CookExitCode.InputNotFound, exit);
        Assert.StartsWith($"brutal-cook archive: can't read '{locked}': ", _scratch.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Equal("previous", File.ReadAllText(output));
        Assert.False(File.Exists(output + ".tmp"));
        Assert.Empty(_scratch.Stdout.ToString());
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void ExistingArchiveAndTmp_Replaced(string format)
    {
        _scratch.AddFile("a.txt");
        string output = _scratch.Combine("out." + format);
        File.WriteAllText(output, "previous");
        File.WriteAllText(output + ".tmp", "left by a killed run");

        Assert.Equal(CookExitCode.Success, _scratch.Archive(format, output));

        Assert.Equal(["r/", "r/a.txt"], ArchiveReader.Read(output, format).ConvertAll(entry => entry.Name));
        Assert.False(File.Exists(output + ".tmp"));
    }
}
