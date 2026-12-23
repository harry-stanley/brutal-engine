using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Cook.Cli;
using CsCheck;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

public sealed class AssetsCommandLineTests
{
    private const string WrongJobs = "must be a whole number from 1 to 64, in digits only and without leading zeros.";

    /// <summary>Every wrong command line, and its exact message.</summary>
    public static TheoryData<string[], string> Mistakes
    {
        get
        {
            var rows = new TheoryData<string[], string>
            {
                { [], "--output is required." },
                { ["in"], "--output is required." },
                { ["-o", "out"], "no folder given." },
                { ["-o", "out", ""], "the folder is empty." },
                { ["-o", "out", "in", "in"], "the folder is given twice." },

                // The first mistake counts, and a missing option only once everything is read.
                { ["--bogus", "--jobs", "65"], "unknown option '--bogus'." },
                { ["--jobs", "65", "--bogus"], $"--jobs '65' {WrongJobs}" },
                { ["--cache", "c", "--no-cache", "--cache", "c"], "--cache and --no-cache can't be given together." },
                { ["--no-cache", "--cache", "c", "--bogus"], "--cache and --no-cache can't be given together." },

                // A short form counts as its long one.
                { ["-o", "a", "--output", "b", "in"], "--output is given twice." },
                { ["--jobs", "1", "-j", "1"], "--jobs is given twice." },
                { ["-j", "x"], $"--jobs 'x' {WrongJobs}" },
                { ["-o"], "--output needs a value." },
                { ["-o", ""], "--output is empty." },
            };
            foreach (string option in (string[])["-", "--", "-O", "--Output", "--output=out", "--no-cache=true", "--help", "--settings", "---verbose", "--verbose "])
            {
                rows.Add(["in", option], $"unknown option '{option}'.");
            }

            foreach (string option in (string[])["--output", "--cache", "--manifest", "--jobs", "--compression", "--diagnostics", "--importers", "--reference-pack"])
            {
                rows.Add(["in", option], $"{option} needs a value.");
                rows.Add([option, "", "in"], $"{option} is empty.");
            }

            foreach ((string option, string value) in ((string, string)[])[("--output", "x"), ("--cache", "x"), ("--manifest", "x"), ("--jobs", "1"), ("--compression", "auto"), ("--diagnostics", "text")])
            {
                rows.Add([option, value, option, value], $"{option} is given twice.");
            }

            foreach (string flag in (string[])["--no-cache", "--locked", "--warnings-as-errors", "--verbose"])
            {
                rows.Add([flag, "in", flag], $"{flag} is given twice.");
            }

            foreach (string jobs in (string[])["0", "65", "100", "-1", "+1", " 1", "1 ", "01", "1.0", "0x1", "\u0663", "1\u0663", "99999999999"])
            {
                rows.Add(["--jobs", jobs], $"--jobs '{jobs}' {WrongJobs}");
            }

            foreach (string compression in (string[])["Auto", "gzip", "0", "none,deflate"])
            {
                rows.Add(["--compression", compression], $"--compression '{compression}' must be auto, none, deflate or brotli.");
            }

            foreach (string format in (string[])["JSON", "xml", "1"])
            {
                rows.Add(["--diagnostics", format], $"--diagnostics '{format}' must be text or json.");
            }

            // At most 200 characters of an argument, on one line, and no half of a character.
            string longest = "--" + new string('x', 198);
            rows.Add([longest], $"unknown option '{longest}'.");
            rows.Add([longest + "y"], $"unknown option '{longest}...'.");
            rows.Add([longest[..199] + "\U0001F600"], $"unknown option '{longest[..199]}...'.");
            rows.Add(["--jobs", "1\n2\u001b"], $"--jobs '1\\u000A2\\u001B' {WrongJobs}");
            rows.Add(["--jobs", "1\u00852\u20283\u20294\u202e"], $"--jobs '1\\u00852\\u20283\\u20294\\u202E' {WrongJobs}");
            return rows;
        }
    }

    [Theory]
    [InlineData("--output", "--jobs")]
    [InlineData("-o", "-j")]
    public void Options_AreRead(string output, string jobs)
    {
        AssetsOptions options = Parse(
            "--reference-pack", "base.bepack", "--verbose", "--importers", "b.dll", output, "game.bepack", "--cache", "obj/cook", jobs, "64", "Assets",
            "--locked", "--importers", "a.dll", "--compression", "brotli", "--manifest", "game.json", "--diagnostics", "json", "--warnings-as-errors",
            "--importers", "b.dll", "--reference-pack", "dlc.bepack");

        // In the order given, and an assembly that is given twice is there twice.
        Assert.Equal(["b.dll", "a.dll", "b.dll"], options.Importers);
        Assert.Equal(["base.bepack", "dlc.bepack"], options.ReferencePacks);
        Assert.Equal(
            new AssetsOptions(
                "Assets", "game.bepack", "obj/cook", true, 64, true, options.Importers, options.ReferencePacks, AssetsCompression.Brotli, "game.json", DiagnosticsFormat.Json, true, true),
            options);
    }

    /// <summary>Each option alone changes its own value and nothing else.</summary>
    [Fact]
    public void Options_OneAtATime()
    {
        AssetsOptions defaults = Parse("-o", "out", "in");

        Only(defaults with { UseCache = false, CacheDirectory = null }, "--no-cache");
        Only(defaults with { Locked = true }, "--locked");
        Only(defaults with { WarningsAsErrors = true }, "--warnings-as-errors");
        Only(defaults with { Verbose = true }, "--verbose");
        Only(defaults with { CacheDirectory = "x" }, "--cache", "x");
        Only(defaults with { Manifest = "--verbose" }, "--manifest", "--verbose");
        Only(defaults with { Diagnostics = DiagnosticsFormat.Json }, "--diagnostics", "json");
        Only(defaults, "--diagnostics", "text");
        Only(defaults, "--compression", "auto");
        Only(defaults with { Compression = AssetsCompression.None }, "--compression", "none");
        Only(defaults with { Compression = AssetsCompression.Deflate }, "--compression", "deflate");
        foreach (int jobs in (int[])[1, 9, 10, 19, 60])
        {
            Only(defaults with { Jobs = jobs }, "--jobs", $"{jobs}");
        }

        void Only(AssetsOptions expected, params string[] option)
        {
            AssetsOptions options = Parse([.. option, "-o", "out", "in"]);
            Assert.Equal(expected with { Importers = options.Importers, ReferencePacks = options.ReferencePacks }, options);
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(6, 6)]
    [InlineData(16, 16)]
    [InlineData(17, 16)]
    [InlineData(128, 16)]
    public void Defaults_AreSet(int processorCount, int jobs)
    {
        Assert.True(AssetsCommandLine.TryParse(["-o", "build/game.bepack", "Assets"], processorCount, out AssetsOptions? options, out string? error));

        Assert.Null(error);
        Assert.Empty(options.Importers);
        Assert.Empty(options.ReferencePacks);
        Assert.Equal(
            new AssetsOptions(
                "Assets", "build/game.bepack", "build/game.bepack.cache", true, jobs, false, options.Importers, options.ReferencePacks, AssetsCompression.Auto, null, DiagnosticsFormat.Text, false, false),
            options);
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Mistakes_AreNamed(string[] args, string message)
    {
        Assert.False(AssetsCommandLine.TryParse(args, 8, out AssetsOptions? options, out string? error));

        Assert.Null(options);
        Assert.Equal(message, error);
    }

    [Theory]
    [InlineData(true, "--help")]
    [InlineData(true, "in", "-o", "out", "--help")]
    [InlineData(true, "--bogus", "--help")]
    [InlineData(true, "--locked", "--help")]
    [InlineData(true, "-j", "4", "--help")]
    [InlineData(true, "-o", "--help", "--help")]
    [InlineData(false)]
    [InlineData(false, "in", "-o", "out")]
    [InlineData(false, "--Help")]
    [InlineData(false, "-o", "--help")]
    [InlineData(false, "-j", "--help")]
    [InlineData(false, "--output", "--help")]
    [InlineData(false, "--cache", "--help")]
    [InlineData(false, "--manifest", "--help")]
    [InlineData(false, "--jobs", "--help")]
    [InlineData(false, "--compression", "--help")]
    [InlineData(false, "--diagnostics", "--help")]
    [InlineData(false, "--importers", "--help")]
    [InlineData(false, "--reference-pack", "--help")]
    public void Help_IsFound(bool isFound, params string[] args) => Assert.Equal(isFound, AssetsCommandLine.AsksForHelp(args));

    /// <summary>The usage is the design note's, and every option in it is one the parser knows.</summary>
    [Fact]
    public void Usage_MatchesTheOptions()
    {
        // Three parts that an empty line separates, after the two lines that name the verbs.
        string[] parts = UsageInTheNote().Split("\n\n");
        string[] verbs = parts[0].Split('\n');

        Assert.Equal(4, parts.Length);
        AssertUsage([verbs[0], "", .. parts[1].Split('\n'), "", .. parts[3].Split('\n')], AssetsCommandLine.Usage);
        Assert.All(Options(parts[1]), o => Assert.DoesNotContain("unknown", Mistake(AssetsCommandLine.TryParse([o, "x"], 8, out _, out string? error), error), StringComparison.Ordinal));
        AssertUsage([verbs[1].Replace("      ", "Usage:", StringComparison.Ordinal), "", .. parts[2].Split('\n'), "", .. parts[3].Split('\n')], MetaCommandLine.Usage);
        Assert.All(Options(parts[2]), o => Assert.DoesNotContain("unknown", Mistake(MetaCommandLine.TryParse([o, "x"], out _, out string? error), error), StringComparison.Ordinal));

        static void AssertUsage(string[] expected, string usage)
        {
            string[] lines = usage.Split('\n');
            Assert.Equal(expected, lines);
            Assert.All(lines, l => Assert.InRange(l.Length, 0, 120));
        }

        static IEnumerable<string> Options(string part) =>
            Regex.Matches(part, @"^ +(?:(-\w), )?(--[a-z-]+)", RegexOptions.Multiline).SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value }).Where(o => o is not ("" or "--help"));

        static string Mistake(bool isParsed, string? error) => isParsed ? string.Empty : error!;
    }

    /// <summary>A verb that reads its options and then cooks nothing would be a false promise.</summary>
    [Theory]
    [InlineData("assets")]
    [InlineData("meta")]
    public void VerbIsNotListed(string verb)
    {
        using StringWriter stdout = new();
        using StringWriter stderr = new();

        Assert.Equal(CookExitCode.Usage, Dispatcher.Run([verb, "--help"], stdout, stderr));

        Assert.Empty(stdout.ToString());
        Assert.StartsWith($"brutal-cook: unknown verb '{verb}'.", stderr.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain($"  {verb} ", Dispatcher.Usage, StringComparison.Ordinal);
    }

    /// <summary>Any arguments give either options or one line that says what is wrong.</summary>
    [Fact]
    public void AnyArguments_NeverThrow()
    {
        string[] known =
        [
            "-o", "--output", "--cache", "--no-cache", "-j", "--jobs", "--locked", "--importers", "--reference-pack", "--compression", "--manifest", "--diagnostics",
            "--warnings-as-errors", "--verbose", "--help", "--importer", "--settings", "", "-", "1", "64", "auto", "json", "in", "{}", "{", "[1]", "{\"a\": \"\ud800\"}", "\udc00",
        ];
        var argument = Gen.OneOf(Gen.Int[0, known.Length - 1].Select(i => known[i]), Gen.String);

        argument.Array[0, 12].Sample(args =>
        {
            bool isParsed = AssetsCommandLine.TryParse(args, 8, out AssetsOptions? options, out string? error);
            AssertAnswer(isParsed, options, error);
            _ = AssetsCommandLine.AsksForHelp(args);
            isParsed = MetaCommandLine.TryParse(args, out MetaOptions? meta, out error);
            AssertAnswer(isParsed, meta, error);
            _ = MetaCommandLine.AsksForHelp(args);
        });

        static void AssertAnswer(bool isParsed, object? options, string? error)
        {
            Assert.Equal((isParsed, !isParsed), (options is not null, error is not null));
            Assert.True(isParsed || (error!.EndsWith('.') && !error.Any(char.IsControl)));
        }
    }

    private static AssetsOptions Parse(params string[] args)
    {
        Assert.True(AssetsCommandLine.TryParse(args, 8, out AssetsOptions? options, out string? error), error);
        Assert.Null(error);
        return options;
    }

    /// <summary>Reads the usage text of both verbs from docs/design/asset-pipeline.md, section 4.</summary>
    private static string UsageInTheNote()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BrutalEngine.Tools.slnx")))
            {
                string note = File.ReadAllText(Path.Combine(directory.FullName, "docs", "design", "asset-pipeline.md")).ReplaceLineEndings("\n");
                int start = note.IndexOf("Usage: brutal-cook assets", StringComparison.Ordinal);
                return note[start..note.IndexOf("\n```", start, StringComparison.Ordinal)];
            }
        }

        throw new InvalidOperationException("BrutalEngine.Tools.slnx not found above " + AppContext.BaseDirectory);
    }
}
