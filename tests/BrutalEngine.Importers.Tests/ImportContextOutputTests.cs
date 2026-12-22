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

    private static readonly AssetMetaEntry[] _sidecar =
    [
        new(string.Empty, _mainId, AssetKind.FromCode("ATLS")),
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
    }

    /// <summary>What the importer does wrong, and what the message says about it.</summary>
    [Theory]
    [InlineData(null, "")]
    [InlineData("Page", "'Page' can't be an output's name")]
    [InlineData(".a", "'.a' can't be an output's name")]
    [InlineData("a\nb", "A name of 3 characters can't be an output's name")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "A name of 65 characters can't be an output's name")]
    public void Misuse_Throws(string? name, string message)
    {
        ImportContext context = Context();

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() => context.GetOutputId(name!));

        Assert.Equal("name", thrown.ParamName);
        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LongestName_IsAccepted() => Assert.True(Context().GetOutputId(new string('a', 64)).IsSuccess);

    /// <summary>Each limit, with as much as it allows and then one more.</summary>
    [Theory]
    [InlineData("names", "output 'c' is one too many: the import has used the 2 new names that MaxOutputs allows")]
    [InlineData("sidecar", "output 'c' is one too many: a sidecar lists at most 1024 assets, and 1023 are in this one already")]
    public void Limits_BothSides(string limit, string message)
    {
        AssetMetaEntry[] full = [_sidecar[0], .. Enumerable.Range(0, 1022).Select(i => new AssetMetaEntry($"s{i:0000}", AssetId.NewId(), AssetKind.Texture))];
        ImportContext context = Context(
            allowNewOutputs: true,
            new ImportLimits { MaxOutputs = limit == "names" ? 2 : 1024 },
            limit == "sidecar" ? full : _sidecar);

        Assert.True(context.GetOutputId("a").IsSuccess);
        Assert.Equal(limit == "names", context.GetOutputId("b").IsSuccess);

        Assert.Equal(new EngineError(ErrorKind.InvalidData, message), context.GetOutputId("c").Error);
        Assert.True(context.GetOutputId("a").IsSuccess);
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

    private static ImportContext Context(bool allowNewOutputs = true, ImportLimits? limits = null, AssetMetaEntry[]? sidecar = null) => new(
        new VirtualFileSystem(),
        new ReadRecorder(),
        VfsPath.Parse("res://hero.aseprite"),
        _mainId,
        default,
        limits ?? new ImportLimits(),
        sidecar ?? _sidecar,
        allowNewOutputs,
        TestContext.Current.CancellationToken);
}
