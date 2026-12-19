using System;
using System.IO;
using System.Linq;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveEntryOrderTests : IDisposable
{
    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void Entries_ReverseCreation_SortedOrdinal_DirectoriesFirst(string format)
    {
        // Created in reverse archive order. Ordinal order puts 'B' before 'a', and 'a-c.txt' between the directory 'a'
        // and its contents ('-' sorts before '/'). Dot names are hidden entries, and are archived too.
        _scratch.AddDirectory("empty");
        _scratch.AddFile("b/z.txt");
        _scratch.AddFile("b/a.txt");
        _scratch.AddFile("a/x.txt");
        _scratch.AddFile("a-c.txt");
        _scratch.AddFile("B.txt");
        ArchiveScratch.Hide(_scratch.AddFile(".hidden"));
        _scratch.AddFile(".dir/f.txt");
        ArchiveScratch.Hide(Path.Combine(_scratch.Folder, ".dir"));
        string output = _scratch.Combine("out." + format);

        CookExitCode exit = _scratch.Archive(format, output);

        Assert.Equal(CookExitCode.Success, exit);
        Assert.Equal(
            ["r/", "r/.dir/", "r/.dir/f.txt", "r/.hidden", "r/B.txt", "r/a/", "r/a-c.txt", "r/a/x.txt", "r/b/", "r/b/a.txt", "r/b/z.txt", "r/empty/"],
            ArchiveReader.Read(output, format).Select(entry => entry.Name));
        Assert.Equal(output + Environment.NewLine, _scratch.Stdout.ToString());
        Assert.Empty(_scratch.Stderr.ToString());
        Assert.False(File.Exists(output + ".tmp"));
    }
}
