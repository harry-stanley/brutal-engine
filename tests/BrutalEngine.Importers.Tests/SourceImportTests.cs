using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>One import from its sidecar to its result (docs/design/asset-pipeline.md, section 2).</summary>
public sealed class SourceImportTests
{
    private const string SourcePath = "res://sprites/hero.png";
    private const string MetaPath = SourcePath + ".meta";

    // The canonical form, written by hand.
    private const string Canonical = """
        {
          "version": 1,
          "importer": "double",
          "settingsVersion": 1,
          "settings": {},
          "assets": [
            {
              "name": "",
              "id": "0f8fad5b-d9cb-469f-a165-70867728950e",
              "kind": "test"
            }
          ]
        }

        """;

    private static readonly AssetKind _mainKind = AssetKind.FromCode("test");

    private static readonly AssetMetaEntry[] _entries =
    [
        new(string.Empty, AssetId.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), _mainKind),
        new("idle", AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), AssetKind.Texture),
        new("run", AssetId.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301"), AssetKind.Texture),
    ];

    private readonly TestFileSystem _files = new();
    private readonly VirtualFileSystem _mounts = new();

    // How often the importer was called.
    private int _normalized;
    private int _imported;

    public SourceImportTests()
    {
        _mounts.Mount("res", _files);
        Write(SourcePath, [1, 2, 3]);
        Write(MetaPath, Encoding.UTF8.GetBytes(Canonical));
    }

    // The hashes are from sha256sum.
    [Fact]
    public void Run_ReturnsOutputsMetaAndReads()
    {
        using CancellationTokenSource source = new();
        ImportLimits limits = new() { MaxReadFiles = 7 };
        ImportContext? used = null;

        SourceImportResult result = Run(
            context =>
            {
                used = context;
                context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC2001", Message = "doubled" });
                return Double(context);
            },
            request => request with { Limits = limits, CancellationToken = source.Token });

        Assert.Null(result.Error);
        ImportOutput output = Assert.Single(result.Outputs);
        Assert.Equal((string.Empty, _mainKind), (output.Name, output.Kind));
        Assert.Equal([1, 2, 3, 1, 2, 3], output.Data.ToArray());
        Assert.Equal(Canonical, Encoding.UTF8.GetString(result.Meta!.ToJson()));
        Assert.False(result.MetaChanged);
        Assert.Equal(
            [
                (SourcePath, ImportReadKind.File, 3, "039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81"),
                (MetaPath, ImportReadKind.File, Canonical.Length, "6eb5e1b42d8edf6b4df8bc0a98c454409435c11a66b2bf8562e690b3c41b2745"),
            ],
            result.Reads.Select(Describe));
        Assert.Equal("doubled", Assert.Single(result.Diagnostics).Message);

        // What the importer was given.
        Assert.Equal((SourcePath, _entries[0].Id), (used!.SourcePath.ToString(), used.Id));
        Assert.Same(limits, used.Limits);
        Assert.Equal(source.Token, used.CancellationToken);
        Assert.Equal((1, 1), (_normalized, _imported));
    }

    [Fact]
    public void Meta_IsCanonical()
    {
        // As long as a sidecar may be, but on one line.
        string compact = string.Concat(Canonical.Where(c => !char.IsWhiteSpace(c))).PadRight(1024 * 1024);
        Write(MetaPath, Encoding.UTF8.GetBytes(compact));

        SourceImportResult result = Run(Double);

        Assert.Null(result.Error);
        Assert.True(result.MetaChanged);
        Assert.Equal(Canonical, Encoding.UTF8.GetString(result.Meta!.ToJson()));

        // The file itself is as it was: writing it is up to the caller. Once that is done, nothing changes any more.
        Assert.Equal(compact, Encoding.UTF8.GetString(_mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value));
        Write(MetaPath, result.Meta.ToJson());
        Assert.False(Run(Double).MetaChanged);
    }

    [Fact]
    public void Settings_AreMigrated()
    {
        Write(MetaPath, Sidecar("""{ "size": 4 }"""));
        List<JsonElement> given = [];

        SourceImportResult result = Run(
            context =>
            {
                Assert.Equal(4, context.Settings.GetProperty("width").GetInt32());
                given.Add(context.Settings);
                return Double(context);
            },
            settingsVersion: 2,
            normalize: (settings, version) =>
            {
                Assert.Equal((1, 4), (version, settings.GetProperty("size").GetInt32()));
                given.Add(settings);
                return new(Encoding.UTF8.GetBytes("""{"width":4}"""));
            });

        Assert.Null(result.Error);
        Assert.True(result.MetaChanged);
        Assert.Equal((2, """{"width":4}"""), (result.Meta!.SettingsVersion, Encoding.UTF8.GetString(result.Meta.Settings.Span)));

        // Both elements were valid only during their call.
        Assert.Equal(2, given.Count);
        Assert.All(given, settings => Assert.Throws<ObjectDisposedException>(() => settings.EnumerateObject()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewOutputs(bool allowed)
    {
        AssetId given = default;

        SourceImportResult result = Run(
            context =>
            {
                Assert.True(Double(context).IsSuccess);
                Result<AssetId> id = context.GetOutputId("page-1");
                if (!id.TryGetValue(out given))
                {
                    return id.Error;
                }

                context.AddOutput(new ImportOutput("page-1", AssetKind.Texture, new byte[1], []));
                return Result.Success;
            },
            request => request with { AllowNewOutputs = allowed });

        if (allowed)
        {
            Assert.Null(result.Error);
            Assert.Equal([string.Empty, "page-1"], result.Outputs.Select(o => o.Name));
            Assert.Equal([_entries[0], new AssetMetaEntry("page-1", given, AssetKind.Texture)], result.Meta!.Assets);
            Assert.True(result.MetaChanged);
        }
        else
        {
            Assert.Equal(new EngineError(ErrorKind.InvalidData, $"{SourcePath}: output 'page-1' has no id: run brutal-cook assets"), result.Error);
            Assert.Empty(result.Outputs);
            Assert.Equal(Canonical, Encoding.UTF8.GetString(result.Meta!.ToJson()));
            Assert.False(result.MetaChanged);
            Assert.Equal("BEC1011", Assert.Single(result.Diagnostics).Code);
        }
    }

    [Fact]
    public void DroppedOutput_LeavesTheSidecar()
    {
        Write(MetaPath, Sidecar("{}", AssetCompression.Brotli, _entries));

        SourceImportResult result = Run(context =>
        {
            Assert.Equal(_entries[0].Id, context.Id);
            context.AddOutput(new ImportOutput("run", AssetKind.Texture, default, []));
            return Double(context);
        });

        Assert.Null(result.Error);
        Assert.Equal([_entries[0], _entries[2]], result.Meta!.Assets);
        Assert.Equal(("double", AssetCompression.Brotli), (result.Meta.Importer, result.Meta.Compression));
        Assert.True(result.MetaChanged);
    }

    [Fact]
    public void MissingMainOutput_KeepsItsEntry()
    {
        Write(MetaPath, Sidecar("{}", entries: _entries));

        SourceImportResult result = Run(context =>
        {
            context.AddOutput(new ImportOutput("idle", AssetKind.Texture, default, []));
            return Result.Success;
        });

        // Only a new sidecar loses the entries that weren't produced, and a failed run has none.
        Assert.Equal(ErrorKind.InvalidData, result.Error?.Kind);
        Assert.Empty(result.Outputs);
        Assert.Equal(_entries, result.Meta!.Assets);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnreadSource_IsRecorded(bool exists)
    {
        if (!exists)
        {
            Assert.True(_mounts.Delete(VfsPath.Parse(SourcePath)).IsSuccess);
        }

        SourceImportResult result = Run(AddMain);

        Assert.Equal([SourcePath, MetaPath], result.Reads.Select(r => r.Path.ToString()));
        if (exists)
        {
            Assert.Null(result.Error);
            Assert.Equal((SourcePath, ImportReadKind.File, 3, "039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81"), Describe(result.Reads[0]));
            Assert.Single(result.Outputs);
        }
        else
        {
            Assert.Equal(new EngineError(ErrorKind.NotFound, $"{SourcePath}: No file exists at 'sprites/hero.png'."), result.Error);
            Assert.Equal((SourcePath, ImportReadKind.Absent, 0, string.Empty), Describe(result.Reads[0]));
            Assert.Empty(result.Outputs);
            Assert.Equal(_entries[..1], result.Meta!.Assets);
        }
    }

    /// <summary>
    /// Importers that return success without the source's bytes, or with more of them than <c>ReadSource</c> gives. The
    /// source has 3 bytes, <c>other.bin</c> has 8.
    /// </summary>
    [Theory]
    [InlineData("ignores it", 3, 8, null)]
    [InlineData("ignores it", 2, 8, "'res://sprites/hero.png' is too long: its length is at least 3, over the MaxSourceBytes of 2")]
    [InlineData("ignores it after other.bin", 3, 8, null)]
    [InlineData("reads it before and after other.bin", 2, 8, "'res://sprites/hero.png' is too long: its length is at least 3, over the MaxSourceBytes of 2")]
    [InlineData("reads it as a file", 2, 8, null)]
    [InlineData("lists it", 3, 8, "'res://sprites/hero.png' changed during the import")]
    public void UnreadSource_IsHeldToItsLimit(string importer, long maxSourceBytes, long maxReadBytes, string? error)
    {
        var source = VfsPath.Parse(SourcePath);
        var other = VfsPath.Parse("res://other.bin");
        Write("res://other.bin", new byte[8]);

        SourceImportResult result = Run(
            context =>
            {
                Assert.True(!importer.Contains("before", StringComparison.Ordinal) || context.ReadSource().IsFailure);
                if (importer.EndsWith("other.bin", StringComparison.Ordinal))
                {
                    Assert.True(context.ReadFile(other).IsSuccess);
                }

                Assert.True(!importer.Contains("before and after", StringComparison.Ordinal) || context.ReadSource().IsFailure);
                Assert.True(importer != "reads it as a file" || context.ReadFile(source).IsSuccess);
                if (importer == "lists it")
                {
                    Assert.True(context.ListDirectory(source).IsFailure);
                }

                return AddMain(context);
            },
            request => request with { Limits = new ImportLimits { MaxSourceBytes = maxSourceBytes, MaxReadBytes = maxReadBytes } });

        Assert.Equal(error, result.Error?.Message);
        ImportRead read = Assert.Single(result.Reads, r => r.Path == source);
        Assert.Equal(error is null, !read.Sha256.IsEmpty);
        Assert.Equal(error is null ? 1 : 0, result.Outputs.Count);
    }

    [Fact]
    public void SourceListedAsADirectory_IsNotRead()
    {
        Assert.True(_mounts.Delete(VfsPath.Parse(SourcePath)).IsSuccess);
        Write(SourcePath + "/layer", [1]);

        SourceImportResult result = Run(context =>
        {
            Assert.True(context.ListDirectory(context.SourcePath).IsSuccess);
            return AddMain(context);
        });

        Assert.Equal(new EngineError(ErrorKind.Unavailable, $"'{SourcePath}' changed during the import"), result.Error);
        Assert.Empty(result.Outputs);
    }

    [Theory]
    [InlineData(9, "over the MaxOutputBytes of 8")]
    [InlineData(8, "No file exists at 'sprites/hero.png'")]
    public void SeveralFailures_TheFirstStepCounts(int outputBytes, string message)
    {
        // The source is gone, and the settings fit a sidecar only as they are written here.
        Write(MetaPath, Sidecar($$"""{ "a": [{{string.Join(',', Enumerable.Repeat("1", 200_000))}}] }"""));
        Assert.True(_mounts.Delete(VfsPath.Parse(SourcePath)).IsSuccess);

        SourceImportResult result = Run(
            context =>
            {
                context.AddOutput(new ImportOutput(string.Empty, _mainKind, new byte[outputBytes], []));
                return Result.Success;
            },
            request => request with { Limits = new ImportLimits { MaxOutputBytes = 8 } },
            normalize: (settings, _) => new(Encoding.UTF8.GetBytes(settings.GetRawText())));

        Assert.Contains(message, result.Error?.Message, StringComparison.Ordinal);
        Assert.Equal("BEC0004", Assert.Single(result.Diagnostics).Code);
    }

    /// <summary>
    /// The importer is told a failure when it asks for the source's bytes, and returns success. That fails the run, unless
    /// it reads the source whole as well: before the failure, or after it.
    /// </summary>
    [Theory]
    [InlineData("missing", null, ErrorKind.NotFound, "res://sprites/hero.png: No file exists at 'sprites/hero.png'.")]
    [InlineData("too long", null, ErrorKind.InvalidData, "'res://sprites/hero.png' is too long: its length is at least 3, over the MaxSourceBytes of 2")]
    [InlineData("too long", "after", null, null)]
    [InlineData("broken once", null, ErrorKind.Io, "res://sprites/hero.png: a cable is loose")]
    [InlineData("broken once", "after", null, null)]
    [InlineData("locked", null, ErrorKind.Unavailable, "res://sprites/hero.png: another program has it")]
    [InlineData("locked", "after", null, null)]
    [InlineData("cancelled", null, ErrorKind.Cancelled, "'res://sprites/hero.png' wasn't read: the import was cancelled")]
    [InlineData("cancelled", "before", null, null)]
    [InlineData("no reads left", null, ErrorKind.InvalidData, "'res://sprites/hero.png' can't be read: the import has made the 1 reads that MaxReadFiles allows")]
    [InlineData("no reads left", "after", null, null)]
    [InlineData("no bytes left", null, ErrorKind.InvalidData, "'res://sprites/hero.png' is too long: its length is at least 1, over the 0 left of the MaxReadBytes of 8")]
    public void DroppedSourceFailure_FailsTheRun(string reason, string? readWhole, ErrorKind? kind, string? message)
    {
        using CancellationTokenSource cancellation = new();
        var source = VfsPath.Parse(SourcePath);
        Write("res://other.bin", new byte[8]);

        SourceImportResult result = Run(
            context =>
            {
                Assert.True(readWhole != "before" || context.ReadSource().IsSuccess);
                bool asFile = reason.StartsWith("no ", StringComparison.Ordinal);
                Assert.True(!asFile || context.ReadFile(VfsPath.Parse("res://other.bin")).IsSuccess);
                if (reason == "cancelled")
                {
                    cancellation.Cancel();
                }

                _files.OpenError = reason switch
                {
                    "missing" => new EngineError(ErrorKind.NotFound, "No file exists at 'sprites/hero.png'."),
                    "broken once" => new EngineError(ErrorKind.Io, "a cable is loose"),
                    "locked" => new EngineError(ErrorKind.Unavailable, "another program has it"),
                    _ => null,
                };
                Assert.True((asFile ? context.ReadFile(source) : context.ReadSource()).IsFailure);
                _files.OpenError = null;
                Assert.True(readWhole != "after" || (asFile ? context.ReadSource() : context.ReadFile(source)).IsSuccess);
                return AddMain(context);
            },
            request => request with
            {
                CancellationToken = cancellation.Token,
                Limits = new ImportLimits
                {
                    MaxSourceBytes = reason == "too long" ? 2 : 3,
                    MaxReadFiles = reason == "no reads left" ? 1 : 8,
                    MaxReadBytes = reason == "no bytes left" ? 8 : 64,
                },
            });

        Assert.Equal((kind, message), (result.Error?.Kind, result.Error?.Message));
        Assert.Equal(kind is null ? 1 : 0, result.Outputs.Count);
        Assert.Equal(kind is null, result.Reads.Any(r => r.Path == source && !r.Sha256.IsEmpty));
    }

    /// <summary>
    /// A source that is itself what another source's sidecar would be. Having it as one of them isn't having it as the other,
    /// although there is one record for both.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SourceReadAsASidecar_IsNotTheSameThing(bool isSourceDropped)
    {
        Write("res://a.meta", Encoding.UTF8.GetBytes(Canonical));
        Write("res://a.meta.meta", Encoding.UTF8.GetBytes(Canonical));

        SourceImportResult result = Run(
            context =>
            {
                _files.OpenError = new EngineError(ErrorKind.Io, "a cable is loose");
                Assert.True(isSourceDropped ? context.ReadSource().IsFailure : context.ResolveAsset(VfsPath.Parse("res://a")).IsFailure);
                _files.OpenError = null;
                Assert.True(isSourceDropped ? context.ResolveAsset(VfsPath.Parse("res://a")).IsSuccess : context.ReadSource().IsSuccess);
                return AddMain(context);
            },
            request => request with { MetaPath = VfsPath.Parse("res://a.meta.meta") });

        Assert.Equal(ErrorKind.Io, result.Error?.Kind);
        Assert.Equal([32, 32], result.Reads.Select(r => r.Sha256.Length));
    }

    /// <summary>A sidecar that is no use to the importer was read all the same, and the run reads the source itself.</summary>
    [Fact]
    public void FailuresOfOtherCalls_DontCount()
    {
        Write("res://a.meta", [1]);
        Write("res://a.meta.meta", Encoding.UTF8.GetBytes(Canonical));

        SourceImportResult result = Run(
            context =>
            {
                // The source is itself what another source's sidecar would be, but for its contents.
                Assert.True(context.ResolveAsset(VfsPath.Parse("res://a")).IsFailure);
                return AddMain(context);
            },
            request => request with { MetaPath = VfsPath.Parse("res://a.meta.meta") });

        Assert.Null(result.Error);
        Assert.Equal((32, 32), (result.Reads[0].Sha256.Length, result.Reads[1].Sha256.Length));
    }

    /// <summary>
    /// Every step that can fail. The importer reads its source, reports a warning, and then fails or not. The sidecar's
    /// layout and assets aren't what a run would write.
    /// </summary>
    [Theory]
    [InlineData("missing sidecar", ErrorKind.NotFound, "res://sprites/hero.png.meta: No file exists at 'sprites/hero.png.meta'.", "BEC1001", 0, 0)]
    [InlineData("unreadable sidecar", ErrorKind.Io, "res://sprites/hero.png.meta: a cable is loose", "BEC0004", 0, 0)]
    [InlineData("breaking sidecar", ErrorKind.Io, "'res://sprites/hero.png.meta' can't be read: a cable is loose", "BEC0004", 0, 0)]
    [InlineData("damaged sidecar", ErrorKind.InvalidData, "res://sprites/hero.png.meta: entry 4 of the pack is damaged", "BEC0004", 0, 0)]
    [InlineData("long sidecar", ErrorKind.InvalidData, "res://sprites/hero.png.meta: the sidecar is longer than the limit of 1048576 bytes", "BEC1002", 0, 0)]
    [InlineData("malformed", ErrorKind.InvalidData, "res://sprites/hero.png.meta: malformed JSON (line 2, column 3)", "BEC1002", 2, 3)]
    [InlineData("newer version", ErrorKind.Unsupported, "res://sprites/hero.png.meta: version 2 is newer than this reader (line 1, column 12)", "BEC1006", 1, 12)]
    [InlineData("unknown importer", ErrorKind.Unsupported, "res://sprites/hero.png.meta: the importer 'double' isn't registered; registered are 'alpha', 'zeta'", "BEC1004", 0, 0)]
    [InlineData("no importers", ErrorKind.Unsupported, "res://sprites/hero.png.meta: the importer 'double' isn't registered; no importer is", "BEC1004", 0, 0)]
    [InlineData("newer settings", ErrorKind.Unsupported, "res://sprites/hero.png.meta: settingsVersion 4 is newer than the 3 of the importer 'double'", "BEC1006", 0, 0)]
    [InlineData("failed normalisation", ErrorKind.InvalidData, "res://sprites/hero.png: size is wrong", "BEC0004", 0, 0)]
    [InlineData("invalid normalisation", ErrorKind.Unspecified, "res://sprites/hero.png.meta: the importer 'double' gave settings that a sidecar can't have: settings must be an object, found an array (line 1, column 1)", "BEC0004", 0, 0)]
    [InlineData("repeated setting", ErrorKind.Unspecified, "res://sprites/hero.png.meta: the importer 'double' gave settings that a sidecar can't have: a (Parameter 'settings') b appears more than once (line 1, column 62)", "BEC0004", 0, 0)]
    [InlineData("failed import", ErrorKind.Unsupported, "res://sprites/hero.png: no layers", "BEC0004", 0, 0)]
    [InlineData("failed import, silent", ErrorKind.Unsupported, "res://sprites/hero.png: it failed without a message", "BEC0004", 0, 0)]
    [InlineData("failed import, named", ErrorKind.Unsupported, "layer 2 of 'res://sprites/hero.png' is broken", "BEC0004", 0, 0)]
    [InlineData("failed import, long output", ErrorKind.Unsupported, "res://sprites/hero.png: no layers", "BEC0004", 0, 0)]
    [InlineData("long output", ErrorKind.InvalidData, "res://sprites/hero.png: the main output is too long: it has 9 bytes, over the MaxOutputBytes of 8", "BEC0004", 0, 0)]
    [InlineData("long new sidecar", ErrorKind.InvalidData, "res://sprites/hero.png.meta: The sidecar can't be written: the sidecar is ", "BEC1002", 0, 0)]
    public void Failures_KeepReadsAndDiagnostics(string cause, ErrorKind kind, string message, string code, int line, int column)
    {
        string layers = $$"""{ "a": [{{string.Join(',', Enumerable.Repeat("1", 200_000))}}] }""";
        byte[] sidecar = cause switch
        {
            "long sidecar" => new byte[(1024 * 1024) + 1],
            "malformed" => "{\n  !}"u8.ToArray(),
            "newer version" => """{"version":2}"""u8.ToArray(),
            _ => Sidecar(cause == "long new sidecar" ? layers : """{ "size" : 4 }""", AssetCompression.Brotli, _entries, settingsVersion: cause == "newer settings" ? 4 : 3),
        };
        Write(MetaPath, sidecar);
        if (cause == "missing sidecar")
        {
            Assert.True(_mounts.Delete(VfsPath.Parse(MetaPath)).IsSuccess);
        }

        _files.OpenError = cause switch
        {
            "unreadable sidecar" => new EngineError(ErrorKind.Io, "a cable is loose", 5),
            "damaged sidecar" => new EngineError(ErrorKind.InvalidData, "entry 4 of the pack is damaged"),
            _ => null,
        };
        _files.ReadError = cause == "breaking sidecar" ? new IOException("a cable is loose", 5) : null;
        SourceImportResult result = Run(
            context =>
            {
                Assert.True(context.ReadSource().IsSuccess);
                context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "BEC2001", Message = "an empty layer", Line = 7 });
                context.AddOutput(new ImportOutput(string.Empty, _mainKind, new byte[cause.EndsWith("long output", StringComparison.Ordinal) ? 9 : 8], []));
                return cause switch
                {
                    "failed import" or "failed import, long output" => new EngineError(ErrorKind.Unsupported, "no layers", 6),
                    "failed import, silent" => new EngineError(ErrorKind.Unsupported, string.Empty),
                    "failed import, named" => new EngineError(ErrorKind.Unsupported, $"layer 2 of '{SourcePath}' is broken"),
                    _ => Result.Success,
                };
            },
            request => request with
            {
                Limits = new ImportLimits { MaxOutputBytes = 8 },
                Registry = cause switch
                {
                    "unknown importer" => Registry(new TestImporter("zeta", ".z"), new TestImporter("alpha", ".a")),
                    "no importers" => Registry(),
                    _ => request.Registry,
                },
            },
            settingsVersion: 3,
            normalize: (settings, _) => cause switch
            {
                "failed normalisation" => new EngineError(ErrorKind.InvalidData, "size is wrong"),
                "invalid normalisation" => (ReadOnlyMemory<byte>)"[]"u8.ToArray(),
                "repeated setting" => (ReadOnlyMemory<byte>)"""{"a (Parameter 'settings') b":1,"a (Parameter 'settings') b":2}"""u8.ToArray(),
                _ => new Result<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(settings.GetRawText())),
            });

        EngineError error = Assert.NotNull(result.Error);
        Assert.Equal((kind, cause switch { "unreadable sidecar" or "breaking sidecar" => 5, "failed import" or "failed import, long output" => 6, _ => 0 }), (error.Kind, error.NativeCode));
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        Assert.True(cause == "long new sidecar" || error.Message.Length == message.Length, error.Message);
        Assert.Empty(result.Outputs);
        Assert.False(result.MetaChanged);
        bool isImported = cause.StartsWith("failed import", StringComparison.Ordinal) || cause is "long output" or "long new sidecar";
        Assert.Equal(isImported ? 1 : 0, _imported);

        // The sidecar as it was read, or none; and what was read until then.
        bool isParsed = cause is not ("missing sidecar" or "unreadable sidecar" or "breaking sidecar" or "damaged sidecar" or "long sidecar" or "malformed" or "newer version");
        Assert.Equal(isParsed, result.Meta is { Compression: AssetCompression.Brotli, Assets.Count: 3, SettingsVersion: >= 3 });
        Assert.Equal(isParsed, result.Meta is not null);
        Assert.Equal(
            cause is "unreadable sidecar" or "breaking sidecar" or "damaged sidecar" ? [] : isImported ? [SourcePath, MetaPath] : [MetaPath],
            result.Reads.Select(r => r.Path.ToString()));

        // What the importer reported comes first. Behind it is one error, for the file that the run's error is about.
        ImportDiagnostic[] reported = [.. result.Diagnostics];
        if (isImported)
        {
            Assert.Equal(("BEC2001", 7, (VfsPath?)null), (reported[0].Code, reported[0].Line, reported[0].File));
        }

        Assert.Equal(isImported ? 2 : 1, reported.Length);
        ImportDiagnostic own = reported[^1];
        string file = !isParsed || message.StartsWith(MetaPath, StringComparison.Ordinal) ? MetaPath : SourcePath;
        Assert.Equal((DiagnosticSeverity.Error, code, line, column, file), (own.Severity, own.Code, own.Line, own.Column, own.File.ToString()));
        string text = line == 0 ? error.Message : error.Message[..error.Message.LastIndexOf(" (line", StringComparison.Ordinal)];
        Assert.Equal(text.StartsWith($"{file}: ", StringComparison.Ordinal) ? text[(file.Length + 2)..] : text, own.Message);
    }

    /// <summary>The ids are what the importers declared when they were added, in ordinal order, whatever they would say now.</summary>
    [Fact]
    public void UnknownImporter_AsksNobody()
    {
        TestImporter[] importers = [Once("zeta"), Once("alpha"), Once("alpha-2")];
        ImporterRegistry registry = Registry(importers);

        SourceImportResult result = Run(Double, request => request with { Registry = registry });

        Assert.Equal("the importer 'double' isn't registered; registered are 'alpha', 'alpha-2', 'zeta'", Assert.Single(result.Diagnostics).Message);
        Assert.All(importers, importer => Assert.Equal(1, importer.InfoReads));

        static TestImporter Once(string id)
        {
            bool isRead = false;
            return new TestImporter(() =>
            {
                Assert.False(isRead, "The declaration is read once, when the importer is added.");
                isRead = true;
                return TestImporter.Declare(id, [$".{id}"]);
            });
        }
    }

    [Fact]
    public void OwnDiagnostics_AreNeverDropped()
    {
        // Compact, the settings fit a sidecar; one number to a line, they don't.
        Write(MetaPath, Sidecar($$"""{ "a": [{{string.Join(',', Enumerable.Repeat("1", 200_000))}}] }"""));

        SourceImportResult result = Run(
            context =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC2001", Message = $"number {i}" });
                }

                return Double(context);
            },
            normalize: (settings, _) => new(Encoding.UTF8.GetBytes(settings.GetRawText())));

        Assert.Equal(ErrorKind.InvalidData, result.Error?.Kind);
        Assert.Equal(1001, result.Diagnostics.Count);
        Assert.Equal(("number 999", "BEC1002"), (result.Diagnostics[999].Message, result.Diagnostics[1000].Code));
    }

    [Fact]
    public void CancelledToken_StopsBeforeTheImporter()
    {
        SourceImportResult result = Run(Double, request => request with { CancellationToken = new CancellationToken(canceled: true) });

        Assert.Equal(new EngineError(ErrorKind.Cancelled, $"'{SourcePath}' wasn't imported: the import was cancelled"), result.Error);
        ImportDiagnostic added = Assert.Single(result.Diagnostics);
        Assert.Equal((DiagnosticSeverity.Error, "BEC0004", result.Error?.Message, SourcePath), (added.Severity, added.Code, added.Message, added.File.ToString()));
        Assert.Equal((0, 0), (_normalized, _imported));
        Assert.Equal([MetaPath], result.Reads.Select(r => r.Path.ToString()));
        Assert.Equal(_entries[..1], result.Meta!.Assets);
    }

    [Fact]
    public void CancelledWhileNormalizingFails_TheImportersFailureCounts()
    {
        using CancellationTokenSource source = new();

        SourceImportResult result = Run(
            Double,
            request => request with { CancellationToken = source.Token },
            normalize: (_, _) =>
            {
                source.Cancel();
                return new EngineError(ErrorKind.InvalidData, "size is wrong");
            });

        Assert.Equal(new EngineError(ErrorKind.InvalidData, $"{SourcePath}: size is wrong"), result.Error);
        Assert.Equal((1, 0), (_normalized, _imported));
    }

    [Fact]
    public void CancelledToken_AnEarlierStepsFailureCounts()
    {
        SourceImportResult result = Run(Double, request => request with { CancellationToken = new CancellationToken(canceled: true), Registry = Registry() });

        Assert.Equal(ErrorKind.Unsupported, result.Error?.Kind);
        Assert.Equal("BEC1004", Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TokenCancelledInTheImporter(bool whileNormalizing)
    {
        using CancellationTokenSource source = new();

        SourceImportResult result = Run(
            context =>
            {
                source.Cancel();
                return AddMain(context);
            },
            request => request with { CancellationToken = source.Token },
            normalize: (_, _) =>
            {
                if (whileNormalizing)
                {
                    source.Cancel();
                }

                return new("{}"u8.ToArray());
            });

        // An import that has finished counts, although its source is read only now.
        Assert.Equal(whileNormalizing ? ErrorKind.Cancelled : null, result.Error?.Kind);
        Assert.Equal((1, whileNormalizing ? 0 : 1), (_normalized, _imported));
        Assert.Equal(whileNormalizing ? 0 : 1, result.Outputs.Count);
        Assert.Equal(whileNormalizing ? 1 : 2, result.Reads.Count);
    }

    [Fact]
    public void FileSystemException_ReachesTheCaller()
    {
        TimeoutException thrown = new();

        // While the run reads a source that its importer ignored, and then while it reads the sidecar.
        Assert.Same(thrown, Assert.Throws<TimeoutException>(() => Run(context =>
        {
            _files.OpenException = thrown;
            return AddMain(context);
        })));
        Assert.Same(thrown, Assert.Throws<TimeoutException>(() => Run(Double)));
        Assert.Equal((1, 1), (_normalized, _imported));
        Assert.Equal(0, _files.OpenStreams);
    }

    [Fact]
    public void ParallelRuns_AreIdentical()
    {
        InMemoryFileSystem files = new();
        Assert.True(files.WriteAllBytes("hero.png", [.. Enumerable.Range(0, 100_000).Select(i => (byte)i)]).IsSuccess);
        Assert.True(files.WriteAllBytes("hero.png.meta", Sidecar("""{ "b": [1, 2], "a": "x" }""", entries: _entries)).IsSuccess);
        VirtualFileSystem mounts = new();
        mounts.Mount("res", files);
        TestImporter importer = new("double", ".png")
        {
            Normalizing = (settings, _) => new(Encoding.UTF8.GetBytes(settings.GetRawText())),
            Importing = context =>
            {
                context.AddOutput(new ImportOutput("idle", AssetKind.Texture, Encoding.UTF8.GetBytes(context.Settings.GetRawText()), [context.Id]));
                return Double(context);
            },
        };
        SourceImportRequest request = new() { Files = mounts, MetaPath = VfsPath.Parse("res://hero.png.meta"), Registry = Registry(importer) };
        ConcurrentQueue<string> results = [];
        ConcurrentQueue<Exception> failures = [];
        using Barrier start = new(8);

        Thread[] threads =
        [
            .. Enumerable.Range(0, 8).Select(_ => new Thread(() =>
            {
                try
                {
                    for (int round = 0; round < 25; round++)
                    {
                        Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30)));
                        results.Enqueue(Hash(Text(SourceImport.Run(request))));
                    }
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                }
            })),
        ];
        Assert.All(threads, thread => thread.Start());
        Assert.All(threads, thread => Assert.True(thread.Join(TimeSpan.FromSeconds(60))));

        Assert.Empty(failures);
        Assert.Equal(200, results.Count);
        string alone = Text(SourceImport.Run(request));
        Assert.Contains("idle", alone, StringComparison.Ordinal);
        Assert.Equal([Hash(alone)], results.Distinct());

        // A text has 400,000 characters.
        static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        static string Text(SourceImportResult result) => string.Join('\n',
        [
            $"{result.Error} {result.MetaChanged} {result.Diagnostics.Count}",
            Encoding.UTF8.GetString(result.Meta!.ToJson()),
            .. result.Outputs.Select(o => $"{o.Name} {o.Kind} {string.Join(',', o.Dependencies)} {Convert.ToHexString(o.Data.Span)}"),
            .. result.Reads.Select(r => $"{Describe(r)}"),
        ]);
    }

    [Theory]
    [InlineData("request", "request", "")]
    [InlineData("files", "request", "Files is null")]
    [InlineData("registry", "request", "Registry is null")]
    [InlineData("limits", "request", "Limits is null")]
    [InlineData("not frozen", "request", "Registry isn't frozen")]
    [InlineData("broken limits", "MaxReadFiles", "")]
    [InlineData("no path", "request", "MetaPath is ''")]
    [InlineData("res://", "request", "MetaPath is 'res://'")]
    [InlineData("res://hero.png", "request", "MetaPath is 'res://hero.png'")]
    [InlineData("res://hero.png.META", "request", "MetaPath is 'res://hero.png.META'")]
    [InlineData("res://.meta", "request", "MetaPath is 'res://.meta'")]
    [InlineData("res://deep/.meta", "request", "MetaPath is 'res://deep/.meta'")]
    [InlineData("res://hero..meta", "request", "MetaPath is 'res://hero..meta'")]
    [InlineData("user://hero.png.meta", "request", "MetaPath is 'user://hero.png.meta'")]
    public void Misuse_Throws(string mistake, string parameter, string message)
    {
        _mounts.Mount("user", _files);

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() => Run(Double, request => mistake switch
        {
            "request" => null!,
            "files" => request with { Files = null! },
            "registry" => request with { Registry = null! },
            "limits" => request with { Limits = null! },
            "not frozen" => request with { Registry = new ImporterRegistry() },
            "broken limits" => request with { Limits = new ImportLimits { MaxReadFiles = 0 } },
            _ => request with { MetaPath = mistake == "no path" ? default : VfsPath.Parse(mistake) },
        }));

        Assert.Equal(parameter, thrown.ParamName);
        Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
        Assert.Equal(0, _files.Opens);
    }

    [Fact]
    public void ShortestSource_IsImported()
    {
        Write("res://a", [1]);
        Write("res://a.meta", Encoding.UTF8.GetBytes(Canonical));

        SourceImportResult result = Run(Double, request => request with { MetaPath = VfsPath.Parse("res://a.meta") });

        Assert.Null(result.Error);
        Assert.Equal(["res://a", "res://a.meta"], result.Reads.Select(r => r.Path.ToString()));
    }

    /// <summary>Imports a source into its bytes, twice over.</summary>
    private static Result Double(ImportContext context)
    {
        Result<ReadOnlyMemory<byte>> read = context.ReadSource();
        if (!read.TryGetValue(out ReadOnlyMemory<byte> bytes))
        {
            return read.Error;
        }

        context.AddOutput(new ImportOutput(string.Empty, _mainKind, (byte[])[.. bytes.Span, .. bytes.Span], []));
        return Result.Success;
    }

    /// <summary>Adds a main output without reading anything.</summary>
    private static Result AddMain(ImportContext context)
    {
        context.AddOutput(new ImportOutput(string.Empty, _mainKind, new byte[1], []));
        return Result.Success;
    }

    private static (string Path, ImportReadKind Kind, long Length, string Sha256) Describe(ImportRead read) =>
        (read.Path.ToString(), read.Kind, read.Length, Convert.ToHexStringLower(read.Sha256.Span));

    /// <summary>A sidecar with the settings as they are given, so not in the canonical form.</summary>
    private static byte[] Sidecar(string settings, AssetCompression compression = AssetCompression.Auto, AssetMetaEntry[]? entries = null, int settingsVersion = 1)
    {
        IEnumerable<string> assets = (entries ?? _entries[..1]).Select(e => $$"""{ "name": "{{e.Name}}", "id": "{{e.Id}}", "kind": "{{e.Kind}}" }""");
        string text = $$"""
            {
              "version": 1, "importer": "double", "settingsVersion": {{settingsVersion}}, "settings": {{settings}},
              "compression": "{{compression.ToString().ToLowerInvariant()}}", "assets": [{{string.Join(", ", assets)}}]
            }
            """;
        return Encoding.UTF8.GetBytes(text);
    }

    private static ImporterRegistry Registry(params TestImporter[] importers)
    {
        ImporterRegistry registry = new();
        Assert.All(importers, registry.Add);
        registry.Freeze();
        return registry;
    }

    private void Write(string path, byte[] contents) => Assert.True(_mounts.WriteAllBytes(VfsPath.Parse(path), contents).IsSuccess);

    /// <summary>Runs an import of the source with an importer that does what it is given.</summary>
    private SourceImportResult Run(
        Func<ImportContext, Result> import,
        Func<SourceImportRequest, SourceImportRequest>? change = null,
        int settingsVersion = 1,
        Func<JsonElement, int, Result<ReadOnlyMemory<byte>>>? normalize = null)
    {
        TestImporter importer = new(TestImporter.Declare("double", [".png"]) with { SettingsVersion = settingsVersion })
        {
            Normalizing = (settings, version) =>
            {
                _normalized++;
                return normalize is null ? new("{}"u8.ToArray()) : normalize(settings, version);
            },
            Importing = context =>
            {
                _imported++;
                return import(context);
            },
        };
        SourceImportRequest request = new() { Files = _mounts, MetaPath = VfsPath.Parse(MetaPath), Registry = Registry(importer) };
        SourceImportResult result = SourceImport.Run(change is null ? request : change(request));
        importer.ThrowIfAnAssertFailed();
        return result;
    }
}
