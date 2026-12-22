using System;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// The contract an importer implements, and the values it declares, is given and returns
/// (docs/design/asset-pipeline.md, section 2). Contexts are built through their internal constructor.
/// </summary>
public sealed class ImporterContractTests
{
    private static readonly AssetId _id = AssetId.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    [Fact]
    public void IImporter_MatchesNote()
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        Type type = typeof(IImporter);

        Assert.True(type.IsPublic && type.IsInterface);
        Assert.Empty(type.GetInterfaces());
        Assert.Equal(
            [
                "BrutalEngine.Core.Result Import(BrutalEngine.Importers.ImportContext context)",
                "BrutalEngine.Core.Result`1[System.ReadOnlyMemory`1[System.Byte]] NormalizeSettings(System.Text.Json.JsonElement settings, System.Int32 settingsVersion)",
                "BrutalEngine.Importers.ImporterInfo get_Info()",
            ],
            type.GetMethods(Declared)
                .Select(m => $"{m.ReturnType} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType} {p.Name}"))})")
                .Order(StringComparer.Ordinal));
        Assert.Equal(["Info"], type.GetProperties(Declared).Select(p => p.Name));

        // No member has a default body: an importer that leaves one out must not compile.
        Assert.All(type.GetMethods(Declared), m => Assert.True(m.IsAbstract, m.Name));

        IImporter importer = new LevelImporter();
        using var settings = JsonDocument.Parse("""{"a": 1}""");
        ImportContext context = new(new VirtualFileSystem(), new ReadRecorder(), VfsPath.Parse("res://one.level"), _id, settings.RootElement, new ImportLimits(), [], default, allowNewOutputs: false, TestContext.Current.CancellationToken);

        Assert.Equal("level", importer.Info.Id);
        Assert.Equal("""{"a": 1}"""u8, importer.NormalizeSettings(settings.RootElement, 1).Value.Span);
        Assert.Equal(new EngineError(ErrorKind.InvalidData, "res://one.level is empty"), importer.Import(context).Error);
    }

    [Fact]
    public void Records_Defaults()
    {
        ImporterInfo info = LevelImporter.Declaration;

        Assert.True(info.CreatesMetaAutomatically);
        Assert.Equal(string.Empty, info.Fingerprint);
        Assert.Equal(info, info with { });

        // The memory and the list compare by reference: the same ones are equal, copies of them aren't.
        byte[] data = [1, 2];
        AssetId[] dependencies = [_id];
        ImportOutput output = new("page-0", AssetKind.Texture, data, dependencies);
        Assert.Equal(output, new ImportOutput("page-0", AssetKind.Texture, data, dependencies));
        Assert.NotEqual(output, output with { Data = data.ToArray() });
        Assert.NotEqual(output, output with { Dependencies = [_id] });

        ImportRead read = new(VfsPath.Parse("res://a"), ImportReadKind.File, 2, data);
        Assert.Equal(read, new ImportRead(VfsPath.Parse("res://a"), ImportReadKind.File, 2, data));
        Assert.NotEqual(read, read with { Sha256 = data.ToArray() });
    }

    [Fact]
    public void ReadKind_MatchesTable()
    {
        // Written from the note's section 2.
        Assert.Equal(
            [("File", 0), ("Absent", 1), ("Listing", 2)],
            Enum.GetValues<ImportReadKind>().Select(k => (k.ToString(), (int)k)));
    }

    [Fact]
    public void Limits_DefaultsMatchTheNote_AndLoad()
    {
        ImportLimits limits = new();

        // Written from the note's section 2.
        Assert.Equal(268_435_456, limits.MaxSourceBytes);
        Assert.Equal(16_384, limits.MaxReadFiles);
        Assert.Equal(1_073_741_824, limits.MaxReadBytes);
        Assert.Equal(1_024, limits.MaxOutputs);
        Assert.Equal(1_073_741_824, limits.MaxOutputBytes);

        // The default MaxAssetBytes of the asset database (docs/design/assets.md, section 3), whose options this library
        // doesn't reference. Every output an import accepts also loads.
        Assert.InRange(limits.MaxOutputBytes, 1, 1_610_612_736);
        Assert.Equal(limits, new ImportLimits());
    }

    [Fact]
    public void Context_KeepsItsValues()
    {
        using CancellationTokenSource source = new();
        using var settings = JsonDocument.Parse("""{"a": 1}""");
        var path = VfsPath.Parse("res://levels/one.level");
        ImportLimits limits = new() { MaxOutputs = 3 };

        ImportContext context = new(new VirtualFileSystem(), new ReadRecorder(), path, _id, settings.RootElement, limits, [], default, allowNewOutputs: false, source.Token);

        Assert.Equal(path, context.SourcePath);
        Assert.Equal(_id, context.Id);
        Assert.Equal("""{"a": 1}""", context.Settings.GetRawText());
        Assert.Same(limits, context.Limits);
        Assert.Equal(source.Token, context.CancellationToken);
    }

    /// <summary>One value just outside each bound, and the property the exception names.</summary>
    public static TheoryData<ImportLimits, string> InvalidLimits => new()
    {
        { new ImportLimits { MaxSourceBytes = 0 }, nameof(ImportLimits.MaxSourceBytes) },
        { new ImportLimits { MaxSourceBytes = 2_147_483_592 }, nameof(ImportLimits.MaxSourceBytes) },
        { new ImportLimits { MaxReadFiles = 0 }, nameof(ImportLimits.MaxReadFiles) },
        { new ImportLimits { MaxReadBytes = 0 }, nameof(ImportLimits.MaxReadBytes) },
        { new ImportLimits { MaxOutputs = 0 }, nameof(ImportLimits.MaxOutputs) },
        { new ImportLimits { MaxOutputs = 1_025 }, nameof(ImportLimits.MaxOutputs) },
        { new ImportLimits { MaxOutputBytes = 0 }, nameof(ImportLimits.MaxOutputBytes) },
        { new ImportLimits { MaxOutputBytes = 2_147_483_592 }, nameof(ImportLimits.MaxOutputBytes) },
    };

    [Theory]
    [MemberData(nameof(InvalidLimits))]
    public void Context_InvalidLimits_Throw(ImportLimits limits, string property)
    {
        Assert.Throws<ArgumentOutOfRangeException>(property, () => Context(limits));
    }

    /// <summary>The lowest and the highest value of every limit.</summary>
    public static TheoryData<ImportLimits> LimitsAtTheirBounds =>
    [
        new ImportLimits { MaxSourceBytes = 1, MaxReadFiles = 1, MaxReadBytes = 1, MaxOutputs = 1, MaxOutputBytes = 1 },
        new ImportLimits
        {
            // Array.MaxLength: a source and an output are each held in one array.
            MaxSourceBytes = 2_147_483_591,
            MaxReadFiles = int.MaxValue,
            MaxReadBytes = long.MaxValue,
            MaxOutputs = 1_024,
            MaxOutputBytes = 2_147_483_591,
        },
    ];

    [Theory]
    [MemberData(nameof(LimitsAtTheirBounds))]
    public void Context_LimitsAtTheirBounds_Accepted(ImportLimits limits)
    {
        Assert.Same(limits, Context(limits).Limits);
    }

    private static ImportContext Context(ImportLimits limits) =>
        new(new VirtualFileSystem(), new ReadRecorder(), VfsPath.Parse("res://one.level"), _id, default, limits, [], default, allowNewOutputs: false, TestContext.Current.CancellationToken);

    /// <summary>The least an importer can be: it hands its settings back and imports nothing.</summary>
    private sealed class LevelImporter : IImporter
    {
        public static ImporterInfo Declaration => new()
        {
            Id = "level",
            Version = 1,
            SettingsVersion = 1,
            Extensions = [".level"],
            MainKind = AssetKind.FromCode("levl"),
        };

        public ImporterInfo Info { get; } = Declaration;

        public Result<ReadOnlyMemory<byte>> NormalizeSettings(JsonElement settings, int settingsVersion) =>
            new(Encoding.UTF8.GetBytes(settings.GetRawText()));

        public Result Import(ImportContext context) => new EngineError(ErrorKind.InvalidData, $"{context.SourcePath} is empty");
    }
}
