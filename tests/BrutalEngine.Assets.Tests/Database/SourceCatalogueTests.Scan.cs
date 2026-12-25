using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <content>
/// Which files at <c>res://</c> are sidecars, and what the log says of the others. The cook tool's <c>SourceScanTests</c> has
/// the same rules.
/// </content>
public sealed partial class SourceCatalogueTests
{
    private const string Temporary = ".0123456789abcdef.betmp";
    private const string Characters = "the characters : * ? \" < > | are not allowed in a segment";
    private const string LeftOut = "an entry is left out, because its name can't be part of a path: rename it.";

    // With ".meta" behind it, this is one byte too long for a name.
    private static readonly string _long = new string('n', 247) + ".png";

    // The files beside good.png; the entries that the list of the folder ui has besides them, a folder's with a slash behind it;
    // and the log lines, without those of level Information, whose paths come last.
    public static TheoryData<string, string, string[], string> OddRows() => new()
    {
        { "a.png.meta", "", ["res://a.png.meta: there is no file 'a.png' beside it, so this sidecar isn't read: move it to its file, or delete it"], "" },
        { "A.png a.png.meta", "", ["res://a.png.meta: there is no file 'a.png' beside it, so this sidecar isn't read: move it to its file, or delete it"], "A.png" },
        { "a.png/b.txt a.png.meta", "", ["res://a.png.meta: there is no file 'a.png' beside it, so this sidecar isn't read: move it to its file, or delete it"], "a.png/b.txt" },
        { $"{Temporary} {Temporary}.meta", "", [$"res://{Temporary}.meta: there is no file '{Temporary}' beside it, so this sidecar isn't read: move it to its file, or delete it"], "" },
        { "a.png a.png.Meta", "", ["res://a.png.Meta: a sidecar's name ends in .meta in lower case, so this one isn't read: rename it"], "a.png" },
        { "good.png.meta.meta", "", ["res://good.png.meta.meta: 'good.png.meta' is a sidecar itself and can't have one, so this one isn't read: delete it"], "" },
        { "a.META a.META.meta", "", ["res://a.META: a sidecar's name ends in .meta in lower case, so this one isn't read: rename it", "res://a.META.meta: 'a.META' is a sidecar itself and can't have one, so this one isn't read: delete it"], "" },
        { ".meta.meta", "", ["res://.meta.meta: '.meta' is a sidecar itself and can't have one, so this one isn't read: delete it"], "" },
        { $".meta b/.META {Temporary}", "", [], "" },
        { ".0123456789abcde.betmp .0123456789abcdeF.betmp .0123456789abcdef.betmP _0123456789abcdef.betmp", "", [], ".0123456789abcde.betmp .0123456789abcdeF.betmp .0123456789abcdef.betmP _0123456789abcdef.betmp" },
        { "a.png a.png.meta/b.txt", "", [], "a.png a.png.meta/b.txt" },
        { "", "a:b/", [$"res://ui: {LeftOut} 'res://ui/a:b' is not a valid VFS path: {Characters}. (Parameter 'path')"], "" },
        { "", "a:b.meta", [$"res://ui: {LeftOut} 'res://ui/a:b.meta' is not a valid VFS path: {Characters}. (Parameter 'path')"], "" },
        { "", "a:b a:b.meta", [$"res://ui: {LeftOut} 'res://ui/a:b' is not a valid VFS path: {Characters}. (Parameter 'path')", $"res://ui: {LeftOut} 'res://ui/a:b.meta' is not a valid VFS path: {Characters}. (Parameter 'path')"], "" },
        { "", "a:b a:b.META", [$"res://ui: {LeftOut} 'res://ui/a:b.META' is not a valid VFS path: {Characters}. (Parameter 'path')"], "" },
        { "", "a:b.META", [$"res://ui: {LeftOut} 'res://ui/a:b.META' is not a valid VFS path: {Characters}. (Parameter 'path')"], "" },
        { "", "a. a..meta", [$"res://ui: {LeftOut} 'res://ui/a.' is not a valid VFS path: a segment may not end in '.' or a space. (Parameter 'path')"], "" },
        { "", "a\n.meta", [$"res://ui: {LeftOut} 'res://ui/a\\u000A.meta' is not a valid VFS path: control characters (U+0000 to U+001F and U+007F) are not allowed. (Parameter 'path')"], "" },
        { "", $"{_long} {_long}.meta", [$"res://ui: {LeftOut} 'res://ui/{_long[..247]}...' is not a valid VFS path: a segment may be at most 255 bytes in UTF-8. (Parameter 'path')"], "" },
        { "", "a/b.meta", [$"res://ui: {LeftOut} The file system lists 'a/b.meta' as one name."], "" },
        { "", "./", [$"res://ui: {LeftOut} The file system lists '.' as one name."], "" },
        { "", "a:b nul.txt a.", [], "" },
    };

    [Theory]
    [MemberData(nameof(OddRows))]
    public void OddNamesAndFolders(string files, string inFolder, string[] errors, string withoutSidecar)
    {
        _rig.AddSource("good.png", (Id(1), "BLOB")).AddSource("ui/good.png", (Id(2), "BLOB")).AddSource("z/good.png", (Id(3), "BLOB"))
            .Add(files.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        VfsEntry[] odd = [.. inFolder.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name =>
            name.EndsWith('/') ? new VfsEntry(name[..^1], VfsEntryKind.Directory, 0) : new VfsEntry(name, VfsEntryKind.File, 1))];
        _rig.Folder.Listing = path => path == "ui" ? new([.. odd, .. _rig.Folder.Memory.List(path).Value]) : null;

        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;

        string[] without = withoutSidecar.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string summary = $"Information Assets: Files under res:// without a .meta sidecar, which aren't assets: {without.Length}: {string.Join(", ", without.Select(path => $"res://{path}"))}";
        Assert.Equal([.. errors.Select(line => $"Error Assets: {line}"), .. without.Length == 0 ? [] : (string[])[summary]], _rig.Sink.Entries);
        Assert.Equal(["good.png.meta", "ui/good.png.meta", "z/good.png.meta"], _rig.Importer.Read);
        Assert.True(database.Contains(Id(1)) && database.Contains(Id(2)) && database.Contains(Id(3)));
    }

    [Theory]
    [InlineData(ErrorKind.Io)]
    [InlineData(ErrorKind.NotFound)]
    public void FolderThatCantBeListed_IsLeftOut(ErrorKind kind)
    {
        _rig.AddSource("a.png", (Id(1), "BLOB")).AddSource("ui/b.png", (Id(2), "BLOB")).AddSource("z/c.png", (Id(3), "BLOB"));
        _rig.Folder.Listing = path => path == "ui" ? new EngineError(kind, "no access") : null;

        using AssetDatabase database = AssetDatabase.Create(_rig.Options).Value;

        Assert.Equal(["Error Assets: res://ui: the folder can't be listed, so nothing in it is an asset: no access"], _rig.Sink.Entries);
        Assert.Equal((true, false, true), (database.Contains(Id(1)), database.Contains(Id(2)), database.Contains(Id(3))));
    }

    // '-' comes before '.' and '/', so a-b.png before a/x.png, and a.png-b.png.meta before a.png.meta. The lists come in reverse.
    [Fact]
    public void Log_HasTheOrderOfThePaths()
    {
        _rig.AddSource("a.png-b.png", (Id(1), "BLOB")).AddSource("a.png", (Id(2), "BLOB"), (Id(1), "BLOB")).AddSource("z.png", (Id(2), "BLOB"))
            .AddSource("y.png").Add("a/x.meta", "a-b.meta", "b.txt", "a/0.txt", "a0.txt", "c/d/e.meta");
        _rig.Importer.Sidecars["y.png.meta"] = () => new EngineError(ErrorKind.InvalidData, "bad");
        _rig.Folder.Listing = path => path == "c/d" ? new EngineError(ErrorKind.Io, "gone")
            : new Result<IReadOnlyList<VfsEntry>>([new VfsEntry("n:", VfsEntryKind.Directory, 0), .. _rig.Folder.Memory.List(path).Value.Reverse()]);

        AssetDatabase.Create(_rig.Options).Value.Dispose();

        Assert.Equal(
            [
                "Error Assets: res://a-b.meta",
                "Error Assets: res://a",
                "Error Assets: res://a/x.meta",
                "Error Assets: res://c/d",
                "Error Assets: res://c",
                "Error Assets: res://",
                "Error Assets: res://y.png.meta",
                $"Error Assets: Asset {Id(1)} can't be loaded, because it is declared 2 times",
                $"Error Assets: Asset {Id(2)} can't be loaded, because it is declared 2 times",
                "Information Assets: Files under res:// without a .meta sidecar, which aren't assets",
            ],
            _rig.Sink.Entries.Select(line => line[..line.IndexOf(": ", line.IndexOf("Assets: ", StringComparison.Ordinal) + 8, StringComparison.Ordinal)]));
        Assert.EndsWith(": in res://a.png-b.png.meta, res://a.png.meta", _rig.Sink.Entries[7], StringComparison.Ordinal);
        Assert.EndsWith(": 3: res://a/0.txt, res://a0.txt, res://b.txt", _rig.Sink.Entries[9], StringComparison.Ordinal);
        Assert.Equal(["a.png-b.png.meta", "a.png.meta", "y.png.meta", "z.png.meta"], _rig.Importer.Read);
    }

    [Theory]
    [InlineData(1, "1: res://f0.txt")]
    [InlineData(8, "8: res://f0.txt, res://f1.txt, res://f2.txt, res://f3.txt, res://f4.txt, res://f5.txt, res://f6.txt, res://f7.txt")]
    [InlineData(10, "10: res://f0.txt, res://f1.txt, res://f2.txt, res://f3.txt, res://f4.txt, res://f5.txt, res://f6.txt, res://f7.txt and 2 more")]
    public void FilesWithoutSidecar_AreSummarised(int count, string files)
    {
        _rig.Add([.. Enumerable.Range(0, count).Select(i => $"f{i}.txt")]).AddSource("a.png", (Id(1), "BLOB")).AddSource("part.png");

        AssetDatabase.Create(_rig.Options).Value.Dispose();

        Assert.Equal([$"Information Assets: Files under res:// without a .meta sidecar, which aren't assets: {files}"], _rig.Sink.Entries);
    }

    // The limit has res:// in it. The last folder would be the one too many.
    [Theory]
    [InlineData(99_999, "")]
    [InlineData(100_000, "res://099999")]
    public void ManyFolders(int count, string stoppedAt)
    {
        _rig.AddSource("a.png", (Id(1), "BLOB"));
        VfsEntry[] folders = [.. Enumerable.Range(0, count).Select(i => new VfsEntry($"{i:000000}", VfsEntryKind.Directory, 0))];
        _rig.Folder.Listing = path => new(path.Length == 0 ? [.. folders, .. _rig.Folder.Memory.List("").Value] : []);

        AssertCreates(stoppedAt);
    }

    // What a link to a folder above it looks like: the same list again. With one link the paths get too long in the end, and with
    // two there are more folders than anybody can wait for.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndlessFolders_FailCreate(bool hasTwoLinks)
    {
        _rig.AddSource("a.png", (Id(1), "BLOB"));
        VfsEntry[] links = [new("link", VfsEntryKind.Directory, 0), .. hasTwoLinks ? (VfsEntry[])[new("too", VfsEntryKind.Directory, 0)] : []];
        VfsEntry[] files = hasTwoLinks ? [new("no sidecar.txt", VfsEntryKind.File, 1)] : [];
        _rig.Folder.Listing = _ => new([.. links, .. files]);

        AssertCreates(hasTwoLinks ? "res://link/link/link/link/" : "", hasTwoLinks ? [] : ["is not a valid VFS path: the path may be at most 1,024 bytes in UTF-8. (Parameter 'path')"]);
    }

    private void AssertCreates(string stoppedAt, params string[] errors)
    {
        Result<AssetDatabase> created = AssetDatabase.Create(_rig.Options);

        if (stoppedAt.Length == 0)
        {
            created.Value.Dispose();
            Assert.Equal(errors.Length, _rig.Sink.Entries.Count);
            Assert.All(errors.Zip(_rig.Sink.Entries), pair => Assert.EndsWith(pair.First, pair.Second, StringComparison.Ordinal));
            return;
        }

        Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
        Assert.StartsWith("res:// has more than 100000 folders, as when two links lead to a folder above them: the scan stopped at ", created.Error.Message, StringComparison.Ordinal);
        Assert.Contains(stoppedAt, created.Error.Message, StringComparison.Ordinal);
        Assert.Empty(_rig.Sink.Entries);
        Assert.Empty(_rig.Importer.Read);
    }
}
