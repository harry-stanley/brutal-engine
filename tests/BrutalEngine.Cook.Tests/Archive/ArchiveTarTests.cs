using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveTarTests : IDisposable
{
    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    // The file's path under the root 'r', and the name and prefix fields ustar must hold it in.
    public static TheoryData<string, string, string> FittingPaths => new()
    {
        // 100 bytes: the name field alone.
        { "a/" + N(96), "r/a/" + N(96), string.Empty },

        // 101 bytes: split at the last '/'.
        { "a/" + N(97), N(97), "r/a" },

        // A 100-byte name after the split.
        { "a/" + N(100), N(100), "r/a" },

        // A 155-byte prefix and a 100-byte name.
        { P(100) + "/" + Q(52) + "/" + N(100), N(100), "r/" + P(100) + "/" + Q(52) },
    };

    public static TheoryData<string> TooLongPaths => new()
    {
        // A 101-byte name after the split.
        "a/" + N(101),

        // A 156-byte prefix leaves a 154-byte name.
        P(100) + "/" + Q(53) + "/" + N(100),

        // 51 characters but 102 UTF-8 bytes after the split.
        "a/" + new string('\u00E9', 51),
    };

    [Fact]
    public void Gzip_HeaderTime0_NoName()
    {
        _scratch.AddFile("game");
        string output = _scratch.Combine("out.tar.gz");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("tar.gz", output, "--mtime", "1700000000"));

        byte[] archive = File.ReadAllBytes(output);
        Assert.Equal([0x1F, 0x8B, 8], archive[..3]);

        // FLG 0: no file name, comment, extra field or header CRC; MTIME 0; XFL 2: the slowest, smallest compression.
        Assert.Equal(0, archive[3]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(4)));
        Assert.Equal(2, archive[8]);
    }

    [Theory]
    [MemberData(nameof(FittingPaths))]
    public void LongPath_SplitsPrefix(string relative, string name, string prefix)
    {
        _scratch.AddFile(relative);
        string output = _scratch.Combine("out.tar.gz");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("tar.gz", output));

        Assert.Contains((name, prefix), ArchiveReader.TarNameFields(output));
        Assert.Contains("r/" + relative, ArchiveReader.Read(output, "tar.gz").Select(entry => entry.Name));
    }

    [Theory]
    [MemberData(nameof(TooLongPaths))]
    public void PathTooLong_Exit4NamesPath(string relative)
    {
        _scratch.AddFile("a.txt");
        _scratch.AddFile(relative);
        string output = _scratch.Combine("out.tar.gz");

        CookExitCode exit = _scratch.Archive("tar.gz", output);

        Assert.Equal(CookExitCode.OutputFailed, exit);
        Assert.Equal(
            $"brutal-cook archive: 'r/{relative}' doesn't fit ustar's 155-byte prefix and 100-byte name.{Environment.NewLine}",
            _scratch.Stderr.ToString());
        _scratch.AssertNothingWritten(output);
    }

    [Theory]
    [MemberData(nameof(TooLongPaths))]
    public void PathTooLongForUstar_Zip_Succeeds(string relative)
    {
        _scratch.AddFile(relative);
        string output = _scratch.Combine("out.zip");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("zip", output));

        Assert.Contains("r/" + relative, ArchiveReader.Read(output, "zip").Select(entry => entry.Name));
    }

    private static string N(int length) => new('n', length);

    private static string P(int length) => new('p', length);

    private static string Q(int length) => new('q', length);
}
