using System;
using System.Collections.Generic;
using System.Linq;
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

    /// <summary>A name that is one byte too long for a path.</summary>
    private static readonly string _long = new string('n', 252) + ".png";

    /// <summary>What a name is made of: letters around '/', an accent, U+FF5E, and U+1F600, whose first half comes before U+FF5E.</summary>
    private static readonly string[] _parts = ["a", "b", "B", "a-b", "a b", "a.b", "\u00E9", "\uFF5E", "\U0001F600", ".0123456789abcdef.betmp"];

    private static readonly string[] _endings = ["", "", ".png", ".png", ".PNG", ".txt", ".png.txt"];

    [Fact]
    public void Order_DoesNotDependOnTheListing()
    {
        var name = Gen.Select(Gen.Int[0, _parts.Length - 1], Gen.Int[0, _endings.Length - 1], (part, ending) => _parts[part] + _endings[ending]);
        Gen<string> path = name.Array[1, 4].Select(names => string.Join('/', names));
        Gen.Select(path.Array[0, 40], Gen.Int).Sample((paths, seed) =>
        {
            ScanRig rig = new();
            Random random = new(seed);
            string[] added = [.. paths.Distinct().Where(rig.Folder.TryAdd)];
            rig.Folder.Listing = (_, entries) => List([.. entries.OrderBy(_ => random.Next())]);

            SourceScan scan = rig.Run();

            string[] expected = [.. added.Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase))];
            Array.Sort(expected, string.CompareOrdinal);
            Assert.Equal(expected, scan.Sources.Select(s => s.RelativePath));
            Assert.Equal(CookFindings.None, scan.Findings);
            Assert.Empty(rig.Lines);
        });
    }

    /// <summary>'-' and ' ' sort before '/', capitals before small letters, and a pair of surrogates before U+FF5E.</summary>
    [Fact]
    public void Order_IsThatOfTheWholePath()
    {
        string[] sorted = ["B.png", "a b.png", "a-b.png", "a/x.png", "a/y/z.png", "a0.png", "b.png", "\u00E9.png", "\U0001F600.png", "\uFF5E.png"];
        ScanRig rig = new();
        rig.Folder.Add([.. sorted.Reverse()]).Listing = (_, entries) => List([.. entries.Reverse()]);

        Assert.Equal(sorted, rig.Run().Sources.Select(s => s.RelativePath));
    }

    [Theory]
    [InlineData(".0123456789abcdef.betmp", false)]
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
        Assert.Equal(expected[(isSource ? 0 : 1)..], rig.Run().Sources.Select(s => s.RelativePath));
        Assert.Empty(rig.Lines);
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
        { "ui", "a:b.atlas.json", false, "assets/ui: error BEC1015: 'a:b.atlas.json' can't be part of a path: rename it" },
        { "ui", _long, false, $"assets/ui: error BEC1015: '{_long}' can't be part of a path: rename it" },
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
        rig.Folder.Add("a.png", "ui/b.png", "z.png").Listing = (path, entries) => path == folder ? List([bad, .. entries]) : List(entries);

        SourceScan scan = rig.Run();

        Assert.Equal(line is null ? [] : [line], rig.Lines);
        Assert.Equal(line is null ? CookFindings.None : CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(["a.png", "ui/b.png", "z.png"], scan.Sources.Select(s => s.RelativePath));
    }

    [Theory]
    [InlineData("ui", ErrorKind.Unavailable, "assets/ui: error BEC1015: the folder can't be listed: no access", 7)]
    [InlineData("ui", ErrorKind.Unsupported, "assets/ui: error BEC1015: no access", 7)]
    [InlineData("", ErrorKind.Io, "assets/: error BEC1015: the folder can't be listed: no access", 3)]
    public void Unreadable(string folder, ErrorKind kind, string line, int exitCode)
    {
        ScanRig rig = new();
        rig.Folder.Add("a.png", "ui/b.png", "ui/sub/c.png", "z/d.png").Listing = (path, entries) => path == folder ? new EngineError(kind, NoAccess) : List(entries);

        SourceScan scan = rig.Run();

        Assert.Equal([line], rig.Lines);
        Assert.Equal((CookExitCode)exitCode, scan.Findings.ToExitCode());
        Assert.Equal(folder.Length == 0 ? [] : ["a.png", "z/d.png"], scan.Sources.Select(s => s.RelativePath));
    }

    [Fact]
    public void SeveralFindings_KeepTheOrder()
    {
        ScanRig rig = new();
        VfsEntry[] bad = [new("b:", VfsEntryKind.Directory, 0), new("a:", VfsEntryKind.Directory, 0)];
        rig.Folder.Add("a/x.png", "a-b/x.png", "a/sub/x.png").Listing = (path, entries) =>
            path switch
            {
                "a" => List([.. bad, .. entries]),
                "a-b" => new EngineError(ErrorKind.Io, "gone"),
                "a/sub" => new EngineError(ErrorKind.Io, "broken"),
                _ => List(entries),
            };

        SourceScan scan = rig.Run();

        Assert.Equal(
            [
                "assets/a: error BEC1015: 'a:' can't be part of a path: rename it",
                "assets/a: error BEC1015: 'b:' can't be part of a path: rename it",
                "assets/a-b: error BEC1015: the folder can't be listed: gone",
                "assets/a/sub: error BEC1015: the folder can't be listed: broken",
            ],
            rig.Lines);
        Assert.Equal(CookFindings.AssetErrors, scan.Findings);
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

        Assert.Equal(paths, scan.Sources.Select(s => s.RelativePath));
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
        rig.Folder.Add("0.png", "a/1.png", "b/2.png", "b/3.png").Listing = (path, entries) =>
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
        Assert.Equal(during is null ? [] : ["0.png"], scan.Sources.Select(s => s.RelativePath));
        Assert.Equal(during is null ? [] : ["assets/: error BEC1015: 'c:' can't be part of a path: rename it"], rig.Lines);
    }

    private static Result<IReadOnlyList<VfsEntry>> List(IReadOnlyList<VfsEntry> entries) => new(entries);
}
