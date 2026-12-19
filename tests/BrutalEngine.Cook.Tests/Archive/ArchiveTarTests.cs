using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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

        // Several '/': the last one is the split, with 113 bytes before it and 90 after.
        { P(60) + "/" + Q(50) + "/" + N(90), N(90), "r/" + P(60) + "/" + Q(50) },

        // Several '/': the last is 158 bytes in, and TarWriter splits at an earlier one instead (101 bytes before it).
        { P(99) + "/" + Q(56) + "/x", Q(56) + "/x", "r/" + P(99) },
    };

    // A path TarWriter can't write in a ustar header, and the entry the error names: the first in archive order, the
    // file here, since each path's directories fit.
    public static TheoryData<string, string> TooLongPaths => new()
    {
        // A 101-byte name after the split.
        { "a/" + N(101), "r/a/" + N(101) },

        // A 156-byte prefix.
        { P(100) + "/" + Q(53) + "/" + N(100), "r/" + P(100) + "/" + Q(53) + "/" + N(100) },

        // 51 characters but 102 UTF-8 bytes after the split.
        { "a/" + new string('\u00E9', 51), "r/a/" + new string('\u00E9', 51) },

        // Several '/': splitting at the second (a 101-byte prefix and a 97-byte name) would fit, but TarWriter keeps the
        // last, 158 bytes in.
        { P(99) + "/" + Q(56) + "/" + N(40), "r/" + P(99) + "/" + Q(56) + "/" + N(40) },

        // Several '/': the last leaves a 120-byte name, and no other split is used either.
        { P(10) + "/" + Q(10) + "/" + N(120), "r/" + P(10) + "/" + Q(10) + "/" + N(120) },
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
    public void PathTooLong_Exit4NamesPath(string relative, string reported)
    {
        _scratch.AddFile("a.txt");
        _scratch.AddFile(relative);
        string output = _scratch.Combine("out.tar.gz");

        CookExitCode exit = _scratch.Archive("tar.gz", output);

        Assert.Equal(CookExitCode.OutputFailed, exit);
        Assert.Equal(
            $"brutal-cook archive: '{reported}' doesn't fit a ustar header as TarWriter splits it, into a prefix of at most 155 bytes and a name of at most 100.{Environment.NewLine}",
            _scratch.Stderr.ToString());
        _scratch.AssertNothingWritten(output);
    }

    [Theory]
    [MemberData(nameof(TooLongPaths))]
    public void PathTooLongForUstar_Zip_Succeeds(string relative, string reported)
    {
        _scratch.AddFile(relative);
        string output = _scratch.Combine("out.zip");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("zip", output));

        List<string> names = ArchiveReader.Read(output, "zip").ConvertAll(entry => entry.Name);
        Assert.Contains("r/" + relative, names);
        Assert.Contains(reported, names);
    }

    private static string N(int length) => new('n', length);

    private static string P(int length) => new('p', length);

    private static string Q(int length) => new('q', length);
}
