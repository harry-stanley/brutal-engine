using System.Linq;
using BrutalEngine.Cook.Assets;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

public sealed class MetaCommandLineTests
{
    /// <summary>Every wrong command line, and its exact message.</summary>
    public static TheoryData<string[], string> Mistakes
    {
        get
        {
            var rows = new TheoryData<string[], string>
            {
                { [], "no source file given." },
                { ["--importer", "shader"], "no source file given." },
                { ["a.slang", ""], "a source file is empty." },
                { ["--settings", "[", "--bogus"], Settings("[", 1) },
                { ["--bogus", "--settings", "["], "unknown option '--bogus'." },
                { ["--importer", "a", "--importer", "a"], "--importer is given twice." },
                { ["--settings", "{}", "--settings", "{}"], "--settings is given twice." },
                { ["a.slang", "--settings", "{\"a\": \"\ud800\"}"], "--settings '{\"a\": \"\\uD800\"}' has half of a surrogate pair, which isn't text." },
                { ["-\udc00\U0001F600\ud83d"], "unknown option '-\\uDC00\U0001F600\\uD83D'." },
            };
            foreach (string option in (string[])["-", "-o", "--output", "--locked", "--help", "--importer=shader", "--Settings"])
            {
                rows.Add(["a.slang", option], $"unknown option '{option}'.");
            }

            foreach (string option in (string[])["--importer", "--settings", "--importers"])
            {
                rows.Add(["a.slang", option], $"{option} needs a value.");
                rows.Add([option, "", "a.slang"], $"{option} is empty.");
            }

            // Something other than an object, in the line where it starts.
            foreach (string other in (string[])["[]", "[{}]", "1", "\"{}\"", "null", "true"])
            {
                rows.Add(["--settings", other], Settings(other, 1));
            }

            rows.Add(["--settings", " \n\t\r\n[\n]"], Settings(" \\u000A\\u0009\\u000D\\u000A[\\u000A]", 3));

            // No JSON, in the line of the mistake.
            foreach (string broken in (string[])[" ", "{", "{} {}", "{}}", "{'a': 1}", "{\"a\": 1,}", "{ /* all */ }", "{} // done", "settings.json"])
            {
                rows.Add(["--settings", broken], Settings(broken, 1));
            }

            rows.Add(["--settings", "{\n  \"a\": 1,\n  // two\n  \"b\": 2\n}"], Settings("{\\u000A  \"a\": 1,\\u000A  // two\\u000A  \"b\": 2\\u000A}", 3));
            rows.Add(["--settings", "{\n\"a\": 1\n,}"], Settings("{\\u000A\"a\": 1\\u000A,}", 3));
            rows.Add(["--settings", Nested(65)], Settings(Nested(65)[..200] + "...", 1));
            string longText = "[" + new string('1', 199);
            rows.Add(["--settings", longText + "]"], Settings(longText + "...", 1));
            return rows;

            static string Settings(string text, int line) =>
                $"--settings '{text}' must be one JSON object of at most 64 levels, without comments or trailing commas: see line {line}.";
        }
    }

    [Fact]
    public void Options_AreRead()
    {
        const string Settings = " {\n  \"entries\": [\"main:fragment\"], \"b\": 1.0, \"text\": \"// no comment, }\"\n} ";
        MetaOptions every = Parse(
            "a.slang", "--importers", "b.dll", "--settings", Settings, "b/a.slang", "--importer", "shader", "--importers", "a.dll", "a.slang", "--importers", "b.dll");

        // In the order given, what is given twice included; and the settings to the last blank.
        Assert.Equal(["a.slang", "b/a.slang", "a.slang"], every.Sources);
        Assert.Equal(["b.dll", "a.dll", "b.dll"], every.Importers);
        Assert.Equal(new MetaOptions(every.Sources, "shader", Settings, every.Importers), every);

        MetaOptions defaults = Parse("a.png");
        Assert.Equal(["a.png"], defaults.Sources);
        Assert.Empty(defaults.Importers);
        Assert.Equal(new MetaOptions(defaults.Sources, null, null, defaults.Importers), defaults);

        // A value is the next argument, whatever it looks like.
        Assert.Equal("--settings", Parse("a.png", "--importer", "--settings").Importer);
        Assert.Equal("{}", Parse("a.png", "--settings", "{}").Settings);
        Assert.Equal(Nested(64), Parse("a.png", "--settings", Nested(64)).Settings);
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Mistakes_AreNamed(string[] args, string message)
    {
        Assert.False(MetaCommandLine.TryParse(args, out MetaOptions? options, out string? error));

        Assert.Null(options);
        Assert.Equal(message, error);
    }

    [Theory]
    [InlineData(true, "--help")]
    [InlineData(true, "a.png", "--importer", "x", "--help")]
    [InlineData(true, "-o", "--help")]
    [InlineData(false, "a.png")]
    [InlineData(false, "--importer", "--help")]
    [InlineData(false, "--settings", "--help")]
    [InlineData(false, "--importers", "--help")]
    public void Help_IsFound(bool isFound, params string[] args) => Assert.Equal(isFound, MetaCommandLine.AsksForHelp(args));

    /// <summary>Its first line has every option that the verb takes, and the text says what each does.</summary>
    [Fact]
    public void Usage_NamesEveryOption()
    {
        string[] lines = MetaCommandLine.Usage.ReplaceLineEndings("\n").Split('\n');

        Assert.Equal("Usage: brutal-cook meta [--importer <id>] [--settings <json>] [--importers <assembly>]... <source-file>...", lines[0]);
        Assert.Contains("      --help                   Print this text and exit 0.", lines);
        Assert.All((string[])["--importer <id>", "--settings <json>", "--importers <assembly>"], o => Assert.Single(lines, l => l.StartsWith($"      {o} ", System.StringComparison.Ordinal)));
    }

    /// <summary>An object in an object, as many levels deep in all.</summary>
    private static string Nested(int levels) => string.Concat(Enumerable.Repeat("{\"a\":", levels - 1)) + "{}" + new string('}', levels - 1);

    private static MetaOptions Parse(params string[] args)
    {
        Assert.True(MetaCommandLine.TryParse(args, out MetaOptions? options, out string? error), error);
        Assert.Null(error);
        return options;
    }
}
