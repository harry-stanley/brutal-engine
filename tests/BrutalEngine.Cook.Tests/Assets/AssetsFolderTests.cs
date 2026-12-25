using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Cook.Tests.Archive;
using BrutalEngine.Cook.Tests.Shaders;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="AssetsFolder"/>, and scans of real folders.</summary>
public sealed class AssetsFolderTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public AssetsFolderTests()
    {
        Write("assets/hero.png");
        Write("assets/ui/button.png");
        Write("elsewhere/far.png");
    }

    public void Dispose() => _temp.Dispose();

    /// <summary>The folder's path below the scratch folder, and what the refusal says about it, or null when it is mounted.</summary>
    [Theory]
    [InlineData("assets", false, null)]
    [InlineData("assets/", false, null)]
    [InlineData("assets", true, null)]
    [InlineData("missing", false, "the folder '*' wasn't found")]
    [InlineData("missing/", true, "the folder '*' wasn't found")]
    [InlineData("assets/hero.png/below", false, "the folder '*' wasn't found")]
    [InlineData("assets/hero.png", false, "'*' is a file, not a folder")]
    [InlineData("assets/hero.png/", true, "'*' is a file, not a folder")]
    public void Mount(string directory, bool isRelative, string? refusal)
    {
        string given = _temp.Combine(directory);
        given = isRelative ? Path.GetRelativePath(Directory.GetCurrentDirectory(), given) : given;

        Result<VirtualFileSystem> mounted = AssetsFolder.Mount(given, verifyCase: false);

        if (refusal is null)
        {
            Assert.Equal([1], mounted.Value.ReadAllBytes(VfsPath.Parse("res://ui/button.png")).Value);
        }
        else
        {
            Assert.Equal(new EngineError(ErrorKind.NotFound, refusal.Replace("*", given, StringComparison.Ordinal)), mounted.Error);
        }
    }

    /// <summary>The refusals of <see cref="AssetsFolder.Mount"/>, and a folder that sidecars can be written into.</summary>
    [Fact]
    public void OpenForWriting()
    {
        foreach (string directory in (string[])["missing", "assets/hero.png"])
        {
            EngineError refusal = AssetsFolder.Mount(_temp.Combine(directory), verifyCase: false).Error;
            Assert.Equal(refusal, AssetsFolder.OpenForWriting(_temp.Combine(directory)).Error);
        }

        MetaRig rig = new(AssetsFolder.OpenForWriting(_temp.Combine("assets")).Value);

        Assert.Equal(["hero.png", "ui/button.png"], rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken).Select(s => s.Path.RelativePath));
        Assert.Equal(["hero.png", "hero.png.meta", "ui", "ui/button.png", "ui/button.png.meta"], Entries());
        Assert.Equal(CookFindings.None, rig.Writer.Findings);
    }

    /// <summary>A sidecar that is a link to a file, whose import changes it, and a link to nothing that appears in a new sidecar's place.</summary>
    [Fact]
    public void SidecarsThatAreLinks_AreNotReplaced()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links on Windows needs Developer Mode or elevation.");
        string shared = _temp.Combine("elsewhere/hero.png.meta");
        string text = MetaRig.Sidecar("image", "{ }", ("", AssetId.NewId()));
        File.WriteAllText(shared, text);
        File.WriteAllText(_temp.Combine("assets/hero.png"), "");
        File.CreateSymbolicLink(_temp.Combine("assets/hero.png.meta"), shared);
        MetaRig rig = new(AssetsFolder.OpenForWriting(_temp.Combine("assets")).Value);
        SourceScan scan = rig.Scan();
        File.CreateSymbolicLink(_temp.Combine("assets/ui/button.png.meta"), "nothing");

        SourceEntry hero = Assert.Single(rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken));
        SourceImportResult result = rig.Import(hero);
        Assert.True(result.MetaChanged);
        rig.Writer.WriteChanged(hero, result);

        Assert.Equal(["ui/button", "hero"], rig.Lines.Select(l => l["assets/".Length..l.IndexOf(".png.meta: error BEC1016: it can't be written: it is a link, and writing would replace it", StringComparison.Ordinal)]));
        Assert.Equal(CookFindings.OutputFailed, rig.Writer.Findings);
        Assert.Equal(shared, new FileInfo(_temp.Combine("assets/hero.png.meta")).LinkTarget);
        Assert.Equal("nothing", new FileInfo(_temp.Combine("assets/ui/button.png.meta")).LinkTarget);
        Assert.Equal(text, File.ReadAllText(shared));
        Assert.Equal(["hero.png", "hero.png.meta", "ui", "ui/button.png", "ui/button.png.meta"], Entries());
    }

    /// <summary>A folder that can be listed and not written: the others get their sidecars, and nothing half-done is left.</summary>
    [Fact]
    public void ReadOnlyFolder_IsReported()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no permissions of this kind.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Running as root, which ignores POSIX permissions.");
        MetaRig rig = new(AssetsFolder.OpenForWriting(_temp.Combine("assets")).Value);
        ArchiveScratch.SetMode(_temp.Combine("assets/ui"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Assert.Equal(["hero.png"], rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken).Select(s => s.Path.RelativePath));
        }
        finally
        {
            ArchiveScratch.SetMode(_temp.Combine("assets/ui"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.StartsWith("assets/ui/button.png.meta: error BEC1016: it can't be written: 'ui/button.png.meta': ", rig.Lines[1], StringComparison.Ordinal);
        Assert.Equal(CookFindings.OutputFailed, rig.Writer.Findings);
        Assert.Equal(["hero.png", "hero.png.meta", "ui", "ui/button.png"], Entries());
    }

    /// <summary>A link that leads nowhere, to itself and to a file. On Linux the first two exist as files too.</summary>
    [Theory]
    [InlineData("nowhere")]
    [InlineData("link")]
    [InlineData("assets/hero.png")]
    public void Mount_LinkToNoFolder_IsNotFound(string target)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links on Windows needs Developer Mode or elevation.");
        string link = _temp.Combine("link");
        File.CreateSymbolicLink(link, target);

        Assert.Equal(new EngineError(ErrorKind.NotFound, $"the folder '{link}' wasn't found"), AssetsFolder.Mount(link, verifyCase: false).Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mounted_IsReadOnlyAndChecksLetterCaseWhenAsked(bool verifyCase)
    {
        VirtualFileSystem files = AssetsFolder.Mount(_temp.Combine("assets"), verifyCase).Value;
        var hero = VfsPath.Parse("res://hero.png");

        Assert.Equal(VfsEntryKind.File, files.GetEntryKind(hero).Value);
        using (Stream stream = files.OpenRead(hero).Value)
        {
            Assert.Equal(1, stream.ReadByte());
        }

        Assert.Equal(
            [new VfsEntry("button.png", VfsEntryKind.File, 1)],
            files.List(VfsPath.Parse("res://ui")).Value);
        EngineError[] refused = [files.WriteAllBytes(hero, [2]).Error, files.Delete(hero).Error, files.CreateDirectory(VfsPath.Parse("res://hero.png/new")).Error];
        Assert.All(refused, e => Assert.Equal(ErrorKind.Unsupported, e.Kind));
        Assert.All(refused, e => Assert.Contains("'hero.png", e.Message, StringComparison.Ordinal));
        Assert.Contains("'hero.png/new'", refused[2].Message, StringComparison.Ordinal);
        if (verifyCase || !OperatingSystem.IsWindows())
        {
            EngineError wrongCase = files.ReadAllBytes(VfsPath.Parse("res://Hero.png")).Error;
            Assert.Equal(verifyCase, wrongCase.Message.Contains("letter case", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A link back to the folder above, one to a folder elsewhere, one to another link and one to a file, in an assets folder
    /// that is a link. With a second link back, a walk that follows them wouldn't end, and this row would hang.
    /// </summary>
    [Fact]
    public void LinksToFolders_AreNotFollowed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links on Windows needs Developer Mode or elevation.");
        Directory.CreateSymbolicLink(_temp.Combine("assets/ui/back"), "..");
        Directory.CreateSymbolicLink(_temp.Combine("assets/far"), _temp.Combine("elsewhere"));
        Directory.CreateSymbolicLink(_temp.Combine("assets/chain"), "far");
        File.CreateSymbolicLink(_temp.Combine("assets/linked.png"), _temp.Combine("elsewhere/far.png"));
        Directory.CreateSymbolicLink(_temp.Combine("root"), "assets");
        ScanRig rig = new();

        SourceScan scan = Scan("root", rig);

        Assert.Equal(["hero.png", "linked.png", "ui/button.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Equal(CookFindings.AssetErrors, scan.Findings);
        Assert.Equal(
            [
                "assets/chain: error BEC1015: it is a link to a folder, and those aren't followed",
                "assets/far: error BEC1015: it is a link to a folder, and those aren't followed",
                "assets/ui/back: error BEC1015: it is a link to a folder, and those aren't followed",
            ],
            rig.Lines);
    }

    /// <summary>
    /// Links to nothing, to another such link, to itself and into a folder without access. Editors lock a file with the first
    /// kind. The last three links lead to files: one that is empty, one that can't be read, and one with bytes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinksThatLeadNowhere(bool locked)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links on Windows needs Developer Mode or elevation.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Running as root, which ignores POSIX permissions.");
        Write("assets/unclaimed.txt.meta");
        Write("assets/z/lost.png.meta");
        Write("elsewhere/secret.png");
        File.WriteAllBytes(_temp.Combine("empty.png"), []);
        Write("denied.png");
        foreach ((string link, string target) in ((string, string)[])[
            (".#hero.png", "someone@machine.123"), (".#notes.txt", "someone@machine.123"), ("chain.png", ".#hero.png"), ("far.png", _temp.Combine("elsewhere/secret.png")),
            ("loop.png", "loop.png"), ("unclaimed.txt", "nothing"), ("z/lost.png", "nothing"),
            ("ok1.shd", _temp.Combine("empty.png")), ("ok2.shd", _temp.Combine("denied.png")), ("ok3.shd", _temp.Combine("assets/hero.png"))])
        {
            File.CreateSymbolicLink(_temp.Combine($"assets/{link}"), target);
        }

        ScanRig rig = new();
        ArchiveScratch.SetMode(_temp.Combine("denied.png"), UnixFileMode.None);
        ArchiveScratch.SetMode(_temp.Combine("elsewhere"), UnixFileMode.None);
        SourceScan scan;
        VfsEntryKind[] kinds;
        try
        {
            scan = Scan("assets", rig, locked);
            VirtualFileSystem files = AssetsFolder.Mount(_temp.Combine("assets"), verifyCase: true).Value;
            kinds = [.. ((string[])[".#hero.png", "far.png", "loop.png", "ok1.shd", "ok2.shd", "hero.png", "ui", "none"]).Select(p => files.GetEntryKind(VfsPath.Parse($"res://{p}")).Value)];
        }
        finally
        {
            ArchiveScratch.SetMode(_temp.Combine("elsewhere"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        string[] nowhere = ["assets/.#hero.png", "assets/chain.png", "assets/far.png", "assets/loop.png", "assets/unclaimed.txt", "assets/z/lost.png"];
        Assert.Equal(nowhere.Select(link => $"{link}: error BEC1015: it can't be found: it was deleted, or is a link whose target is missing or can't be reached"), rig.Lines.Where(l => l.Contains("BEC1015", StringComparison.Ordinal)));
        Assert.Equal(["assets/ok1.shd", "assets/ok2.shd", "assets/ok3.shd"], rig.Lines.Where(l => l.Contains("BEC1014", StringComparison.Ordinal)).Select(l => l[..14]));
        Assert.Equal(locked ? 11 : 9, rig.Lines.Length);
        Assert.Equal(locked ? [] : ["hero.png", "ui/button.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Empty(scan.Orphans);
        Assert.Equal(CookExitCode.AssetErrors, scan.Findings.ToExitCode());
        Assert.Equal([VfsEntryKind.None, VfsEntryKind.None, VfsEntryKind.None, VfsEntryKind.File, VfsEntryKind.File, VfsEntryKind.File, VfsEntryKind.Directory, VfsEntryKind.None], kinds);
    }

    [Theory]
    [InlineData("assets/ui", "assets/ui", 7)]
    [InlineData("assets", "assets/", 3)]
    public void FolderWithoutAccess(string folder, string printed, int exitCode)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Denies listing with POSIX permissions.");
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Running as root, which ignores POSIX permissions, so listing can't be denied.");
        string denied = _temp.Combine(folder);
        ScanRig rig = new();
        SourceScan scan;
        ArchiveScratch.SetMode(denied, UnixFileMode.UserExecute);
        try
        {
            scan = Scan("assets", rig);
        }
        finally
        {
            ArchiveScratch.SetMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.StartsWith($"{printed}: error BEC1015: the folder can't be listed: ", Assert.Single(rig.Lines), StringComparison.Ordinal);
        Assert.Equal((CookExitCode)exitCode, scan.Findings.ToExitCode());
    }

    /// <summary>Over a source with a sidecar, one without, an orphan, a file nobody claims and a temporary one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scan_WritesNothing(bool locked)
    {
        foreach (string path in (string[])["assets/hero.png.meta", "assets/old.png.meta", "assets/notes.txt", "assets/.0123456789abcdef.betmp"])
        {
            Write(path);
        }

        File.WriteAllText(_temp.Combine("assets/hero.png.meta"), ScanRig.Sidecar("image", 1));
        Dictionary<string, string> before = Snapshot();

        SourceScan scan = Scan("assets", new ScanRig(), locked);

        Assert.Equal(locked ? ["hero.png"] : ["hero.png", "ui/button.png"], scan.Sources.Select(s => s.Path.RelativePath));
        Assert.Equal(["old.png.meta"], scan.Orphans.Select(o => o.RelativePath));
        Assert.Equal(before, Snapshot());
    }

    /// <summary>The names in the folder, temporary files included.</summary>
    private string[] Entries() =>
        [.. Directory.EnumerateFileSystemEntries(_temp.Combine("assets"), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Select(e => Path.GetRelativePath(_temp.Combine("assets"), e).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private SourceScan Scan(string folder, ScanRig rig, bool locked = false) =>
        rig.Run(locked, AssetsFolder.Mount(_temp.Combine(folder), verifyCase: false).Value);

    /// <summary>Creates a file with one byte, and its folders.</summary>
    private void Write(string path)
    {
        string full = _temp.Combine(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, [1]);
    }

    /// <summary>Every file and folder below the scratch folder, with a file's bytes.</summary>
    private Dictionary<string, string> Snapshot() =>
        new DirectoryInfo(_temp.Combine(".")).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = true })
            .ToDictionary(info => info.FullName, info => info is FileInfo ? Convert.ToHexString(File.ReadAllBytes(info.FullName)) : "folder");
}
