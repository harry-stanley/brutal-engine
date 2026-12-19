using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveTimeTests : IDisposable
{
    private readonly ArchiveScratch _scratch = new();

    public ArchiveTimeTests() => _scratch.AddFile("bin/game");

    public void Dispose() => _scratch.Dispose();

    [Theory]
    [InlineData("zip")]
    [InlineData("tar.gz")]
    public void Mtime_Option(string format)
    {
        string output = _scratch.Combine("out." + format);

        Assert.Equal(CookExitCode.Success, _scratch.Archive(format, output, "--mtime", "1700000000"));

        AssertEveryTime(output, format, 1700000000);
        Assert.Equal(0, _scratch.EnvironmentReads);
    }

    [Theory]
    [InlineData("zip", "1600000000")]
    [InlineData("tar.gz", "1600000000")]
    [InlineData("zip", "not a time")]
    public void Mtime_OptionAndSourceDateEpoch_OptionWins(string format, string sourceDateEpoch)
    {
        _scratch.SourceDateEpoch = sourceDateEpoch;
        string output = _scratch.Combine("out." + format);

        Assert.Equal(CookExitCode.Success, _scratch.Archive(format, output, "--mtime", "1700000000"));

        AssertEveryTime(output, format, 1700000000);
        Assert.Equal(0, _scratch.EnvironmentReads);
    }

    [Theory]
    [InlineData("zip", "1600000000", 1600000000)]
    [InlineData("tar.gz", "1600000000", 1600000000)]
    [InlineData("zip", "315532800", 315532800)]
    [InlineData("zip", "4354819199", 4354819199)]
    [InlineData("tar.gz", "4354819199", 4354819199)]
    public void SourceDateEpoch(string format, string sourceDateEpoch, long seconds)
    {
        _scratch.SourceDateEpoch = sourceDateEpoch;
        string output = _scratch.Combine("out." + format);

        Assert.Equal(CookExitCode.Success, _scratch.Archive(format, output));

        AssertEveryTime(output, format, seconds);
        Assert.Equal(1, _scratch.EnvironmentReads);
    }

    [Theory]
    [InlineData("zip", null)]
    [InlineData("zip", "")]
    [InlineData("tar.gz", null)]
    [InlineData("tar.gz", "")]
    public void Default1980(string format, string? sourceDateEpoch)
    {
        _scratch.SourceDateEpoch = sourceDateEpoch;
        string output = _scratch.Combine("out." + format);

        Assert.Equal(CookExitCode.Success, _scratch.Archive(format, output));

        AssertEveryTime(output, format, 315532800);
        Assert.Equal(new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc), DateTimeOffset.FromUnixTimeSeconds(315532800).UtcDateTime);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("+1600000000")]
    [InlineData(" 1600000000")]
    [InlineData("1600000000 ")]
    [InlineData("1.6e9")]
    [InlineData("315532799")]
    [InlineData("4354819200")]
    [InlineData("99999999999999999999")]
    public void SourceDateEpoch_Invalid_Exit64(string sourceDateEpoch)
    {
        _scratch.SourceDateEpoch = sourceDateEpoch;
        string output = _scratch.Combine("out.zip");

        CookExitCode exit = _scratch.Archive("zip", output);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Contains(
            $"brutal-cook archive: SOURCE_DATE_EPOCH '{sourceDateEpoch}' must be whole Unix seconds from 315532800 (1980-01-01) to 4354819199 (2107-12-31).",
            _scratch.Stderr.ToString(),
            StringComparison.Ordinal);
        Assert.Contains("Usage: brutal-cook archive", _scratch.Stderr.ToString(), StringComparison.Ordinal);
        _scratch.AssertNothingWritten(output);
    }

    // A zip entry holds an MS-DOS time: even seconds, rounded down.
    private static void AssertEveryTime(string output, string format, long seconds)
    {
        DateTime expected = DateTimeOffset.FromUnixTimeSeconds(format == "zip" ? seconds / 2 * 2 : seconds).UtcDateTime;
        List<ArchivedEntry> entries = ArchiveReader.Read(output, format);
        Assert.Equal(["r/", "r/bin/", "r/bin/game"], entries.Select(entry => entry.Name));
        Assert.All(entries, entry => Assert.Equal(expected, entry.Time));
    }
}
