using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveModeTests : IDisposable
{
    private const UnixFileMode Mode0755 = (UnixFileMode)0x1ED;
    private const UnixFileMode Mode0644 = (UnixFileMode)0x1A4;

    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void Executable0755_Native0744Becomes0644_Owner0(string format)
    {
        // The modes on disk (Unix only) must not reach the archive: only --executable decides 0755.
        ArchiveScratch.SetMode(_scratch.AddFile("game"), (UnixFileMode)0x1A4);
        _scratch.AddFile("bin/tool");
        ArchiveScratch.SetMode(Path.Combine(_scratch.Folder, "bin"), (UnixFileMode)0x1C0);
        ArchiveScratch.SetMode(_scratch.AddFile("libnative.so"), (UnixFileMode)0x1E4);
        ArchiveScratch.SetMode(_scratch.AddFile("script.sh"), (UnixFileMode)0x1ED);
        ArchiveScratch.SetMode(_scratch.AddFile("private.txt"), (UnixFileMode)0x180);
        string output = _scratch.Combine("out." + format);

        CookExitCode exit = _scratch.Archive(format, output, "--executable", "game", "--executable", "bin/tool");

        Assert.Equal(CookExitCode.Success, exit);
        List<ArchivedEntry> entries = ArchiveReader.Read(output, format);
        Assert.Equal(
            [
                ("r/", Mode0755), ("r/bin/", Mode0755), ("r/bin/tool", Mode0755), ("r/game", Mode0755),
                ("r/libnative.so", Mode0644), ("r/private.txt", Mode0644), ("r/script.sh", Mode0644),
            ],
            entries.Select(entry => (entry.Name, entry.Mode)));
        Assert.All(entries, entry => Assert.Equal((0, 0, string.Empty, string.Empty), (entry.Uid, entry.Gid, entry.UserName, entry.GroupName)));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("bin")]
    [InlineData("/game")]
    [InlineData("./game")]
    [InlineData("bin\\tool")]
    [InlineData("Game")]
    public void Executable_NamesNoFile_Exit64(string executable)
    {
        _scratch.AddFile("game");
        _scratch.AddFile("bin/tool");
        string output = _scratch.Combine("out.zip");

        CookExitCode exit = _scratch.Archive("zip", output, "--executable", "game", "--executable", executable);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Contains(
            $"brutal-cook archive: --executable '{executable}' names no file under '{_scratch.Folder}'",
            _scratch.Stderr.ToString(),
            StringComparison.Ordinal);
        Assert.Contains("Usage: brutal-cook archive", _scratch.Stderr.ToString(), StringComparison.Ordinal);
        _scratch.AssertNothingWritten(output);
    }
}
