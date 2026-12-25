using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Cook.Tests.Archive;
using BrutalEngine.Cook.Tests.Shaders;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="MetaCommand"/> over real folders. In a row, <c>*</c> is the scratch folder.</summary>
public sealed class MetaCommandTests : IDisposable
{
    private const string Created = "info BEC1012: created, for the importer";
    private const string Exists = "info BEC1012: it exists already and is left as it is";
    private const string Gone = "it can't be found: it was deleted, or is a link whose target is missing or can't be reached";
    private const string Registered = "registered are 'image', 'shader', 'sound'";

    private readonly TempDirectory _temp = new();
    private readonly MetaRig _rig = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// What is there (a name with <c>/</c> at its end is a folder), the arguments, the importer and the settings, the lines
    /// without the scratch folder, the exit code, and the sidecars that are new.
    /// </summary>
    public static TheoryData<string, string, string?, string?, string, int, string> FileRows() => new()
    {
        // Default settings, in the order given, in several folders, and in the way that each was typed.
        { "a.png", "a.png", null, null, $"a.png.meta: {Created} 'image'", 0, "a.png.meta:image" },
        { "a.png ui/b.snd c.shot.png", "ui/b.snd c.shot.png ui/../a.png", null, null, $"ui/b.snd.meta: {Created} 'sound'|c.shot.png.meta: {Created} 'image'|ui/../a.png.meta: {Created} 'image'", 0, "ui/b.snd.meta:sound c.shot.png.meta:image a.png.meta:image" },
        { "a.png a.txt a", "a.png a.txt a", "sound", null, $"a.png.meta: {Created} 'sound'|a.txt.meta: {Created} 'sound'|a.meta: {Created} 'sound'", 0, "a.png.meta:sound a.txt.meta:sound a.meta:sound" },
        { "a.shd", "a.shd", null, "{\"b\":1}", $"a.shd.meta: {Created} 'shader'", 0, "a.shd.meta:shader" },

        // An existing sidecar comes before everything else. It isn't read.
        { "a.png a.png.meta b.png", "a.png b.png", null, null, $"a.png.meta: {Exists}|b.png.meta: {Created} 'image'", 0, "b.png.meta:image" },
        { "a.png a.png.meta", "a.png", null, "{\"b\":1}", $"a.png.meta: {Exists}, and the given settings aren't applied", 0, "" },
        { "a.png a.png.meta", "a.png", "other", "{\"refused\":1}", $"a.png.meta: {Exists}, and the given settings aren't applied", 0, "" },
        { "a.txt a.txt.meta", "a.txt", null, null, $"a.txt.meta: {Exists}", 0, "" },
        { "a.shd a.shd.meta", "a.shd", null, null, $"a.shd.meta: {Exists}", 0, "" },
        { "a.png a.png.meta a.png.META", "a.png", null, null, $"a.png.meta: {Exists}", 0, "" },
        { "a.png ui/b.png", "a.png ui/b.png a.png ui/../a.png", null, null, $"a.png.meta: {Created} 'image'|ui/b.png.meta: {Created} 'image'|a.png.meta: {Exists}|ui/../a.png.meta: {Exists}", 0, "a.png.meta:image ui/b.png.meta:image" },

        // Missing files: all are named, and nothing is created.
        { "a.png ui/ b.png.meta", "a.png x.png ui b.png ui/y.png none/z.png a.png/", null, null, "!the file '*x.png' wasn't found|!'*ui' is a folder, not a file|!the file '*b.png' wasn't found|!the file '*ui/y.png' wasn't found|!the file '*none/z.png' wasn't found|!the file '*a.png/' wasn't found", 3, "" },

        { "a.png", $"{Long(240)}/x.png {Long(240)}/y.png", null, null, $"!the file '*{Long(240)}/x.png' wasn't found|!the file '*{Long(240)}/y.png' wasn't found", 3, "" },

        // One bad file doesn't stop the next.
        { "a.txt b.png", "a.txt b.png", null, null, $"a.txt: error BEC1004: no importer claims its extension: name one with --importer|b.png.meta: {Created} 'image'", 7, "b.png.meta:image" },
        { "a.png", "a.png", "Image", null, $"a.png: error BEC1004: the importer 'Image' isn't registered; {Registered}", 7, "" },
        { "a.shd b.png", "a.shd b.png", null, null, $"a.shd: error BEC1014: the importer 'shader' makes no sidecar by itself: give its settings with --settings|b.png.meta: {Created} 'image'", 7, "b.png.meta:image" },
        { "a.png a.png.meta b.png", "a.png.meta b.png", "image", null, $"a.png.meta: error BEC1004: it is a sidecar itself and can't have one|b.png.meta: {Created} 'image'", 7, "b.png.meta:image" },
        { "old.META", "old.META", "image", null, "old.META: error BEC1004: it is a sidecar itself and can't have one", 7, "" },
        { ".0123456789abcdef.betmp", ".0123456789abcdef.betmp", "image", null, ".0123456789abcdef.betmp: error BEC1004: it has the name of a temporary file and can't have a sidecar", 7, "" },
        { "a.png a.png.meta/", "a.png", null, null, "a.png.meta: error BEC1015: a folder has the name of this sidecar: rename it", 7, "" },

        // A sidecar in other letters, unless it is another file's. Other orphans aren't looked for.
        { "a.png a.png.META b.png", "a.png b.png", null, null, $"a.png.META: error BEC1005: a sidecar's name ends in .meta in lower case: rename it|b.png.meta: {Created} 'image'", 7, "b.png.meta:image" },
        { "ui/a.png ui/A.png.meta", "ui/a.png", "other", null, "ui/A.png.meta: error BEC1005: there is no file 'A.png' beside it: move it to its file, or delete it", 7, "" },
        { "a.png A.png A.png.meta", "a.png", null, null, $"a.png.meta: {Created} 'image'", 0, "a.png.meta:image" },
        { "a.png a.png.META/ old.png.meta ui/a.png.META", "a.png", null, null, $"a.png.meta: {Created} 'image'", 0, "a.png.meta:image" },

        // Names that a path can't hold, one that leaves no room for a sidecar's, and one that does.
        { "ui/a:b.png ui/a:b.png.meta b.png", "ui/a:b.png b.png", null, null, $"!!'*ui/a:b.png' can't be part of a path: rename it|b.png.meta: {Created} 'image'", 7, "b.png.meta:image" },
        { Long(251), Long(251), null, null, $"{Long(251)}: error BEC1015: its name or path is too long for a .meta sidecar beside it", 7, "" },
        { Long(250), Long(250), null, null, $"{Long(250)}.meta: {Created} 'image'", 0, $"{Long(250)}.meta:image" },
    };

    [Theory]
    [MemberData(nameof(FileRows))]
    public void Files(string there, string arguments, string? importer, string? settings, string lines, int exitCode, string created)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Names that differ in letter case only, and those with a colon, need another file system.");
        foreach (string entry in there.Split(' '))
        {
            Add(entry);
        }

        Dictionary<string, string> before = Snapshot();

        (CookExitCode code, string[] printed) = Run(arguments.Split(' '), importer, settings);

        string folder = _temp.Combine("x")[..^1];
        Assert.Equal(
            lines.Split('|').Select(l =>
                l.StartsWith("!!", StringComparison.Ordinal) ? $"brutal-cook: error BEC1015: {l[2..].Replace("*", folder, StringComparison.Ordinal)}"
                : l[0] == '!' ? $"brutal-cook: error BEC0005: {l[1..].Replace("*", folder, StringComparison.Ordinal)}"
                : folder + l),
            printed);
        Assert.Equal((CookExitCode)exitCode, code);
        Dictionary<string, string> after = Snapshot();
        string[] expected = created.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected.Select(c => c.Split(':')[0]).Order(StringComparer.Ordinal), after.Keys.Except(before.Keys).Order(StringComparer.Ordinal));
        Assert.All(before, f => Assert.Equal(f.Value, after[f.Key]));
        Assert.All(expected, c =>
        {
            string text = after[c.Split(':')[0]];
            Assert.Equal(MetaRig.Sidecar(c.Split(':')[1], settings is null ? "{}" : "{\n    \"b\": 1\n  }", ("", IdIn(text))), text);
        });
    }

    /// <summary>
    /// The settings, what the importer <c>image</c> makes of them, the line of its file after the path, and whether the file of
    /// the other importer gets its sidecar.
    /// </summary>
    [Theory]
    [InlineData("""{"a":1,"a":2}""", "as they are", "BEC1008: a sidecar can't have these settings: a appears more than once (line 1, column 12)", false)]
    [InlineData("many", "as they are", "BEC1008: a sidecar can't have these settings: The sidecar can't be written: ", false)]
    [InlineData("{}", "refuses", "BEC1008: the size must be positive", true)]
    [InlineData("{}", "refuses in silence", "BEC1008: it failed without a message", true)]
    [InlineData("{}", "gives no result", "BEC0004: it failed without a message", true)]
    [InlineData("{}", "gives a list", "BEC0004: the importer 'image' gave settings that a sidecar can't have: ", true)]
    [InlineData("{}", "gives nothing", "BEC0004: the importer 'image' gave settings that a sidecar can't have: ", true)]
    [InlineData("{}", "gives too many", "BEC0004: the importer 'image' gave settings that a sidecar can't have: The sidecar can't be written: ", true)]
    [InlineData("{}", "gives broken memory", "BEC0002: the importer 'image' threw System.IO.IOException: gone", true)]
    [InlineData("{}", "throws", "BEC0002: the importer 'image' threw System.IO.IOException: broken", true)]
    [InlineData("{}", "throws in silence", "BEC0002: the importer 'image' threw BrutalEngine.Cook.Tests.Assets.MetaCommandTests+OddException", true)]
    [InlineData("{}", "throws twice", "BEC0002: the importer 'image' threw BrutalEngine.Cook.Tests.Assets.MetaCommandTests+OddException", true)]
    public void BadSettings(string settings, string behaviour, string start, bool isOtherCreated)
    {
        byte[] many = Encoding.UTF8.GetBytes($"{{\"a\":[{string.Join(',', Enumerable.Repeat('1', 200_000))}]}}");
        List<int> versions = [];
        _rig.Importers[0].Normalize = (given, version) =>
        {
            versions.Add(version);
            return behaviour switch
            {
                "refuses" => new EngineError(ErrorKind.InvalidData, "the size must be positive"),
                "refuses in silence" => new EngineError(ErrorKind.InvalidData, ""),
                "gives no result" => default(Result<ReadOnlyMemory<byte>>),
                "gives a list" => new Result<ReadOnlyMemory<byte>>("[]"u8.ToArray()),
                "gives nothing" => new Result<ReadOnlyMemory<byte>>(default(ReadOnlyMemory<byte>)),
                "gives too many" => new Result<ReadOnlyMemory<byte>>(many),
                "gives broken memory" => new Result<ReadOnlyMemory<byte>>(new BrokenMemory().Given),
                "throws" => throw new IOException("broken"),
                "throws in silence" => throw new OddException(() => ""),
                "throws twice" => throw new OddException(() => throw new IOException()),
                _ => new Result<ReadOnlyMemory<byte>>(JsonSerializer.SerializeToUtf8Bytes(given)),
            };
        };
        Add("a.png");
        Add("b.snd");

        (CookExitCode code, string[] lines) = Run(["a.png", "b.snd"], null, settings == "many" ? Encoding.UTF8.GetString(many) : settings);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith($"{_temp.Combine("a.png")}: error {start}", lines[0], StringComparison.Ordinal);
        Assert.True(start.EndsWith(": ", StringComparison.Ordinal) ? lines[0].Length > _temp.Combine("a.png: error ").Length + start.Length : lines[0].EndsWith(start, StringComparison.Ordinal), lines[0]);
        Assert.DoesNotContain("Parameter", lines[0], StringComparison.Ordinal);
        Assert.StartsWith(_temp.Combine(isOtherCreated ? $"b.snd.meta: {Created} 'sound'" : "b.snd: error BEC1008: "), lines[1], StringComparison.Ordinal);
        Assert.Equal(CookExitCode.AssetErrors, code);
        Assert.Equal(isOtherCreated ? ["a.png", "b.snd", "b.snd.meta"] : ["a.png", "b.snd"], Snapshot().Keys.Order(StringComparer.Ordinal));
        Assert.Equal(isOtherCreated ? [3] : [], versions);
    }

    /// <summary>What happens on the disk while the first file's settings are looked at, and the lines of both files.</summary>
    [Theory]
    [InlineData("the file goes", $"a.png: error BEC1015: {Gone}", $"ui/b.png.meta: {Created} 'image'", 7)]
    [InlineData("its sidecar appears", "a.png.meta: error BEC1016: it has appeared while cooking: cook again", $"ui/b.png.meta: {Created} 'image'", 4)]
    [InlineData("the next file goes", $"a.png.meta: {Created} 'image'", $"ui/b.png: error BEC1015: {Gone}", 7)]
    [InlineData("the next folder goes", $"a.png.meta: {Created} 'image'", $"ui/b.png: error BEC1015: {Gone}", 7)]
    public void ChangesMeanwhile(string change, string first, string second, int exitCode)
    {
        Add("a.png");
        Add("ui/b.png");
        bool isFirst = true;
        _rig.Importers[0].Normalize = (_, _) =>
        {
            if (isFirst)
            {
                isFirst = false;
                switch (change)
                {
                    case "the file goes":
                        File.Delete(_temp.Combine("a.png"));
                        break;
                    case "its sidecar appears":
                        Add("a.png.meta");
                        break;
                    case "the next file goes":
                        File.Delete(_temp.Combine("ui/b.png"));
                        break;
                    default:
                        Directory.Delete(_temp.Combine("ui"), recursive: true);
                        break;
                }
            }

            return new("{}"u8.ToArray());
        };

        (CookExitCode code, string[] lines) = Run(["a.png", "ui/b.png"], null, "{}");

        Assert.Equal([_temp.Combine(first), _temp.Combine(second)], lines);
        Assert.Equal((CookExitCode)exitCode, code);
        Dictionary<string, string> after = Snapshot();
        Assert.Equal(first.Contains(Created, StringComparison.Ordinal) || change == "its sidecar appears", after.ContainsKey("a.png.meta"));
        Assert.Equal(change == "its sidecar appears", after.GetValueOrDefault("a.png.meta") == "this is a.png.meta");
        Assert.Equal(second.Contains(Created, StringComparison.Ordinal), after.ContainsKey("ui/b.png.meta"));
        Assert.Equal(change != "the next folder goes", after.ContainsKey("ui"));
    }

    /// <summary>Links as files and as sidecars. None is replaced, and what they lead to stays as it is.</summary>
    [Fact]
    public void Links()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links on Windows needs Developer Mode or elevation.");
        foreach (string file in (string[])["real/a.png", "real/b.meta", "b.png", "c.png"])
        {
            Add(file);
        }

        foreach ((string link, string target) in ((string, string)[])[("a.png", "real/a.png"), ("b.png.meta", "real/b.meta"), ("c.png.meta", "nothing"), ("d.png", "nothing"), ("e.png", "e.png")])
        {
            File.CreateSymbolicLink(_temp.Combine(link), target);
        }

        (CookExitCode missing, string[] lines) = Run(["a.png", "d.png", "e.png"], null, null);
        Assert.Equal([$"brutal-cook: error BEC0005: the file '{_temp.Combine("d.png")}' wasn't found", $"brutal-cook: error BEC0005: the file '{_temp.Combine("e.png")}' wasn't found"], lines);
        Assert.Equal(CookExitCode.InputNotFound, missing);

        (CookExitCode code, lines) = Run(["a.png", "b.png", "c.png"], null, null);

        Assert.Equal([_temp.Combine($"a.png.meta: {Created} 'image'"), _temp.Combine($"b.png.meta: {Exists}"), _temp.Combine("c.png.meta: error BEC1016: it can't be written: it is a link, and writing would replace it")], lines);
        Assert.Equal(CookExitCode.OutputFailed, code);
        Assert.Equal("nothing", new FileInfo(_temp.Combine("c.png.meta")).LinkTarget);
        Dictionary<string, string> after = Snapshot();
        Assert.Equal(("this is real/a.png", "this is real/b.meta", 3), (after["real/a.png"], after["real/b.meta"], after.Keys.Count(k => k.StartsWith("real", StringComparison.Ordinal))));
    }

    /// <summary>
    /// A folder that can't be written, one that can't be listed, and one that can't be listed any more after its first file,
    /// which is enough for the second.
    /// </summary>
    [Fact]
    public void Permissions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no permissions of this kind.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Running as root, which ignores POSIX permissions.");
        const UnixFileMode Unlisted = UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (string file in (string[])["read/a.png", "hidden/b.png", "hidden/b.png.meta", "later/c.png", "later/d.png"])
        {
            Add(file);
        }

        int calls = 0;
        _rig.Importers[0].Normalize = (_, _) =>
        {
            // The first is for read/a.png, and hidden/b.png has none.
            ArchiveScratch.SetMode(_temp.Combine("later"), ++calls == 1 ? Unlisted | UnixFileMode.UserRead : Unlisted);
            return new("{}"u8.ToArray());
        };
        ArchiveScratch.SetMode(_temp.Combine("read"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        ArchiveScratch.SetMode(_temp.Combine("hidden"), Unlisted);
        try
        {
            (CookExitCode code, string[] lines) = Run(["read/a.png", "hidden/b.png", "later/c.png", "later/d.png"], null, "{}");

            Assert.Equal(4, lines.Length);
            Assert.StartsWith(_temp.Combine("read/a.png.meta: error BEC1016: it can't be written: 'a.png.meta': "), lines[0], StringComparison.Ordinal);
            Assert.StartsWith(_temp.Combine("hidden/b.png: error BEC1015: its folder can't be listed: "), lines[1], StringComparison.Ordinal);
            Assert.Equal([_temp.Combine($"later/c.png.meta: {Created} 'image'"), _temp.Combine($"later/d.png.meta: {Created} 'image'")], lines[2..]);
            Assert.Equal(CookExitCode.OutputFailed, code);
        }
        finally
        {
            foreach (string folder in (string[])["read", "hidden", "later"])
            {
                ArchiveScratch.SetMode(_temp.Combine(folder), Unlisted | UnixFileMode.UserRead);
            }
        }

        Assert.Equal(["hidden/b.png.meta", "later/c.png.meta", "later/d.png.meta"], Snapshot().Keys.Where(k => k.Contains(".meta", StringComparison.Ordinal) || k.Contains(".betmp", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    /// <summary>As it is usually typed: relative, and without a folder in front of the line.</summary>
    [Fact]
    public void RelativePath_IsShownAsTyped()
    {
        Add("ui/a.png");
        string typed = Path.GetRelativePath(Directory.GetCurrentDirectory(), _temp.Combine("ui/a.png"));

        (CookExitCode code, string[] lines) = Run([typed, "no such file.png"], null, null);

        Assert.Equal(["brutal-cook: error BEC0005: the file 'no such file.png' wasn't found"], lines);
        Assert.Equal(CookExitCode.InputNotFound, code);
        Assert.Equal([$"{typed}.meta: {Created} 'image'"], Run([typed], null, null).Lines);
    }

    /// <summary>What a run creates, the scan reads back without a finding, and it needs no more.</summary>
    [Fact]
    public void Created_IsReadyForTheScan()
    {
        Add("a.png");
        Add("b.shd");
        Assert.Equal(CookExitCode.Success, Run([_temp.Combine("a.png"), _temp.Combine("b.shd")], null, "{\"b\":1}").Code);

        MetaRig rig = new(AssetsFolder.OpenForWriting(_temp.Path).Value);
        SourceScan scan = rig.Scan();

        Assert.Equal(["a.png Ready", "b.shd Ready"], scan.Sources.Select(s => $"{s.Path.RelativePath} {s.State}"));
        Assert.Equal((CookFindings.None, true, 0), (scan.Findings, scan.IsComplete, rig.Lines.Length));
    }

    private (CookExitCode Code, string[] Lines) Run(string[] sources, string? importer, string? settings)
    {
        using StringWriter stdout = new();
        using StringWriter stderr = new() { NewLine = "\n" };
        string[] given = [.. sources.Select(s => Path.IsPathRooted(s) || s.StartsWith("..", StringComparison.Ordinal) || s.StartsWith("no such", StringComparison.Ordinal) ? s : _temp.Combine(s))];

        CookExitCode code = MetaCommand.Run(new MetaOptions(given, importer, settings, []), _rig.Registry, stdout, stderr);

        Assert.Empty(stdout.ToString());
        return (code, stderr.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private void Add(string entry)
    {
        string path = _temp.Combine(entry);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!entry.EndsWith('/'))
        {
            File.WriteAllText(path, $"this is {entry}");
        }
    }

    /// <summary>Every file and folder below the scratch folder, temporary ones included, with its text.</summary>
    private Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFileSystemEntries(_temp.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .ToDictionary(e => Path.GetRelativePath(_temp.Path, e), e => File.Exists(e) && new FileInfo(e).LinkTarget is null ? File.ReadAllText(e) : "");

    private static string Long(int length) => new string('n', length - 4) + ".png";

    private static AssetId IdIn(string sidecar)
    {
        using var document = JsonDocument.Parse(sidecar);
        return AssetId.Parse(document.RootElement.GetProperty("assets"u8)[0].GetProperty("id"u8).GetString()!);
    }

    private sealed class OddException(Func<string> message) : Exception
    {
        public override string Message => message();
    }

    /// <summary>Memory that is no longer there when it is read.</summary>
    private sealed class BrokenMemory : MemoryManager<byte>
    {
        public ReadOnlyMemory<byte> Given => CreateMemory(2);

        public override Span<byte> GetSpan() => throw new IOException("gone");

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
        }
    }
}
