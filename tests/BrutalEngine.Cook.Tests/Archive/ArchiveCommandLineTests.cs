using System;
using System.Globalization;
using BrutalEngine.Cook.Archive;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveCommandLineTests : IDisposable
{
    private const string Valid = "--format zip --root r -o o in";

    private readonly ArchiveScratch _scratch = new();

    /// <summary>Every usage error the parser reports: the arguments, and the message naming the problem.</summary>
    public static TheoryData<string[], string> UsageErrors
    {
        get
        {
            var rows = new TheoryData<string[], string>();
            foreach (string format in (string[])["Zip", "tar", "tgz", "tar.gz ", "zip,tar.gz"])
            {
                rows.Add(Replace("--format", format), $"unknown format '{format}'; expected zip or tar.gz.");
            }

            rows.Add(["--root", "r", "-o", "o", "in"], "--format is required.");
            rows.Add(["--format", "zip", "-o", "o", "in"], "--root is required.");
            foreach (string root in (string[])[".", "..", "a/b", "game/", "a\\b"])
            {
                rows.Add(Replace("--root", root), $"--root '{root}' must be one folder name, not '.' or '..', with no '/' or '\\'.");
            }

            rows.Add(["--format", "zip", "--root", "r", "in"], "-o is required.");
            rows.Add(["--format", "zip", "--root", "r", "-o", "o"], "no folder given.");
            foreach (string mtime in (string[])["abc", "-1", "+1700000000", " 1700000000", "1700000000 ", "1.7e9", "0x65", "315532799", "4354819200", "99999999999999999999"])
            {
                rows.Add(
                    [.. Args(Valid), "--mtime", mtime],
                    $"--mtime '{mtime}' must be whole Unix seconds from 315532800 (1980-01-01) to 4354819199 (2107-12-31).");
            }

            foreach (string option in (string[])["--format", "--root", "-o"])
            {
                rows.Add(Replace(option, string.Empty), $"{option} is empty.");
                rows.Add([.. Args(Valid), option, "x"], $"{option} is given twice.");
            }

            foreach (string option in (string[])["--mtime", "--executable"])
            {
                rows.Add([option, string.Empty, .. Args(Valid)], $"{option} is empty.");
            }

            rows.Add([.. Args(Valid), "--mtime", "1700000000", "--mtime", "1700000000"], "--mtime is given twice.");
            rows.Add([.. Args("--format zip --root r -o o"), string.Empty], "the folder is empty.");
            rows.Add([.. Args(Valid), "in"], "the folder is given twice.");
            foreach (string option in (string[])["--format", "--root", "-o", "--mtime", "--executable"])
            {
                rows.Add([.. Args(Valid), option], $"{option} needs a value.");
            }

            foreach (string option in (string[])["--output", "-O", "--Format", "--root=r", "-"])
            {
                rows.Add([.. Args(Valid), option], $"unknown option '{option}'.");
            }

            return rows;
        }
    }

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void TryParse_EveryOption_ParsesEachValue()
    {
        bool parsed = ArchiveCommandLine.TryParse(
            ["--mtime", "1700000000", "in", "--executable", "bin/game", "-o", "out.tgz", "--root", "Game", "--executable", "lib/tool", "--format", "tar.gz"],
            out ArchiveOptions? options,
            out string? error);

        Assert.True(parsed);
        Assert.Null(error);
        Assert.Equal(ArchiveFormat.TarGz, options!.Format);
        Assert.Equal("Game", options.Root);
        Assert.Equal("out.tgz", options.Output);
        Assert.Equal(["bin/game", "lib/tool"], options.Executables);
        Assert.Equal(1700000000, options.Mtime);
        Assert.Equal("in", options.Directory);
    }

    [Theory]
    [InlineData("game")]
    [InlineData("...")]
    [InlineData(".game")]
    [InlineData("game.v1")]
    public void TryParse_RequiredOnly_ZipNoExecutablesNoMtime(string root)
    {
        Assert.True(ArchiveCommandLine.TryParse(["--format", "zip", "--root", root, "-o", "out.zip", "in"], out ArchiveOptions? options, out _));

        Assert.Equal(new ArchiveOptions(ArchiveFormat.Zip, root, "out.zip", options!.Executables, null, "in"), options);
        Assert.Empty(options.Executables);
    }

    [Theory]
    [InlineData("315532800")]
    [InlineData("4354819199")]
    [InlineData("01700000000")]
    public void TryParse_MtimeInRange_Parsed(string mtime)
    {
        Assert.True(ArchiveCommandLine.TryParse([.. Args(Valid), "--mtime", mtime], out ArchiveOptions? options, out _));

        Assert.Equal(long.Parse(mtime, CultureInfo.InvariantCulture), options!.Mtime);
    }

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public void TryParse_UsageError_ReturnsTheMessage(string[] args, string message)
    {
        Assert.False(ArchiveCommandLine.TryParse(args, out ArchiveOptions? options, out string? error));

        Assert.Null(options);
        Assert.Equal(message, error);
    }

    [Theory]
    [MemberData(nameof(UsageErrors))]
    public void UsageError_Exit64(string[] args, string message)
    {
        CookExitCode exit = _scratch.Run(args);

        Assert.Equal(CookExitCode.Usage, exit);
        Assert.Equal(
            $"brutal-cook archive: {message}{Environment.NewLine}{ArchiveCommand.Usage}{Environment.NewLine}",
            _scratch.Stderr.ToString());
        Assert.Empty(_scratch.Stdout.ToString());
        Assert.Equal(0, _scratch.EnvironmentReads);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--format", "zip", "--help")]
    [InlineData("--bogus", "--help")]
    [InlineData("--root", "r", "--executable", "a", "--help")]
    public void Help_PrintsUsage_Exit0(params string[] args)
    {
        Assert.Equal(CookExitCode.Success, _scratch.Run(args));

        Assert.Equal(ArchiveCommand.Usage + Environment.NewLine, _scratch.Stdout.ToString());
        Assert.Empty(_scratch.Stderr.ToString());
    }

    [Theory]
    [InlineData("brutal-cook archive: unknown format '--help'", "--format", "--help", "--root", "r", "-o", "o", "in")]
    [InlineData("brutal-cook archive: no folder given.", "--format", "zip", "--root", "--help", "-o", "o")]
    [InlineData("brutal-cook archive: no folder given.", "--format", "zip", "--root", "r", "-o", "--help")]
    [InlineData("brutal-cook archive: no folder given.", "--executable", "--help", "--format", "zip", "--root", "r", "-o", "o")]
    [InlineData("brutal-cook archive: --mtime '--help' must be", "--mtime", "--help", "--format", "zip", "--root", "r", "-o", "o", "in")]
    public void HelpAsOptionValue_IsTheValue_NotHelp(string error, params string[] args)
    {
        Assert.Equal(CookExitCode.Usage, _scratch.Run(args));

        Assert.StartsWith(error, _scratch.Stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_scratch.Stdout.ToString());
    }

    private static string[] Args(string line) => line.Split(' ');

    // The valid command line with one option's value replaced.
    private static string[] Replace(string option, string value)
    {
        string[] args = Args(Valid);
        args[Array.IndexOf(args, option) + 1] = value;
        return args;
    }
}
