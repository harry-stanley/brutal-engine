using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="SourceScan"/> over a folder in memory.</summary>
public sealed class SourceScanTests
{
    private const string NoAccess = "no access";
    private const string Temporary = ".0123456789abcdef.betmp";

    /// <summary>A name that is one byte too long for a path.</summary>
    private static readonly string _long = new string('n', 252) + ".png";

    /// <summary>One that has as many bytes, in 130 characters.</summary>
    private static readonly string _longInBytes = new string('\u00E9', 126) + ".png";

    /// <summary>What a name is made of: letters around '/', an accent, U+FF5E, and U+1F600, whose first half comes before U+FF5E.</summary>
    private static readonly string[] _parts = ["a", "b", "B", "a-b", "a b", "a.b", "\u00E9", "\uFF5E", "\U0001F600", Temporary];

    private static readonly string[] _endings = ["", "", ".png", ".png", ".PNG", ".txt", ".png.txt", ".png.meta", ".png.META"];

    /// <summary>Random trees, half of whose files have a sidecar, against the rules written a second time.</summary>
    [Fact]
    public void Order_DoesNotDependOnTheListing()
    {
        var name = Gen.Select(Gen.Int[0, _parts.Length - 1], Gen.Int[0, _endings.Length - 1], (part, ending) => _parts[part] + _endings[ending]);
        Gen<string> path = name.Array[1, 4].Select(names => string.Join('/', names));
        Gen.Select(path.Array[0, 40], Gen.Int).Sample((paths, seed) =>
        {
            ScanRig rig = new();
            Random random = new(seed);
            string[] tried = [.. paths.Concat(paths.Where(_ => random.Next(2) == 0).Select(p => p + ".meta")).Distinct()];
            HashSet<string> added = [.. tried.Where((p, i) => rig.Folder.TryAdd(p, ScanRig.Sidecar("image", i)))];
            rig.Folder.Listing = (_, entries) => List([.. entries.OrderBy(_ => random.Next())]);

            SourceScan scan = rig.Run();

            (string Path, string Found)[] expected = [.. added.Select(p => Expect(p, added)).Where(e => e.Found.Length > 0)];
            Array.Sort(expected, (x, y) => string.CompareOrdinal(x.Path, y.Path));
            Assert.Equal(expected.Where(e => e.Found is "Ready" or "NeedsMeta"), scan.Sources.Select(s => (s.Path.RelativePath, s.State.ToString())));
            Assert.Equal(expected.Where(e => e.Found == "Ready").Select(e => e.Path + ".meta").Order(StringComparer.Ordinal), rig.Folder.Opened);
            Assert.Equal(expected.Where(e => e.Found.StartsWith("BEC1005", StringComparison.Ordinal)).Select(e => e.Path), scan.Orphans.Select(o => o.RelativePath));
            Assert.Equal(expected.Where(e => e.Found.StartsWith("BEC", StringComparison.Ordinal)).Select(e => $"assets/{e.Path}: error {e.Found}"), rig.Lines);
        });

        // What is found for a file, and the path that it is found at.
        static (string Path, string Found) Expect(string path, HashSet<string> files)
        {
            string file = path[(path.LastIndexOf('/') + 1)..];
            string source = path[..^Math.Min(path.Length, 5)];
            return file == Temporary ? (path, "")
                : path.EndsWith(".META", StringComparison.Ordinal) ? (path, "BEC1005: a sidecar's name ends in .meta in lower case: rename it")
                : path.EndsWith(".meta", StringComparison.Ordinal)
                    ? source.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? (path, $"BEC1005: '{file[..^5]}' is a sidecar itself and can't have one: delete it")
                    : files.Contains(source) && file[..^5] != Temporary ? (path, "")
                    : (path, $"BEC1005: there is no file '{file[..^5]}' beside it: move it to its file, or delete it")
                : files.Contains(path + ".meta") ? (path, "Ready")
                : !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? (path, "")
                : files.Any(f => f.StartsWith(path + ".meta/", StringComparison.Ordinal)) ? (path + ".meta", "BEC1015: a folder has the name of this sidecar: rename it")
                : (path, "NeedsMeta");
        }
    }

    /// <summary>'-' and ' ' sort before '/', capitals before small letters, and a pair of surrogates before U+FF5E.</summary>
    [Fact]
    public void Order_IsThatOfTheWholePath()
    {
        string[] sorted = ["B.png", "a b.png", "a-b.png", "a/x.png", "a/y/z.png", "a0.png", "b.png", "\u00E9.png", "\U0001F600.png", "\uFF5E.png"];
        ScanRig rig = new();
        rig.Folder.Add([.. sorted.Reverse()]).Listing = (_, entries) => List([.. entries.Reverse()]);

        Assert.Equal(sorted, rig.Run().Sources.Select(s => s.Path.RelativePath));
    }

    [Theory]
    [InlineData(Temporary, false)]
    [InlineData(".0123456789abcde.betmp", true)]
    [InlineData(".0123456789abcdef0.betmp", true)]
    [InlineData(".0123456789abcdeF.betmp", true)]
    [InlineData(".0123456789abcdeg.betmp", true)]
    [InlineData(".0123456789abcdef.betmP", true)]
    [InlineData("_0123456789abcdef.betmp", true)]
    public void TemporaryFiles_ArePassedOver(string name, bool isSource)
    {
        ScanRig rig = new();
        rig.Folder.Add(name, $"folder/{name}/x.png");

        string[] expected = [name, $"folder/{name}/x.png"];
        Assert.Equal(expected[(isSource ? 0 : 1)..], rig.Run().Sources.Select(s => s.Path.RelativePath));
        Assert.Empty(rig.Lines);
    }

    /// <summary>The importer is the one that the sidecar names, also when another claims the extension or none does.</summary>
    [Theory]
    [InlineData("a.png")]
    [InlineData("a.txt")]
    public void Ready_HasItsSidecar(string path)
    {
        string sidecar = ScanRig.Sidecar("odd", 1, 2);
        ScanRig rig = new();
        rig.Folder.AddWithSidecar(path, sidecar);

        SourceEntry source = Assert.Single(rig.Run(locked: true).Sources);

        Assert.Equal((VfsPath.Parse($"res://{path}"), VfsPath.Parse($"res://{path}.meta"), SourceState.Ready), (source.Path, source.MetaPath, source.State));
        Assert.Equal("odd", source.Importer.Info.Id);
        Assert.Equal([ScanRig.Id(1), ScanRig.Id(2)], source.Meta!.Assets.Select(a => a.Id.ToString()));
        Assert.Equal(sidecar, Encoding.UTF8.GetString(source.MetaBytes!));
        Assert.Empty(rig.Lines);
    }

    /// <summary>The files, what every sidecar among them has, and the line.</summary>
    public static TheoryData<string, string, string?> FindingRows() => new()
    {
        { "ui/a.png ui/a.png.meta", "{\n  \"version\": 0\n}", "assets/ui/a.png.meta(2,14): error BEC1002: version 0 isn't a sidecar version; the first is 1" },
        { "a.txt a.txt.meta", "{\n  \"version\": 0\n}", "assets/a.txt.meta(2,14): error BEC1002: version 0 isn't a sidecar version; the first is 1" },
        { "a.png a.png.meta", ScanRig.Sidecar("image", 1, 1), "assets/a.png.meta(1,166): error BEC1002: assets[1].id must be unique, but assets[0] has the same id" },
        { "a.png a.png.meta", "{\n  \"version\": 2\n}", "assets/a.png.meta(2,14): error BEC1006: version 2 is newer than this reader" },
        { "a.png a.png.meta", ScanRig.Sidecar("other", 1), "assets/a.png.meta: error BEC1004: the importer 'other' isn't registered; registered are 'atlas', 'image', 'odd', 'shader'" },
        { "ui/a.png.meta b/a.png.txt", "", "assets/ui/a.png.meta: error BEC1005: there is no file 'a.png' beside it: move it to its file, or delete it" },
        { "a.png/b.txt a.png.meta", "", "assets/a.png.meta: error BEC1005: there is no file 'a.png' beside it: move it to its file, or delete it" },
        { "A.txt a.txt.meta", "", "assets/a.txt.meta: error BEC1005: there is no file 'a.txt' beside it: move it to its file, or delete it" },
        { $"{Temporary} {Temporary}.meta", "", $"assets/{Temporary}.meta: error BEC1005: there is no file '{Temporary}' beside it: move it to its file, or delete it" },
        { "a.txt a.txt.Meta", "", "assets/a.txt.Meta: error BEC1005: a sidecar's name ends in .meta in lower case: rename it" },
        { "a.png.meta.meta", "", "assets/a.png.meta.meta: error BEC1005: 'a.png.meta' is a sidecar itself and can't have one: delete it" },
        { "a.png a.png.meta/b.txt", "", "assets/a.png.meta: error BEC1015: a folder has the name of this sidecar: rename it" },
        { "a.shd a.shd.meta/b.txt", "", "assets/a.shd.meta: error BEC1015: a folder has the name of this sidecar: rename it" },
        { $"ui/{_long[1..]}", "", $"assets/ui/{_long[1..]}: error BEC1015: its name or path is too long for a .meta sidecar beside it" },
        { "a.shd", "", "assets/a.shd: info BEC1014: the importer 'shader' needs settings for it: run brutal-cook meta <file> --settings <json>" },
        { ".meta ui/.META a.txt a.txt.meta/b.txt b.meta/c.txt", "", null },
    };

    /// <summary>With and without <c>--locked</c>, and the source is in neither result.</summary>
    [Theory]
    [MemberData(nameof(FindingRows))]
    public void Finding_IsReported(string files, string sidecar, string? line)
    {
        foreach (bool locked in (bool[])[false, true])
        {
            ScanRig rig = new();
            foreach (string file in files.Split(' '))
            {
                Assert.True(rig.Folder.TryAdd(file, sidecar), file);
            }

            SourceScan scan = rig.Run(locked);

            bool isError = line?.Contains(": error ", StringComparison.Ordinal) ?? false;
            Assert.Equal(line is null ? [] : [line], rig.Lines);
            Assert.Equal(isError ? CookFindings.AssetErrors : CookFindings.None, scan.Findings);
            Assert.Equal(isError ? CookExitCode.AssetErrors : CookExitCode.Success, scan.Findings.ToExitCode());
            Assert.Empty(scan.Sources);
            Assert.Equal(line?.Contains("BEC1005", StringComparison.Ordinal) ?? false ? [line[7..line.IndexOf(": error", StringComparison.Ordinal)]] : [], scan.Orphans.Select(o => o.RelativePath));
        }
    }

    [Theory]
    [InlineData("a.png", false, "", "a.png", CookFindings.None, 0)]
    [InlineData("a.png", true, "a.png: error BEC1001", "", CookFindings.LockedFindings, 6)]
    [InlineData("a.shd b.png", false, "a.shd: info BEC1014", "b.png", CookFindings.None, 0)]
    [InlineData("a.shd b.png", true, "a.shd: info BEC1014|b.png: error BEC1001", "", CookFindings.LockedFindings, 6)]
    [InlineData("Hero.PNG hero.png.meta", false, "hero.png.meta: error BEC1005", "Hero.PNG", CookFindings.AssetErrors, 7)]
    [InlineData("a.png a.png.META", true, "a.png: error BEC1001|a.png.META: error BEC1005", "", CookFindings.LockedFindings | CookFindings.AssetErrors, 7)]
    public void Locked(string files, bool locked, string lines, string sources, int findings, int exitCode)
    {
        ScanRig rig = new();
        rig.Folder.Add(files.Split(' '));

        SourceScan scan = rig.Run(locked);

        Assert.Equal(lines, string.Join('|', rig.Lines.Select(l => l[7..(l.IndexOf(" BEC", StringComparison.Ordinal) + 8)])));
        Assert.All(rig.Lines.Where(l => l.Contains("BEC1001", StringComparison.Ordinal)), l => Assert.EndsWith(": it has no .meta sidecar, and --locked creates none", l, StringComparison.Ordinal));
        Assert.Equal((CookFindings)findings, scan.Findings);
        Assert.Equal((CookExitCode)exitCode, scan.Findings.ToExitCode());
        Assert.Equal(sources, string.Join(' ', scan.Sources.Select(s => s.Path.RelativePath)));
        Assert.All(scan.Sources, s => Assert.Equal((SourceState.NeedsMeta, s.Path + ".meta", "image"), (s.State, s.MetaPath.ToString(), s.Importer.Info.Id)));
        Assert.All(scan.Sources, s => Assert.True(s.Meta is null && s.MetaBytes is null));
    }

    [Theory]
    [InlineData(2, "'s00.png.meta', 's01.png.meta'")]
    [InlineData(8, "'s00.png.meta', 's01.png.meta', 's02.png.meta', 's03.png.meta', 's04.png.meta', 's05.png.meta', 's06.png.meta', 's07.png.meta'")]
    [InlineData(9, "'s00.png.meta', 's01.png.meta', 's02.png.meta', 's03.png.meta', 's04.png.meta', 's05.png.meta', 's06.png.meta', 's07.png.meta' and 1 more")]
    [InlineData(10, "'s00.png.meta', 's01.png.meta', 's02.png.meta', 's03.png.meta', 's04.png.meta', 's05.png.meta', 's06.png.meta', 's07.png.meta' and 2 more")]
    public void SharedIds(int count, string named)
    {
        ScanRig rig = new(isJson: true);
        rig.Folder.AddWithSidecar("other.png", ScanRig.Sidecar("image", 99));
        for (int i = count - 1; i >= 0; i--)
        {
            rig.Folder.AddWithSidecar($"s{i:00}.png", ScanRig.Sidecar("image", i, 77));
        }

        SourceScan scan = rig.Run();

        string id = ScanRig.Id(77);
        Assert.Equal([$$"""{"severity":"error","code":"BEC1003","file":"s{{count - 1:00}}.png.meta","asset":"{{id}}","message":"the id {{id}} is in {{count}} sidecars: {{named}}"}"""], rig.Lines);
        Assert.Equal(CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(["other.png"], scan.Sources.Select(s => s.Path.RelativePath));
    }

    /// <summary>By the last sidecar and then by the place in it. One with an unknown importer counts, and an orphan isn't read.</summary>
    [Fact]
    public void SharedIds_ComeLast()
    {
        ScanRig rig = new();
        rig.Folder.AddWithSidecar("a.png", ScanRig.Sidecar("image", 1, 2, 3)).AddWithSidecar("b.png", ScanRig.Sidecar("image", 3, 2)).AddWithSidecar("c.png", ScanRig.Sidecar("image", 4, 1))
            .AddWithSidecar("d.png", ScanRig.Sidecar("other", 4)).AddWithSidecar("e.png", ScanRig.Sidecar("image", 5));
        Assert.True(rig.Folder.TryAdd("z.png.meta", ScanRig.Sidecar("image", 5)));

        SourceScan scan = rig.Run();

        Assert.Equal(
            [
                "assets/d.png.meta: error BEC1004: the importer 'other' isn't registered; registered are 'atlas', 'image', 'odd', 'shader'",
                "assets/z.png.meta: error BEC1005: there is no file 'z.png' beside it: move it to its file, or delete it",
                $"assets/b.png.meta: error BEC1003: the id {ScanRig.Id(3)} is in 2 sidecars: 'a.png.meta', 'b.png.meta'",
                $"assets/b.png.meta: error BEC1003: the id {ScanRig.Id(2)} is in 2 sidecars: 'a.png.meta', 'b.png.meta'",
                $"assets/c.png.meta: error BEC1003: the id {ScanRig.Id(1)} is in 2 sidecars: 'a.png.meta', 'c.png.meta'",
                $"assets/d.png.meta: error BEC1003: the id {ScanRig.Id(4)} is in 2 sidecars: 'c.png.meta', 'd.png.meta'",
            ],
            rig.Lines);
        Assert.Equal(["e.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.DoesNotContain("z.png.meta", rig.Folder.Opened);
    }

    /// <summary>The order is that of the sidecars: a.png-b.png.meta comes before a.png.meta, but a.png before a.png-b.png.</summary>
    [Fact]
    public void SharedIds_HaveTheOrderOfTheSidecars()
    {
        ScanRig rig = new();
        rig.Folder.AddWithSidecar("a.png", ScanRig.Sidecar("image", 1)).AddWithSidecar("a.png-b.png", ScanRig.Sidecar("image", 1));

        Assert.Empty(rig.Run().Sources);

        Assert.Equal([$"assets/a.png.meta: error BEC1003: the id {ScanRig.Id(1)} is in 2 sidecars: 'a.png-b.png.meta', 'a.png.meta'"], rig.Lines);
    }

    /// <summary>A file that was deleted after its folder was listed looks as a link that leads nowhere does.</summary>
    [Fact]
    public void SourceThatIsGone_IsReported()
    {
        ScanRig rig = new();
        rig.Folder.Add("b.png").Listing = (_, entries) => List([new VfsEntry("a.png", VfsEntryKind.File, 1), .. entries]);

        SourceScan scan = rig.Run();

        Assert.Equal(["assets/a.png: error BEC1015: it can't be found: it was deleted, or is a link whose target is missing or can't be reached"], rig.Lines);
        Assert.Equal(["b.png"], scan.Sources.Select(s => s.Path.RelativePath));
    }

    /// <summary>Entries that the file system in memory can't have are added to its lists.</summary>
    public static TheoryData<string, string, bool, string?> BadNameRows() => new()
    {
        // Folder, name of an entry in it, whether that is a folder, and the line.
        { "ui", "a:b", true, "assets/ui: error BEC1015: 'a:b' can't be part of a path: rename it" },
        { "", "a:b", true, "assets/: error BEC1015: 'a:b' can't be part of a path: rename it" },
        { "ui", "a:b.png", false, "assets/ui: error BEC1015: 'a:b.png' can't be part of a path: rename it" },
        { "ui", "con.old.PNG", false, "assets/ui: error BEC1015: 'con.old.PNG' can't be part of a path: rename it" },
        { "ui", "a.b:c.png", false, "assets/ui: error BEC1015: 'a.b:c.png' can't be part of a path: rename it" },
        { "ui", "a:b.txt.meta", false, "assets/ui: error BEC1015: 'a:b.txt.meta' can't be part of a path: rename it" },
        { "ui", "a:b.META", false, "assets/ui: error BEC1015: 'a:b.META' can't be part of a path: rename it" },
        { "ui", "has a sidecar.", false, "assets/ui: error BEC1015: 'has a sidecar.' can't be part of a path: rename it" },
        { "ui", "a:b.atlas.json", false, "assets/ui: error BEC1015: 'a:b.atlas.json' can't be part of a path: rename it" },
        { "ui", _long, false, $"assets/ui: error BEC1015: '{_long}' can't be part of a path: its name or path is too long" },
        { "ui", _long, true, $"assets/ui: error BEC1015: '{_long}' can't be part of a path: its name or path is too long" },
        { "ui", _longInBytes, false, $"assets/ui: error BEC1015: '{_longInBytes}' can't be part of a path: its name or path is too long" },
        { "ui", $":{_long[2..]}", false, $"assets/ui: error BEC1015: ':{_long[2..]}' can't be part of a path: rename it" },
        { "ui", "a/b.png", false, "assets/ui: error BEC1015: 'a/b.png' can't be part of a path: rename it" },
        { "ui", ".", true, "assets/ui: error BEC1015: '.' can't be part of a path: rename it" },
        { "ui", "a:b.txt", false, null },
        { "ui", "a:b.json", false, null },
        { "ui", "a:b.png.", false, null },
        { "ui", ":", false, null },
    };

    [Theory]
    [MemberData(nameof(BadNameRows))]
    public void BadNames(string folder, string name, bool isFolder, string? line)
    {
        ScanRig rig = new();
        VfsEntry bad = new(name, isFolder ? VfsEntryKind.Directory : VfsEntryKind.File, 0);
        VfsEntry sidecar = new("has a sidecar..meta", VfsEntryKind.File, 0);
        rig.Folder.Add("a.png", "ui/b.png", "z.png").Listing = (path, entries) =>
            path != folder ? List(entries) : name.Contains("sidecar", StringComparison.Ordinal) ? List([bad, sidecar, .. entries]) : List([bad, .. entries]);

        SourceScan scan = rig.Run();

        Assert.Equal(line is null ? [] : [line], rig.Lines);
        Assert.Equal(line is null ? CookFindings.None : CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(["a.png", "ui/b.png", "z.png"], scan.Sources.Select(s => s.Path.RelativePath));
    }

    /// <summary>A path has at most 1,024 bytes, <c>res://</c> included, and so has its sidecar's. This one has fewer characters.</summary>
    [Theory]
    [InlineData(1019, null)]
    [InlineData(1020, "/*: error BEC1015: its name or path is too long for a .meta sidecar beside it")]
    [InlineData(1024, "/*: error BEC1015: its name or path is too long for a .meta sidecar beside it")]
    [InlineData(1025, ": error BEC1015: '*' can't be part of a path: its name or path is too long")]
    public void LongPaths(int length, string? line)
    {
        ScanRig rig = new();
        string folder = string.Concat(Enumerable.Repeat("/\u00E9", 332))[1..] + "/d/d";
        string name = new string('n', length - 1010) + ".png";
        rig.Folder.Add($"{folder}/{name}");

        SourceScan scan = rig.Run();

        Assert.Equal(line is null ? [] : [$"assets/{folder}{line.Replace("*", name, StringComparison.Ordinal)}"], rig.Lines);
        Assert.Equal(line is null ? 1 : 0, scan.Sources.Count);
    }

    [Theory]
    [InlineData("ui", ErrorKind.Unavailable, "assets/ui: error BEC1015: the folder can't be listed: no access", 7)]
    [InlineData("ui", ErrorKind.Unsupported, "assets/ui: error BEC1015: no access", 7)]
    [InlineData("", ErrorKind.Io, "assets/: error BEC1015: the folder can't be listed: no access", 3)]
    [InlineData("ui/b.png.meta", ErrorKind.Unavailable, "assets/ui/b.png.meta: error BEC1015: it can't be read: no access", 7)]
    [InlineData("ui/b.png.meta", ErrorKind.NotFound, "assets/ui/b.png.meta: error BEC1015: it can't be read: no access", 7)]
    public void Unreadable(string path, ErrorKind kind, string line, int exitCode)
    {
        ScanRig rig = new();
        rig.Folder.AddWithSidecar("ui/b.png", ScanRig.Sidecar("image", 1)).AddWithSidecar("z/d.png", ScanRig.Sidecar("image", 2)).Add("a.png");
        rig.Folder.Listing = (folder, entries) => folder == path ? new EngineError(kind, NoAccess) : List(entries);
        rig.Folder.Opening = file => file == path ? new EngineError(kind, NoAccess) : null;

        SourceScan scan = rig.Run();

        Assert.Equal([line], rig.Lines);
        Assert.Equal((CookExitCode)exitCode, scan.Findings.ToExitCode());
        Assert.Equal(path.Length == 0 ? [] : ["a.png", "z/d.png"], scan.Sources.Select(s => s.Path.RelativePath));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void LongSidecar(int over)
    {
        ScanRig rig = new();
        rig.Folder.AddWithSidecar("a.png", ScanRig.Sidecar("image", 1).PadRight(1_048_576 + over));

        SourceScan scan = rig.Run();

        Assert.Equal(over == 0 ? [] : ["assets/a.png.meta: error BEC1002: the sidecar is longer than the limit of 1048576 bytes"], rig.Lines);
        Assert.Equal(1 - over, scan.Sources.Count);
    }

    /// <summary>By the path that each line shows: a.png-b.png comes before a.png.meta, and so it does here.</summary>
    [Fact]
    public void SeveralFindings_KeepTheOrder()
    {
        ScanRig rig = new();
        VfsEntry[] bad = [new("b:", VfsEntryKind.Directory, 0), new("a:", VfsEntryKind.Directory, 0)];
        rig.Folder.AddWithSidecar("a.png", "{}").AddWithSidecar("y.png", ScanRig.Sidecar("image", 1)).AddWithSidecar("z.png", ScanRig.Sidecar("image", 1))
            .Add("a.png-b.png", "a/x.png", "a-b/x.png", "a/sub/x.png", "a/old.png.meta", "zz.shd");
        rig.Folder.Listing = (path, entries) => path switch
        {
            "a" => List([.. bad, .. entries]),
            "a-b" => new EngineError(ErrorKind.Io, "gone"),
            "a/sub" => new EngineError(ErrorKind.Io, "broken"),
            _ => List(entries),
        };

        SourceScan scan = rig.Run(locked: true);

        Assert.Equal(
            [
                "assets/a: error BEC1015: 'a:' can't be part of a path: rename it",
                "assets/a: error BEC1015: 'b:' can't be part of a path: rename it",
                "assets/a-b: error BEC1015: the folder can't be listed: gone",
                "assets/a.png-b.png: error BEC1001: it has no .meta sidecar, and --locked creates none",
                "assets/a.png.meta(1,1): error BEC1002: version is missing",
                "assets/a/old.png.meta: error BEC1005: there is no file 'old.png' beside it: move it to its file, or delete it",
                "assets/a/sub: error BEC1015: the folder can't be listed: broken",
                "assets/a/x.png: error BEC1001: it has no .meta sidecar, and --locked creates none",
                "assets/zz.shd: info BEC1014: the importer 'shader' needs settings for it: run brutal-cook meta <file> --settings <json>",
                $"assets/z.png.meta: error BEC1003: the id {ScanRig.Id(1)} is in 2 sidecars: 'y.png.meta', 'z.png.meta'",
            ],
            rig.Lines);
        Assert.Equal(CookFindings.AssetErrors | CookFindings.LockedFindings, scan.Findings);
        Assert.Equal(CookExitCode.AssetErrors, scan.Findings.ToExitCode());
        Assert.Empty(scan.Sources);
    }

    [Theory]
    [InlineData(500, 1)]
    [InlineData(0, 20_000)]
    public void LargeTrees(int depth, int count)
    {
        ScanRig rig = new();
        string folder = string.Concat(Enumerable.Repeat("d/", depth));
        string[] paths = [.. Enumerable.Range(0, count).Select(i => $"{folder}{i:00000}.png")];
        rig.Folder.Add(paths);

        SourceScan scan = rig.Run();

        Assert.Equal(paths, scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Equal(depth + 1, rig.Folder.Listed.Count);
        Assert.Equal(depth + 1, rig.Folder.Listed.Distinct().Count());
    }

    /// <summary>The folder during whose listing the scan is cancelled; null: it is before the scan.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("b")]
    public void Cancelled(string? during)
    {
        ScanRig rig = new();
        rig.Folder.AddWithSidecar("1.png", ScanRig.Sidecar("image", 1)).Add("0.png", "a/1.png", "b/2.png", "b/3.png").Listing = (path, entries) =>
        {
            if (path == during)
            {
                rig.Cancellation.Cancel();
            }

            return path.Length == 0 ? List([.. entries, new VfsEntry("c:", VfsEntryKind.Directory, 0)]) : List(entries);
        };
        if (during is null)
        {
            rig.Cancellation.Cancel();
        }

        SourceScan scan = rig.Run();

        Assert.Equal(during is null ? CookFindings.Cancelled : CookFindings.Cancelled | CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(CookExitCode.Cancelled, scan.Findings.ToExitCode());
        Assert.Equal(during is null ? [] : ["", "b"], rig.Folder.Listed);
        Assert.Empty(rig.Folder.Opened);
        Assert.Equal(during is null ? [] : ["0.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Equal(during is null ? [] : ["assets/: error BEC1015: 'c:' can't be part of a path: rename it"], rig.Lines);
    }

    /// <summary>What was read until then is there, and its problems and shared ids are printed.</summary>
    [Fact]
    public void Cancelled_BetweenTwoSidecars()
    {
        ScanRig rig = new();
        foreach (string path in (string[])["a.png", "b.png", "c.png", "d.png"])
        {
            rig.Folder.AddWithSidecar(path, ScanRig.Sidecar("image", path[0] == 'a' ? 1 : 2));
        }

        rig.Folder.Opening = path =>
        {
            if (path == "c.png.meta")
            {
                rig.Cancellation.Cancel();
            }

            return null;
        };

        SourceScan scan = rig.Run();

        Assert.Equal(CookFindings.Cancelled | CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(["a.png.meta", "b.png.meta", "c.png.meta"], rig.Folder.Opened);
        Assert.Equal(["a.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Equal([$"assets/c.png.meta: error BEC1003: the id {ScanRig.Id(2)} is in 2 sidecars: 'b.png.meta', 'c.png.meta'"], rig.Lines);
    }

    private static Result<IReadOnlyList<VfsEntry>> List(IReadOnlyList<VfsEntry> entries) => new(entries);
}
