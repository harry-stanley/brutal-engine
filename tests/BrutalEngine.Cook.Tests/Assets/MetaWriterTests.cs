using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="MetaWriter"/> over a folder in memory.</summary>
public sealed class MetaWriterTests
{
    private const string Appeared = "error BEC1016: it has appeared while cooking: cook again";
    private const string Gone = "error BEC1015: it can't be found: it was deleted, or is a link whose target is missing or can't be reached";

    /// <summary>The sources by name and their importers. '-' comes before '.', so the lines have another order than the sources, and capitals come first.</summary>
    [Theory]
    [InlineData("hero.png", "image")]
    [InlineData("B.png a.png a.png-b.png ui/x.shot.png ui/x.snd", "image image image image sound")]
    public void Creates_WhatIsMissing(string paths, string importers)
    {
        MetaRig rig = new(isJson: true);
        string[] sources = paths.Split(' ');
        string sidecar = MetaRig.Sidecar("image", "{}", ("", AssetId.NewId()));
        rig.Folder.Add([.. sources.Reverse(), "notes.txt", $"b.png.meta:{sidecar}", "b.png"]);

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken);

        Assert.Equal(CookFindings.None, rig.Writer.Findings);
        Assert.Equal(sources.Append("b.png").Order(StringComparer.Ordinal), ready.Select(s => s.Path.RelativePath));
        SourceEntry[] created = [.. ready.Where(s => s.Path.RelativePath != "b.png")];
        Assert.Equal(created.Length, created.Select(s => s.Meta!.Assets[0].Id).Distinct().Count());
        Assert.Equal(importers.Split(' '), created.Select(s => s.Meta!.Importer));
        Assert.Equal(
            created.OrderBy(s => s.MetaPath.RelativePath, StringComparer.Ordinal).Select(s =>
                $$"""{"severity":"info","code":"BEC1012","file":"{{s.MetaPath.RelativePath}}","asset":"{{s.Meta!.Assets[0].Id}}","message":"created, for the importer '{{s.Meta.Importer}}'"}"""),
            rig.Lines);
        Assert.All(created, s => Assert.Equal(MetaRig.Sidecar(s.Meta!.Importer, "{}", ("", s.Meta.Assets[0].Id)), rig.Folder.Text(s.MetaPath.RelativePath)));

        // The next run finds what this one says, and writes nothing.
        (string, string)[] before = rig.Folder.Snapshot();
        SourceScan second = rig.Scan();
        Assert.True(second.IsComplete);
        Assert.Equal(ready.Select(Describe), second.Sources.Select(Describe));
        Assert.Equal(second.Sources, rig.Writer.CreateMissing(second, TestContext.Current.CancellationToken));
        Assert.Equal(before, rig.Folder.Snapshot());
        Assert.Equal(sources.Length, rig.Folder.Written.Count);
        Assert.Equal(sources.Length, rig.Lines.Length);

        static string Describe(SourceEntry s) =>
            $"{s.Path} {s.MetaPath} {s.State} {s.Importer.GetHashCode()} {Encoding.UTF8.GetString(s.MetaBytes!)} {Encoding.UTF8.GetString(s.Meta!.ToJson())}";
    }

    /// <summary>The first source of all asks for the id of the last. Its own sidecar stays although it can't be imported.</summary>
    [Fact]
    public void Created_BeforeTheFirstImport()
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png:@z.png", "b.png:fail", "z.png");

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken);
        SourceImportResult first = rig.Import(ready[0]);
        SourceImportResult failed = rig.Import(ready[1]);

        Assert.Null(first.Error);
        Assert.Equal([ready[2].Meta!.Assets[0].Id], first.Outputs[0].Dependencies);
        Assert.NotNull(failed.Error);
        Assert.Equal(ready[1].MetaBytes, Encoding.UTF8.GetBytes(rig.Folder.Text("b.png.meta")));
    }

    /// <summary>The other files, and what the two new sources get to hear.</summary>
    [Theory]
    [InlineData("old.png.meta", ": 'old.png.meta' may be its own", "")]
    [InlineData("old.shot.png.meta old.snd.meta", ": 'old.shot.png.meta' may be its own", ": 'old.snd.meta' may be its own")]
    [InlineData("hero.png.META old.png.meta.meta old.txt.meta", ": 'hero.png.META' may be its own", "")]
    [InlineData("old.txt.meta", "", "")]
    [InlineData("1.png.meta 2.png.meta 3.png.meta 4.png.meta 5.png.meta 6.png.meta 7.png.meta 8.png.meta", ": '1.png.meta', '2.png.meta', '3.png.meta', '4.png.meta', '5.png.meta', '6.png.meta', '7.png.meta', '8.png.meta' may be its own", "")]
    [InlineData("1.png.meta 2.png.meta 3.png.meta 4.png.meta 5.png.meta 6.png.meta 7.png.meta 8.png.meta 9.png.meta", ": '1.png.meta', '2.png.meta', '3.png.meta', '4.png.meta', '5.png.meta', '6.png.meta', '7.png.meta', '8.png.meta' and 1 more may be its own", "")]
    public void Orphans_StopCreation(string orphans, string ofImage, string ofSound)
    {
        MetaRig rig = new();
        rig.Folder.Add([.. orphans.Split(' '), "hero.png", "hit.snd", "ready.png", $"ready.png.meta:{MetaRig.Sidecar("image", "{}", ("", AssetId.NewId()))}"]);
        (string, string)[] before = rig.Folder.Snapshot();

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken);

        const string Refused = "error BEC1001: it has no .meta sidecar, and none is created while a sidecar has no file";
        Assert.Equal([$"assets/hero.png: {Refused}{ofImage}", $"assets/hit.snd: {Refused}{ofSound}"], rig.Lines[^2..]);
        Assert.Equal(CookExitCode.AssetErrors, rig.Writer.Findings.ToExitCode());
        Assert.Equal(["ready.png"], ready.Select(s => s.Path.RelativePath));
        Assert.Equal(before, rig.Folder.Snapshot());
        Assert.Empty(rig.Folder.Written);
    }

    /// <summary>What the list of <c>ui</c> has besides its files, or why it fails. No row has an orphan that can be seen.</summary>
    [Theory]
    [InlineData("old:1.png.meta", false, true)]
    [InlineData("old:1.png.META", false, true)]
    [InlineData("old:1", true, true)]
    [InlineData("fails", false, true)]
    [InlineData("cancels", false, true)]
    [InlineData("old:1.png", false, false)]
    [InlineData("nothing", true, false)]
    public void IncompleteScan_StopsCreation(string what, bool isFolder, bool stops)
    {
        using CancellationTokenSource cancellation = new();
        MetaRig rig = new();
        rig.Folder.Add("hero.png", "ui/x.txt");
        rig.Folder.Extra = path => path == "ui" && what.StartsWith("old", StringComparison.Ordinal) ? [new VfsEntry(what, isFolder ? VfsEntryKind.Directory : VfsEntryKind.File, 0)] : [];
        rig.Folder.Before = (call, path) =>
        {
            if (path == "ui" && what == "cancels")
            {
                cancellation.Cancel();
            }

            return path == "ui" && what == "fails" ? new EngineError(ErrorKind.Io, "broken") : null;
        };
        SourceScan scan = rig.ScanUntil(cancellation.Token);
        Assert.Equal(!stops, scan.IsComplete);

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken);

        string expected = stops ? "error BEC1001: it has no .meta sidecar, and none is created while a part of the folder can't be looked at" : "info BEC1012: created, for the importer 'image'";
        Assert.Equal([$"assets/hero.png{(stops ? "" : ".meta")}: {expected}"], rig.Lines[^1..]);
        Assert.Equal(stops ? CookFindings.AssetErrors : CookFindings.None, rig.Writer.Findings);
        Assert.Equal(stops ? 0 : 1, ready.Count);
        Assert.Equal(stops ? 0 : 1, rig.Folder.Written.Count);
    }

    /// <summary>The number of sidecars that are written before the cancellation, which comes during the last of them.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void Cancelled(int written)
    {
        using CancellationTokenSource cancellation = new();
        MetaRig rig = new();
        rig.Folder.Add("a.png", "b.png", "c.png", "d.png");
        SourceScan scan = rig.Scan();
        rig.Folder.Before = (call, _) =>
        {
            if (call == "write" && rig.Folder.Written.Count == written)
            {
                cancellation.Cancel();
            }

            return null;
        };
        if (written == 0)
        {
            cancellation.Cancel();
        }

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(scan, cancellation.Token);

        string[] done = ["a.png", "b.png", "c.png", "d.png"];
        done = done[..written];
        Assert.Equal(CookFindings.Cancelled, rig.Writer.Findings);
        Assert.Equal(done, ready.Select(s => s.Path.RelativePath));
        Assert.Equal(done.Select(d => d + ".meta"), rig.Folder.Written);
        Assert.Equal(done.Select(d => $"assets/{d}.meta: info BEC1012: created, for the importer 'image'"), rig.Lines);
    }

    /// <summary>
    /// What happens to <c>ui/b.png</c> at a call: files that appear or go, or an error. The others get their sidecars, and
    /// nothing brings a folder back that has gone.
    /// </summary>
    [Theory]
    [InlineData("look ui/b.png", "-ui/b.png", "ui/b.png: " + Gone, 7)]
    [InlineData("look ui/b.png", "-ui/b.png -ui", "ui/b.png: " + Gone, 7)]
    [InlineData("look ui/b.png", "-ui/b.png +ui/b.png/x", "ui/b.png: " + Gone, 7)]
    [InlineData("look ui/b.png", "+ui/b.png.meta", "ui/b.png.meta: " + Appeared, 4)]
    [InlineData("look ui/b.png", "+ui/b.png.meta/x", "ui/b.png.meta: " + Appeared, 4)]
    [InlineData("look ui/b.png", "!", "ui/b.png.meta: error BEC1016: it can't be written: no access", 4)]
    [InlineData("look ui/b.png.meta", "!", "ui/b.png.meta: error BEC1016: it can't be written: no access", 4)]
    [InlineData("write ui/b.png.meta", "!", "ui/b.png.meta: error BEC1016: it can't be written: no access", 4)]
    public void FailedWrites(string at, string change, string line, int exitCode)
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png", "ui/b.png", "z.png");
        SourceScan scan = rig.Scan();
        (string, string)[] after = [];
        rig.Folder.Before = (call, path) =>
        {
            EngineError? error = $"{call} {path}" == at ? Change(rig.Folder, change) : null;
            after = $"{call} {path}" == at ? rig.Folder.Snapshot() : after;
            return error;
        };

        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken);

        Assert.Equal(["assets/a.png.meta: info BEC1012: created, for the importer 'image'", $"assets/{line}", "assets/z.png.meta: info BEC1012: created, for the importer 'image'"], rig.Lines);
        Assert.Equal((CookExitCode)exitCode, rig.Writer.Findings.ToExitCode());
        Assert.Equal(["a.png", "z.png"], ready.Select(s => s.Path.RelativePath));
        Assert.Equal(after, rig.Folder.Snapshot().Where(f => f.Path != "z.png.meta"));
    }

    /// <summary>By the path that each line shows: the source's for one that has gone, and the sidecar's for the others.</summary>
    [Fact]
    public void Lines_AreInTheOrderOfTheirPaths()
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png", "a.png-b.png", "a.png-c.png");
        SourceScan scan = rig.Scan();
        rig.Folder.Before = (call, path) => call == "look" && path == "a.png-c.png" ? Change(rig.Folder, "-a.png-c.png") : null;

        _ = rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken);

        Assert.Equal(["assets/a.png-b.png.meta", "assets/a.png-c.png", "assets/a.png.meta"], rig.Lines.Select(l => l[..l.IndexOf(':', StringComparison.Ordinal)]));
    }

    /// <summary>A scan that wasn't locked leaves it to the writer to say so.</summary>
    [Fact]
    public void Locked_CreatesNothingAfterAnotherScan()
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png");
        PrinterRig output = new(isJson: false);
        MetaWriter writer = new(rig.Folder, rig.Registry, true, output.Printer);

        Assert.Empty(writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken));

        Assert.Equal(["assets/a.png: error BEC1001: it has no .meta sidecar, and --locked creates none"], output.Lines);
        Assert.Equal(CookFindings.LockedFindings, writer.Findings);
        Assert.Empty(rig.Folder.Written);
    }

    /// <summary>Takes away (<c>-</c>) and adds (<c>+</c>) entries, or fails (<c>!</c>).</summary>
    private static EngineError? Change(MetaFolder folder, string change)
    {
        foreach (string step in change.Split(' '))
        {
            if (step[0] == '!')
            {
                return new EngineError(ErrorKind.Unavailable, "no access");
            }

            if (step[0] == '-')
            {
                folder.Files.Delete(step[1..]).ThrowIfFailed();
            }
            else
            {
                folder.Add(step[1..]);
            }
        }

        return null;
    }
}
