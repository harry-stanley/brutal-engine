using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Cook.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

/// <summary><see cref="MetaWriter"/> over a folder in memory.</summary>
public sealed class MetaWriterTests
{
    private const string Appeared = "error BEC1016: it has appeared while cooking: cook again";
    private const string Changed = "error BEC1016: it has changed while cooking: cook again";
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
        rig.Writer.WriteChanged(ready[1], failed);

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
    [InlineData("is a link", false, true)]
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

            return path != "ui" ? null
                : what == "fails" ? new EngineError(ErrorKind.Io, "broken")
                : what == "is a link" ? new EngineError(ErrorKind.Unsupported, "it is a link")
                : null;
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

    /// <summary>
    /// A source is moved without its sidecar at a call, after its folder was listed. In the second row that is before the
    /// other folder is, because the walk takes the last folder first, so the source is a new one there.
    /// </summary>
    [Theory]
    [InlineData("look b/hero.png", "a/x.png")]
    [InlineData("list a", "a/hero.png a/x.png")]
    public void SourceMovedDuringTheScan_GetsNoSecondId(string at, string refused)
    {
        MetaRig rig = new();
        rig.Folder.Add("a/x.png", "b/hero.png", $"b/hero.png.meta:{MetaRig.Sidecar("image", "{}", ("", AssetId.NewId()))}");
        rig.Folder.Before = (call, path) => $"{call} {path}" == at ? Change(rig.Folder, "-b/hero.png +a/hero.png") : null;

        SourceScan scan = rig.Scan();
        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken);

        Assert.False(scan.IsComplete);
        Assert.Empty(ready);
        Assert.Empty(rig.Folder.Written);
        Assert.Equal(
            [$"assets/b/hero.png: {Gone}", .. refused.Split(' ').Select(p => $"assets/{p}: error BEC1001: it has no .meta sidecar, and none is created while a part of the folder can't be looked at")],
            rig.Lines);
    }

    /// <summary>Every folder was listed, but the second source wasn't looked for again.</summary>
    [Fact]
    public void ScanCancelledAtASidecar_IsNotComplete()
    {
        using CancellationTokenSource cancellation = new();
        MetaRig rig = new();
        rig.Folder.Add("a.png", "a.png.meta", "b.png", "b.png.meta");
        rig.Folder.Before = (call, path) =>
        {
            if (call == "open")
            {
                cancellation.Cancel();
            }

            return null;
        };

        Assert.False(rig.ScanUntil(cancellation.Token).IsComplete);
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

    /// <summary>What the source says now, its sidecar's outputs before and after, and the settings before and after.</summary>
    [Theory]
    [InlineData("=n1 =n2", "n1", "n1 n2", "{}", "{}")]
    [InlineData("=n2", "n1 n2", "n2", "{}", "{}")]
    [InlineData("=n1", "n1", "n1", "{ \"a\":1 }", "{\n    \"a\": 1\n  }")]
    [InlineData("=n1", "n1", "n1", "{}", "{}")]
    [InlineData("=n1 =n2 fail", "n1", "n1", "{}", "{}")]
    [InlineData("=n1 fail", "n1", "n1", "{ \"a\":1 }", "{ \"a\":1 }")]
    public void Changed_IsWritten(string source, string before, string after, string settings, string canonical)
    {
        MetaRig rig = new();
        Dictionary<string, AssetId> ids = ((string[])["", "n1", "n2"]).ToDictionary(n => n, _ => AssetId.NewId());
        string old = SidecarOf(before, settings, n => ids[n]);
        rig.Folder.Add($"a.png:{source}").Put("a.png.meta", old);
        SourceEntry entry = Assert.Single(rig.Scan().Sources);

        SourceImportResult result = rig.Import(entry);
        rig.Writer.WriteChanged(entry, result);

        string written = rig.Folder.Text("a.png.meta");
        AssetMeta meta = AssetMeta.Read(Encoding.UTF8.GetBytes(written), entry.MetaPath).Value;
        Assert.Equal(SidecarOf(after, canonical, n => before.Contains(n, StringComparison.Ordinal) ? ids[n] : meta.Assets.Single(a => a.Name == n).Id), written);
        Assert.Equal(written == old ? [] : ["a.png.meta"], rig.Folder.Written);
        Assert.Equal(CookFindings.None, rig.Writer.Findings);
        Assert.Empty(rig.Lines);
        Assert.Equal(written, rig.Folder.Snapshot().Single(f => f.Path == "a.png.meta").Text);
        Assert.Equal(2, rig.Folder.Snapshot().Length);
    }

    /// <summary>The import never says that a sidecar changed when it failed; if it did, nothing would be written either.</summary>
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void Changed_IsWrittenAfterASuccessOnly(bool fails, bool changed, bool isWritten)
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png");
        SourceEntry entry = Assert.Single(rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken));
        AssetMeta other = entry.Meta!.WithSettings(3, "{\"a\":1}"u8.ToArray());

        rig.Writer.WriteChanged(entry, new SourceImportResult { Error = fails ? new EngineError(ErrorKind.InvalidData, "bad") : null, Meta = other, MetaChanged = changed, Outputs = [], Reads = [], Diagnostics = [] });

        Assert.Equal(Encoding.UTF8.GetString(isWritten ? other.ToJson() : entry.MetaBytes!), rig.Folder.Text("a.png.meta"));
        Assert.Single(rig.Lines);
    }

    /// <summary>What happens to the sidecar of <c>a.png</c> between the scan and the write, or at a call.</summary>
    [Theory]
    [InlineData("", "longer", Changed)]
    [InlineData("", "shorter", Changed)]
    [InlineData("", "same length", Changed)]
    [InlineData("", "-a.png.meta", Changed)]
    [InlineData("", "-a.png.meta +a.png.meta/x", Changed)]
    [InlineData("open a.png.meta", "!", "error BEC1016: it can't be written: no access")]
    [InlineData("read a.png.meta", "!", "error BEC1016: it can't be written: no access")]
    [InlineData("write a.png.meta", "!", "error BEC1016: it can't be written: no access")]
    public void FailedChanges(string at, string change, string line)
    {
        MetaRig rig = new();
        rig.Folder.Add("a.png:=n1", "b.png:=n1");
        IReadOnlyList<SourceEntry> ready = rig.Writer.CreateMissing(rig.Scan(), TestContext.Current.CancellationToken);
        SourceImportResult[] results = [.. ready.Select(rig.Import)];
        Assert.All(results, r => Assert.True(r.MetaChanged));
        string text = rig.Folder.Text("a.png.meta");
        string? replaced = change switch { "longer" => text + " ", "shorter" => text[..^1], "same length" => text[..^1] + " ", _ => null };
        if (replaced is not null)
        {
            rig.Folder.Put("a.png.meta", replaced);
        }
        else if (at.Length == 0)
        {
            _ = Change(rig.Folder, change);
        }

        rig.Folder.Before = (call, path) => $"{call} {path}" == at ? Change(rig.Folder, change) : null;
        (string, string)[] before = [.. rig.Folder.Snapshot().Where(f => f.Path != "b.png.meta")];

        rig.Writer.WriteChanged(ready[0], results[0]);
        rig.Writer.WriteChanged(ready[1], results[1]);

        Assert.Equal([$"assets/a.png.meta: {line}"], rig.Lines[2..]);
        Assert.Equal(CookExitCode.OutputFailed, rig.Writer.Findings.ToExitCode());
        Assert.Equal(before, rig.Folder.Snapshot().Where(f => f.Path != "b.png.meta"));
        Assert.Equal(results[1].Meta!.ToJson(), Encoding.UTF8.GetBytes(rig.Folder.Text("b.png.meta")));
    }

    /// <summary>The source, its sidecar's outputs and settings (none: it has no sidecar), and the line.</summary>
    [Theory]
    [InlineData("", null, "{}", "a.png: error BEC1001: it has no .meta sidecar, and --locked creates none")]
    [InlineData("=n1", "n1", "{ }", "a.png.meta: error BEC1010: the import would change it, and --locked changes none: cook without --locked and commit it")]
    [InlineData("=n1", "n1", "{\"b\":1}", "a.png.meta: error BEC1010: the import would change it, and --locked changes none: cook without --locked and commit it")]
    [InlineData("=n1", "n1 n2", "{}", "a.png.meta: error BEC1010: the import would change it, and --locked changes none: cook without --locked and commit it")]
    [InlineData("=n1", "n1", "{}", null)]
    public void Locked_WritesNothing(string source, string? outputs, string settings, string? line)
    {
        MetaRig rig = new(locked: true);
        rig.Importers[0].Normalize = (_, _) => new("{}"u8.ToArray());
        rig.Folder.Add($"a.png:{source}");
        if (outputs is not null)
        {
            rig.Folder.Put("a.png.meta", SidecarOf(outputs, settings, _ => AssetId.NewId()));
        }

        (string, string)[] before = rig.Folder.Snapshot();

        SourceScan scan = rig.Scan();
        foreach (SourceEntry entry in rig.Writer.CreateMissing(scan, TestContext.Current.CancellationToken))
        {
            rig.Folder.Before = (call, path) => call == "open" ? throw new InvalidOperationException(path) : null;
            SourceImportResult result = ImportUnhindered(rig, entry);
            rig.Writer.WriteChanged(entry, result);
        }

        Assert.Equal(line is null ? [] : [$"assets/{line}"], rig.Lines);
        Assert.Equal(line is null ? CookExitCode.Success : CookExitCode.CheckFailed, (scan.Findings | rig.Writer.Findings).ToExitCode());
        Assert.Equal(before, rig.Folder.Snapshot());
        Assert.Empty(rig.Folder.Written);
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

    /// <summary>Random names, outputs and settings: what a run writes is what the next scan reads, and that run writes nothing.</summary>
    [Fact]
    public void WhatIsWritten_ReadsBack()
    {
        string[] letters = ["a", "B", "-", " ", ".", "\u00E9", "\uFF5E", "\U0001F600"];
        Gen<string> name = Gen.Int[0, letters.Length - 1].Array[0, 6].Select(l => $"x{string.Concat(l.Select(i => letters[i]))}.png");
        Gen<string> outputs = Gen.Int[0, 30].Array[0, 5].Select(n => string.Join(' ', n.Distinct().Select(i => $"=n{i}")));
        var settings = Gen.Select(Gen.String[0, 20], Gen.Double[-1e6, 1e6], (text, number) => JsonSerializer.Serialize(new Dictionary<string, object> { ["text"] = text, ["number"] = number }));
        Gen.Select(name, outputs, settings).Array[1, 8].Sample(files =>
        {
            MetaRig rig = new();
            foreach ((string path, string text, _) in files.DistinctBy(f => f.Item1))
            {
                rig.Folder.Put(path, text);
            }

            rig.Importers[0].Normalize = (_, _) => new(Encoding.UTF8.GetBytes(files[0].Item3));
            SourceImportResult[] results = [.. Run(rig)];

            SourceEntry[] read = [.. rig.Scan().Sources];
            Assert.Equal(results.Select(r => Encoding.UTF8.GetString(r.Meta!.ToJson())), read.Select(s => Encoding.UTF8.GetString(s.MetaBytes!)));
            Assert.All(results.Zip(read), p => Assert.Equal(p.First.Meta!.Assets, p.Second.Meta!.Assets));
            int written = rig.Folder.Written.Count;
            Assert.All(Run(rig), r => Assert.False(r.MetaChanged));
            Assert.Equal(written, rig.Folder.Written.Count);
            Assert.Equal(CookFindings.None, rig.Writer.Findings);
        });

        static List<SourceImportResult> Run(MetaRig rig)
        {
            List<SourceImportResult> results = [];
            foreach (SourceEntry source in rig.Writer.CreateMissing(rig.Scan(), CancellationToken.None))
            {
                results.Add(rig.Import(source));
                Assert.Null(results[^1].Error);
                rig.Writer.WriteChanged(source, results[^1]);
            }

            return results;
        }
    }

    private static SourceImportResult ImportUnhindered(MetaRig rig, SourceEntry entry)
    {
        Func<string, string, EngineError?> before = rig.Folder.Before;
        rig.Folder.Before = (_, _) => null;
        SourceImportResult result = rig.Import(entry);
        rig.Folder.Before = before;
        return result;
    }

    private static string SidecarOf(string outputs, string settings, Func<string, AssetId> idOf) =>
        MetaRig.Sidecar("image", settings, [.. outputs.Split(' ').Prepend("").Select(n => (n, idOf(n)))]);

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
