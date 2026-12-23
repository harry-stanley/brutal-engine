using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// What an import hands over through its context, and what whoever runs it finds there afterwards
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
public sealed class ImportContextOutputTests
{
    private static readonly AssetId _mainId = AssetId.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly AssetId _idleId = AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7");
    private static readonly AssetId _runId = AssetId.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301");

    // The importer's MainKind in every test.
    private static readonly AssetKind _mainKind = AssetKind.FromCode("ATLS");

    private static readonly AssetMetaEntry[] _sidecar =
    [
        new(string.Empty, _mainId, _mainKind),
        new("idle", _idleId, AssetKind.Texture),
        new("run", _runId, AssetKind.Texture),
    ];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetOutputId_FromTheSidecar(bool allowNewOutputs)
    {
        ImportContext context = Context(allowNewOutputs);

        Assert.Equal(_mainId, context.GetOutputId(string.Empty).Value);
        Assert.Equal(_idleId, context.GetOutputId("idle").Value);
        Assert.Equal(_runId, context.GetOutputId("run").Value);
        Assert.Empty(context.Outputs.Diagnostics);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetOutputId_NewName(bool allowNewOutputs)
    {
        ImportContext context = Context(allowNewOutputs);

        string[] names = ["page-1", "page-2", "page-1", "page-2"];

        Result<AssetId>[] ids = [.. names.Select(context.GetOutputId)];

        if (allowNewOutputs)
        {
            Assert.Equal([ids[0].Value, ids[1].Value], ids[2..].Select(id => id.Value));
            Assert.Equal(5, new HashSet<AssetId> { ids[0].Value, ids[1].Value, _mainId, _idleId, _runId }.Count);
            Assert.All(ids, id => Assert.False(id.Value.IsNone));
            Assert.Empty(context.Outputs.Diagnostics);
        }
        else
        {
            string[] messages = ["output 'page-1' has no id: run brutal-cook assets", "output 'page-2' has no id: run brutal-cook assets"];
            Assert.Equal(messages.Concat(messages).Select(m => new EngineError(ErrorKind.InvalidData, m)), ids.Select(id => id.Error));
            Assert.Equal(
                messages.Select(m => new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC1011", Message = m }),
                context.Outputs.Diagnostics);
        }

        // Whether that fails the import is up to the importer, and a name isn't an output yet.
        Assert.Null(context.Outputs.Failure);
        Assert.Equal(_sidecar[..1], context.Outputs.GetEntries());
    }

    /// <summary>What the importer does wrong, in GetOutputId or in AddOutput, and what the message says about it.</summary>
    [Theory]
    [InlineData(true, "null", "")]
    [InlineData(true, "Page", "'Page' can't be an output's name")]
    [InlineData(true, ".a", "'.a' can't be an output's name")]
    [InlineData(true, "a\nb", "A name of 3 characters can't be an output's name")]
    [InlineData(true, "65 characters", "A name of 65 characters can't be an output's name")]
    [InlineData(false, "null", "The output's name is null")]
    [InlineData(false, "Page", "'Page' can't be an output's name")]
    [InlineData(false, ".a", "'.a' can't be an output's name")]
    [InlineData(false, "a\nb", "A name of 3 characters can't be an output's name")]
    [InlineData(false, "65 characters", "A name of 65 characters can't be an output's name")]
    [InlineData(false, "added twice", "Can't add output 'idle': it has been added already")]
    [InlineData(false, "new", "Can't add output 'page-1': it has no id, and this import may not have new outputs")]
    [InlineData(false, "new, asked for", "Can't add output 'page-1': it has no id, and this import may not have new outputs")]
    [InlineData(false, "default kind", "Can't add output 'run': it has no kind")]
    [InlineData(false, "main kind", "Can't add the main output: it has the kind TXTR, and the importer declares ATLS as its MainKind")]
    [InlineData(false, "null dependencies", "Can't add output 'run': its dependencies are null")]
    public void Misuse_Throws(bool isId, string mistake, string message)
    {
        // The one output that is allowed is there, and the wrong ones are too long as well: a mistake throws all the same.
        ImportContext context = Context(allowNewOutputs: false, new ImportLimits { MaxOutputs = 1, MaxOutputBytes = 1 });
        ImportOutput kept = Output("idle", 1);
        context.AddOutput(kept);
        string? name = mistake switch
        {
            "null" => null,
            "65 characters" => new string('a', 65),
            "added twice" => "idle",
            "new" or "new, asked for" => "page-1",
            "default kind" or "null dependencies" => "run",
            "main kind" => string.Empty,
            _ => mistake,
        };
        ImportOutput wrong = Output("run", 2) with { Name = name!, Kind = mistake == "default kind" ? default : AssetKind.Texture };
        if (mistake == "null dependencies")
        {
            wrong = wrong with { Dependencies = null! };
        }

        int asked = mistake == "new, asked for" && context.GetOutputId("page-1").IsFailure ? 1 : 0;

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() =>
        {
            if (isId)
            {
                _ = context.GetOutputId(name!);
            }
            else
            {
                context.AddOutput(wrong);
            }
        });

        Assert.Equal(isId ? "name" : "output", thrown.ParamName);
        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
        Assert.Null(context.Outputs.Failure);
        Assert.Equal([kept.Data], context.Outputs.GetOutputs().Select(o => o.Data));
        Assert.Equal(asked, context.Outputs.Diagnostics.Count);
    }

    [Fact]
    public void LongestName_IsAccepted()
    {
        ImportContext context = Context();
        string name = new('a', 64);

        context.AddOutput(Output(name, 1));

        Assert.True(context.GetOutputId(name).IsSuccess);
        Assert.Equal(name, Assert.Single(context.Outputs.GetOutputs()).Name);
    }

    [Fact]
    public void AddOutput_GivesNewNamesTheirId()
    {
        ImportContext context = Context();
        AssetId asked = context.GetOutputId("asked").Value;

        context.AddOutput(Output("new", 1));
        context.AddOutput(Output("asked", 1));

        AssetId given = context.GetOutputId("new").Value;
        Assert.False(given.IsNone);
        Assert.NotEqual(asked, given);
        Assert.Equal(asked, context.GetOutputId("asked").Value);
        Assert.Equal(
            [new AssetMetaEntry("asked", asked, AssetKind.Texture), new AssetMetaEntry("new", given, AssetKind.Texture)],
            context.Outputs.GetEntries().Except(_sidecar));
    }

    /// <summary>Each limit, with as much as it allows and then one more. The next failure isn't the one that is remembered.</summary>
    [Theory]
    [InlineData("outputs", "output 'run' is one too many: the import has the 2 outputs that MaxOutputs allows")]
    [InlineData("names", "output 'c' is one too many: the import has used the 2 new names that MaxOutputs allows")]
    [InlineData("sidecar", "output 'c' is one too many: a sidecar lists at most 1024 assets, and this import has 1023 from the sidecar and 1 with new names")]
    [InlineData("sidecar, new names", "output 'c' is one too many: a sidecar lists at most 1024 assets, and this import has 1 from the sidecar and 1023 with new names")]
    [InlineData("bytes", "output 'idle' is too long: it has 11 bytes, over the MaxOutputBytes of 10")]
    [InlineData("main bytes", "the main output is too long: it has 11 bytes, over the MaxOutputBytes of 10")]
    public void Limits_BothSides(string limit, string message)
    {
        // Full with one more name; and what fills a sidecar that has only the main asset.
        AssetMetaEntry[] full = [_sidecar[0], .. Enumerable.Range(0, 1022).Select(i => new AssetMetaEntry($"s{i:0000}", AssetId.NewId(), AssetKind.Texture))];
        ImportContext context = Context(
            allowNewOutputs: true,
            new ImportLimits { MaxOutputs = limit is "outputs" or "names" ? 2 : 1024, MaxOutputBytes = 10 },
            limit switch { "sidecar" => full, "sidecar, new names" => _sidecar[..1], _ => _sidecar });
        string[] fit = limit switch
        {
            "outputs" => [string.Empty, "idle"],
            "names" => ["a", "b"],
            "sidecar" or "sidecar, new names" => [string.Empty, "a", .. full.Select(e => e.Name).Skip(1)],
            _ => ["run"],
        };
        string refused = limit switch { "outputs" => "run", "bytes" => "idle", "main bytes" => string.Empty, _ => "c" };
        EngineError expected = new(ErrorKind.InvalidData, message);
        bool isAboutNames = limit is "names" or "sidecar" or "sidecar, new names";

        // What a limit says about a new name is the same from both members, and only AddOutput fails the import with it.
        if (isAboutNames)
        {
            Assert.All(fit, name => Assert.True(context.GetOutputId(name).IsSuccess));
            Assert.Equal(expected, context.GetOutputId(refused).Error);
            Assert.True(context.GetOutputId(fit[0]).IsSuccess);
            Assert.Null(context.Outputs.Failure);
        }
        else
        {
            Assert.All(fit, name => context.AddOutput(Output(name, 10)));
            Assert.Null(context.Outputs.Failure);
        }

        context.AddOutput(Output(refused, limit.EndsWith("bytes", StringComparison.Ordinal) ? 11 : 10));
        Assert.Equal(expected, context.Outputs.Failure);
        if (isAboutNames)
        {
            Assert.All(fit, name => context.AddOutput(Output(name, 10)));
        }

        context.AddOutput(Output("later", 12));
        Assert.Equal(expected, context.Outputs.Failure);
        Assert.Equal(fit, context.Outputs.GetOutputs().Select(o => o.Name));

        // The sidecar can be written with them and the main asset, also when it is full.
        IReadOnlyList<AssetMetaEntry> entries = context.Outputs.GetEntries();
        Assert.Equal(limit switch { "sidecar" or "sidecar, new names" => 1024, "names" => 3, "main bytes" or "bytes" or "outputs" => 2, _ => 0 }, entries.Count);
        Assert.Equal(entries, Sidecar().WithAssets(entries).Assets);
    }

    // Names that may not get an id count too: otherwise a source could have any number of them remembered and reported.
    [Fact]
    public void NewNames_WithoutIds_AreLimitedToo()
    {
        ImportContext context = Context(allowNewOutputs: false, new ImportLimits { MaxOutputs = 2 });

        Assert.Contains("'a' has no id", context.GetOutputId("a").Error.Message, StringComparison.Ordinal);
        Assert.Contains("'b' has no id", context.GetOutputId("b").Error.Message, StringComparison.Ordinal);
        Assert.Contains("MaxOutputs", context.GetOutputId("c").Error.Message, StringComparison.Ordinal);
        Assert.Contains("'a' has no id", context.GetOutputId("a").Error.Message, StringComparison.Ordinal);

        Assert.Equal(2, context.Outputs.Diagnostics.Count);
    }

    [Fact]
    public void RefusedOutput_ChangesOnlyTheFailure()
    {
        ImportContext context = Context(allowNewOutputs: true, new ImportLimits { MaxOutputs = 3, MaxOutputBytes = 10 });
        AssetId asked = context.GetOutputId("asked").Value;

        // Refused for its length and then for a mistake: the id stays either way. A name that comes with the refused output
        // isn't used up: with "asked", two more fit.
        context.AddOutput(Output("asked", 11));
        Assert.Throws<ArgumentException>("output", () => context.AddOutput(Output("asked", 1) with { Kind = default }));
        context.AddOutput(Output("long", 12));
        Assert.Equal(asked, context.GetOutputId("asked").Value);
        Assert.True(context.GetOutputId("b").IsSuccess);
        Assert.True(context.GetOutputId("c").IsSuccess);
        Assert.True(context.GetOutputId("long").IsFailure);
        Assert.Empty(context.Outputs.GetOutputs());

        // Another try with the name is kept, and so is any other output. The import has failed all the same.
        context.AddOutput(Output("asked", 10));
        context.AddOutput(Output("idle", 10));
        Assert.Equal(["asked", "idle"], context.Outputs.GetOutputs().Select(o => o.Name));
        Assert.Equal("output 'asked' is too long: it has 11 bytes, over the MaxOutputBytes of 10", context.Outputs.Failure?.Message);

        // What is kept counts as added.
        Assert.Throws<ArgumentException>("output", () => context.AddOutput(Output("asked", 1)));
    }

    [Fact]
    public void Outputs_AreOrdinalCopies()
    {
        ImportContext context = Context();
        List<AssetId> dependencies = [_idleId, _runId];
        ImportOutput main = Output(string.Empty, 3) with { Dependencies = dependencies };
        foreach (string name in new[] { "a.b", "run", "a_b", "a" })
        {
            context.AddOutput(Output(name, 1));
        }

        context.AddOutput(main);
        context.AddOutput(Output("a-b", 1));
        dependencies[0] = _mainId;
        dependencies.Clear();

        IReadOnlyList<ImportOutput> outputs = context.Outputs.GetOutputs();

        // Ordinal: by culture, the names with punctuation would come in another order.
        Assert.Equal([string.Empty, "a", "a-b", "a.b", "a_b", "run"], outputs.Select(o => o.Name));
        Assert.Equal([_idleId, _runId], outputs[0].Dependencies);

        // The data is the importer's own memory, not a copy.
        Assert.Equal(main with { Dependencies = outputs[0].Dependencies }, outputs[0]);
    }

    [Fact]
    public void Entries_HoldWhatWasProduced()
    {
        ImportContext context = Context();
        _ = context.GetOutputId("only-asked").Value;
        var font = AssetKind.FromCode("FONT");
        context.AddOutput(Output("z", 1) with { Kind = font });
        context.AddOutput(Output("idle", 1) with { Kind = font });
        context.AddOutput(Output("b", 1));

        IReadOnlyList<AssetMetaEntry> entries = context.Outputs.GetEntries();

        // "run" wasn't produced, and the main asset neither, but a sidecar can't be without that one. An entry of the
        // sidecar is there as it was, also when the output has another kind: that is for whoever runs the import to say.
        Assert.Equal(
            [
                _sidecar[0],
                new AssetMetaEntry("b", context.GetOutputId("b").Value, AssetKind.Texture),
                _sidecar[1],
                new AssetMetaEntry("z", context.GetOutputId("z").Value, font),
            ],
            entries);
        Assert.Equal(entries, Sidecar().WithAssets(entries).Assets);
    }

    [Fact]
    public void Report_KeepsOrderAndBounds()
    {
        ImportContext context = Context(allowNewOutputs: false);
        ImportDiagnostic[] reported =
        [
            new() { Severity = DiagnosticSeverity.Info, Code = "x", Message = "m", File = VfsPath.Parse("res://a.png"), Line = 4, Column = 13 },
            new() { Severity = DiagnosticSeverity.Error, Code = "Level0123456789Level0123456789AB", Message = "no\nend", Offset = 7 },
            .. Enumerable.Range(3, 997).Select(i => new ImportDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "BEC2002", Message = $"number {i}" }),
        ];

        context.Report(reported[0]);
        Assert.True(context.GetOutputId("page-1").IsFailure);
        Assert.All(reported[1..], context.Report);

        // The 1,000th is there, and every field of each. What GetOutputId reports is in its place, and counts like the rest.
        Assert.Equal(1000, context.Outputs.Diagnostics.Count);
        Assert.Equal(reported, context.Outputs.Diagnostics.Where(d => d.Code != "BEC1011"));
        Assert.Equal("BEC1011", context.Outputs.Diagnostics[1].Code);
        Assert.Equal(0, context.Outputs.DroppedDiagnostics);

        context.Report(reported[0] with { Message = "one too many" });
        Assert.True(context.GetOutputId("page-2").IsFailure);
        Assert.Equal(1000, context.Outputs.Diagnostics.Count);
        Assert.Equal(reported[^1], context.Outputs.Diagnostics[^1]);
        Assert.Equal(2, context.Outputs.DroppedDiagnostics);
        Assert.Null(context.Outputs.Failure);
    }

    /// <summary>One field that is wrong. The message is wrong in every row but one, to show that the first is named.</summary>
    [Theory]
    [InlineData(-1, "BEC2002", null, "severity isn't a DiagnosticSeverity")]
    [InlineData(3, "BEC2002", null, "severity isn't a DiagnosticSeverity")]
    [InlineData(0, null, null, "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(0, "", null, "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(0, "Level0123456789Level0123456789ABC", null, "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(0, "BEC-2002", "m", "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(0, "BEC200\u0662", null, "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(0, "B\u00C9C2002", null, "code isn't 1 to 32 ASCII letters and digits")]
    [InlineData(2, "BEC2002", null, "message is null or empty")]
    [InlineData(2, "BEC2002", "", "message is null or empty")]
    public void Report_Invalid_Throws(int severity, string? code, string? message, string problem)
    {
        ImportContext context = Context();
        ImportDiagnostic diagnostic = new() { Severity = (DiagnosticSeverity)severity, Code = code!, Message = message! };

        ArgumentException thrown = Assert.Throws<ArgumentException>("diagnostic", () => context.Report(diagnostic));

        Assert.Contains($"The diagnostic's {problem}.", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(context.Outputs.Diagnostics);
        Assert.Equal(0, context.Outputs.DroppedDiagnostics);
    }

    /// <summary>A sidecar to put entries into, which checks them.</summary>
    private static AssetMeta Sidecar() => new()
    {
        Importer = "aseprite",
        SettingsVersion = 1,
        Settings = "{}"u8.ToArray(),
        Assets = _sidecar,
    };

    /// <summary>An output with some data, of the importer's MainKind when it is the main one and a texture otherwise.</summary>
    private static ImportOutput Output(string name, int length) =>
        new(name, name.Length == 0 ? _mainKind : AssetKind.Texture, new byte[length], []);

    private static ImportContext Context(bool allowNewOutputs = true, ImportLimits? limits = null, AssetMetaEntry[]? sidecar = null) => new(
        new VirtualFileSystem(),
        new ReadRecorder(),
        VfsPath.Parse("res://hero.aseprite"),
        _mainId,
        default,
        limits ?? new ImportLimits(),
        sidecar ?? _sidecar,
        _mainKind,
        allowNewOutputs,
        TestContext.Current.CancellationToken);
}
