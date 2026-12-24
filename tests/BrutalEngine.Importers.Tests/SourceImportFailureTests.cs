using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>
/// What an importer can do wrong in one import, and what the run makes of it (docs/design/asset-pipeline.md, section 2).
/// </summary>
public sealed class SourceImportFailureTests
{
    private const string SourcePath = "res://sprites/hero.png";
    private const string MetaPath = SourcePath + ".meta";

    private static readonly AssetKind _mainKind = AssetKind.FromCode("test");

    private static readonly AssetMetaEntry _main = new(string.Empty, AssetId.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), _mainKind);
    private static readonly AssetMetaEntry _idle = new("idle", AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), AssetKind.Texture);
    private static readonly AssetMetaEntry _run = new("run", AssetId.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301"), AssetKind.Texture);

    private readonly TestFileSystem _files = new();
    private readonly VirtualFileSystem _mounts = new();

    public SourceImportFailureTests()
    {
        _mounts.Mount("res", _files);
        Write(SourcePath, [1, 2, 3]);
        WriteSidecar("{}", _main, _idle, _run);
    }

    [Theory]
    [InlineData("no outputs", "BEC0004", SourcePath, "the main output is missing: the importer returned success without adding it")]
    [InlineData("no main output", "BEC0004", SourcePath, "the main output is missing: the importer returned success without adding it")]
    [InlineData("kind", "BEC1007", MetaPath, "output 'idle' has the kind FONT, and the sidecar lists it as TXTR")]
    [InlineData("main kind", "BEC1007", MetaPath, "the main output has the kind test, and the sidecar lists it as TXTR")]
    [InlineData("default dependency", "BEC0004", SourcePath, "output 'idle' depends on the default id, which no asset has")]
    [InlineData("own dependency", "BEC0004", SourcePath, "output 'idle' depends on itself")]
    [InlineData("own dependency of the main output", "BEC0004", SourcePath, "the main output depends on itself")]
    [InlineData("own dependency of a new output", "BEC0004", SourcePath, "output 'page' depends on itself")]
    [InlineData("repeated dependency", "BEC0004", SourcePath, "output 'idle' lists the dependency 3f2504e0-4f89-41d3-9a0c-0305e82c3301 more than once")]
    public void OutputRules(string broken, string code, string file, string message)
    {
        if (broken == "main kind")
        {
            WriteSidecar("{}", _main with { Kind = AssetKind.Texture });
        }

        SourceImportResult result = Run(
            context =>
            {
                if (broken is not ("no outputs" or "no main output"))
                {
                    context.AddOutput(Output(_main, broken == "own dependency of the main output" ? [_idle.Id, _main.Id] : []));
                }

                if (broken == "own dependency of a new output")
                {
                    context.AddOutput(new ImportOutput("page", AssetKind.Texture, default, [context.GetOutputId("page").Value]));
                }

                if (broken != "no outputs" && broken != "main kind")
                {
                    AssetId[] dependencies = broken switch
                    {
                        "default dependency" => [_main.Id, default],
                        "own dependency" => [_run.Id, _idle.Id],
                        "repeated dependency" => [_run.Id, _main.Id, _run.Id],
                        _ => [],
                    };
                    context.AddOutput(Output(_idle, dependencies) with { Kind = broken == "kind" ? AssetKind.FromCode("FONT") : AssetKind.Texture });
                }

                return Result.Success;
            },
            request => request with { AllowNewOutputs = true });

        AssertFailed(result, ErrorKind.InvalidData, $"{file}: {message}");
        Assert.Equal((code, message, file), Describe(Assert.Single(result.Diagnostics)));
    }

    [Fact]
    public void TwoBrokenRules_BothReported()
    {
        SourceImportResult result = Run(context =>
        {
            context.AddOutput(Output(_run, [default, _run.Id, _main.Id, default, _main.Id, _main.Id]) with { Kind = AssetKind.FromCode("FONT") });
            context.AddOutput(Output(_idle, [_idle.Id]) with { Kind = AssetKind.FromCode("FONT") });
            return Result.Success;
        });

        // In the order of the rules, then of the names, and each once for an output however often it is broken.
        AssertFailed(result, ErrorKind.InvalidData, $"{SourcePath}: the main output is missing: the importer returned success without adding it");
        Assert.Equal(
            [
                ("BEC0004", "the main output is missing: the importer returned success without adding it", SourcePath),
                ("BEC1007", "output 'idle' has the kind FONT, and the sidecar lists it as TXTR", MetaPath),
                ("BEC1007", "output 'run' has the kind FONT, and the sidecar lists it as TXTR", MetaPath),
                ("BEC0004", "output 'idle' depends on itself", SourcePath),
                ("BEC0004", "output 'run' depends on the default id, which no asset has", SourcePath),
                ("BEC0004", "output 'run' depends on itself", SourcePath),
                ("BEC0004", $"output 'run' lists the dependency {_main.Id} more than once", SourcePath),
            ],
            result.Diagnostics.Select(Describe));
    }

    [Fact]
    public void SiblingDependency_Passes()
    {
        SourceImportResult result = Run(context =>
        {
            context.AddOutput(Output(_main, [_idle.Id, _run.Id]));
            context.AddOutput(Output(_idle, [_main.Id]));
            context.AddOutput(Output(_run, [_main.Id, _idle.Id]));
            return Result.Success;
        });

        Assert.Null(result.Error);
        Assert.Equal([2, 1, 2], result.Outputs.Select(o => o.Dependencies.Count));
        Assert.Empty(result.Diagnostics);
    }

    /// <summary>What a reported problem does to an import whose importer returns success.</summary>
    [Theory]
    [InlineData("a warning", null)]
    [InlineData("an error", "layer 2 is broken")]
    [InlineData("two errors", "layer 2 is broken")]
    [InlineData("an error after 1,000 warnings", "layer 2 is broken")]
    [InlineData("an output without an id", "output 'page' has no id: run brutal-cook assets")]
    public void ReportedErrors_FailTheRun(string reported, string? message)
    {
        ImportDiagnostic warning = new() { Severity = DiagnosticSeverity.Warning, Code = "BEC2001", Message = "layer 1 is empty" };
        ImportDiagnostic error = new() { Severity = DiagnosticSeverity.Error, Code = "Level7", Message = "layer 2 is broken", Line = 4, Column = 2 };

        SourceImportResult result = Run(context =>
        {
            Assert.All(Enumerable.Repeat(warning, reported.EndsWith("warnings", StringComparison.Ordinal) ? 1000 : 1), context.Report);
            if (reported.Contains("error", StringComparison.Ordinal))
            {
                context.Report(error);
            }

            if (reported == "two errors")
            {
                context.Report(error with { Message = "layer 3 is broken" });
            }

            Assert.True(reported != "an output without an id" || context.GetOutputId("page").IsFailure);
            return AddMain(context);
        });

        if (message is null)
        {
            Assert.Null(result.Error);
            Assert.Equal(warning, Assert.Single(result.Diagnostics));
            return;
        }

        // The error is there as it was reported, behind the warnings before it, and nothing is added to it.
        AssertFailed(result, ErrorKind.InvalidData, $"{SourcePath}: {message}");
        Assert.All(result.Diagnostics.Take(reported.EndsWith("warnings", StringComparison.Ordinal) ? 1000 : 1), d => Assert.Equal(warning, d));
        ImportDiagnostic[] errors = [.. result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)];
        Assert.Equal(reported == "two errors" ? 2 : 1, errors.Length);
        Assert.Equal(message, errors[0].Message);
        Assert.Equal(errors[^1], result.Diagnostics[^1]);
        Assert.True(reported == "an output without an id" || errors[0] == error);
    }

    /// <summary>Everything goes wrong from one cause on. The first is the error, in the order of the rows.</summary>
    [Theory]
    [InlineData(0, ErrorKind.Unsupported, "res://sprites/hero.png: no layers")]
    [InlineData(1, ErrorKind.InvalidData, "res://sprites/hero.png: layer 2 is broken")]
    [InlineData(2, ErrorKind.InvalidData, "res://sprites/hero.png: output 'idle' is too long: it has 9 bytes, over the MaxOutputBytes of 8")]
    [InlineData(3, ErrorKind.Io, "res://sprites/hero.png: a cable is loose")]
    [InlineData(4, ErrorKind.Unavailable, "res://sprites/hero.png: res://other.bin: another program has it")]
    [InlineData(5, ErrorKind.InvalidData, "res://sprites/hero.png: the main output is missing: the importer returned success without adding it")]
    [InlineData(6, ErrorKind.InvalidData, "res://sprites/hero.png.meta: The sidecar can't be written: ")]
    public void SeveralFailures_InOrder(int first, ErrorKind kind, string message)
    {
        // The settings fit a sidecar only as they are written here.
        WriteSidecar($$"""{ "a": [{{string.Join(',', Enumerable.Repeat("1", 200_000))}}] }""", _main, _idle);

        SourceImportResult result = Run(
            context =>
            {
                if (first <= 1)
                {
                    context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC2001", Message = "layer 2 is broken" });
                }

                context.AddOutput(Output(_idle, []) with { Data = new byte[first <= 2 ? 9 : 8] });
                _files.OpenError = first <= 3 ? new EngineError(ErrorKind.Io, "a cable is loose") : null;
                Assert.Equal(first > 3, context.ReadSource().IsSuccess);
                _files.OpenError = first <= 4 ? new EngineError(ErrorKind.Unavailable, "another program has it") : null;
                _ = context.ReadFile(VfsPath.Parse("res://other.bin"));
                _files.OpenError = null;
                if (first > 5)
                {
                    context.AddOutput(Output(_main, []));
                }

                return first == 0 ? new EngineError(ErrorKind.Unsupported, "no layers") : Result.Success;
            },
            request => request with { Limits = new ImportLimits { MaxOutputBytes = 8 } },
            normalize: settings => new(Encoding.UTF8.GetBytes(settings.GetRawText())));

        EngineError error = Assert.NotNull(result.Error);
        Assert.Equal(kind, error.Kind);
        Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Outputs);
        Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>An importer reports many infos, from a certain one on warnings, and perhaps one error among them.</summary>
    [Theory]
    [InlineData(1002, 1, 0, null, 2)]
    [InlineData(1001, 1, 0, "no layers", 1)]
    [InlineData(1001, 1001, 0, null, 0)]
    [InlineData(1004, 1003, 0, null, 3)]
    [InlineData(1005, 1002, 1004, null, 3)]
    [InlineData(1005, 1004, 1002, null, 3)]
    [InlineData(1003, 1000, 0, null, 3)]
    public void DroppedDiagnostics_AreCounted(int count, int firstWarning, int error, string? failure, int dropped)
    {
        SourceImportResult result = Run(context =>
        {
            for (int i = 1; i <= count; i++)
            {
                DiagnosticSeverity severity = i == error ? DiagnosticSeverity.Error : i >= firstWarning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Info;
                context.Report(new ImportDiagnostic { Severity = severity, Code = "BEC2001", Message = $"number {i}" });
            }

            return failure is null ? AddMain(context) : new EngineError(ErrorKind.Unsupported, failure);
        });

        // The first 1,000, and in their places behind them the first warning and the first error.
        int[] kept = [.. Enumerable.Range(1, count).Where(i => i <= 1000 || i == firstWarning || i == error)];
        Assert.Equal(dropped, count - kept.Length);
        Assert.Equal(kept.Select(i => $"number {i}"), result.Diagnostics.Take(kept.Length).Select(d => d.Message));
        Assert.Equal(failure is null && error == 0, result.Error is null);

        // The count is the last line, also behind the error that the run adds.
        ImportDiagnostic[] own = [.. result.Diagnostics.Skip(kept.Length)];
        Assert.Equal(failure is null ? [] : [("BEC0004", failure, SourcePath)], own.SkipLast(dropped == 0 ? 0 : 1).Select(Describe));
        if (dropped == 0)
        {
            return;
        }

        Assert.Equal(
            new ImportDiagnostic
            {
                Severity = DiagnosticSeverity.Info,
                Code = "BEC0004",
                Message = $"not listed: {dropped} more that the import reported",
                File = VfsPath.Parse(SourcePath),
            },
            own[^1]);
    }

    [Fact]
    public void DroppedDiagnostics_AreCountedAfterAnException()
    {
        SourceImportResult result = Run(context =>
        {
            for (int i = 1; i <= 1002; i++)
            {
                context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Warning, Code = "BEC2001", Message = $"number {i}" });
            }

            throw new TimeoutException("too slow");
        });

        Assert.Equal(1002, result.Diagnostics.Count);
        Assert.Equal("BEC0002", result.Diagnostics[1000].Code);
        Assert.Equal("not listed: 2 more that the import reported", result.Diagnostics[1001].Message);
    }

    /// <summary>An importer that throws from one of its two methods, in the middle of what it does.</summary>
    [Theory]
    [InlineData("normalize", "timeout", ErrorKind.Unspecified, "System.TimeoutException: too slow")]
    [InlineData("import", "timeout", ErrorKind.Unspecified, "System.TimeoutException: too slow")]
    [InlineData("normalize", "memory", ErrorKind.OutOfMemory, "System.InsufficientMemoryException: too big")]
    [InlineData("import", "memory", ErrorKind.OutOfMemory, "System.InsufficientMemoryException: too big")]
    [InlineData("import", "no message", ErrorKind.Unspecified, "BrutalEngine.Importers.Tests.SourceImportFailureTests+OddException")]
    [InlineData("import", "null message", ErrorKind.Unspecified, "BrutalEngine.Importers.Tests.SourceImportFailureTests+OddException")]
    [InlineData("normalize", "throwing message", ErrorKind.Unspecified, "BrutalEngine.Importers.Tests.SourceImportFailureTests+OddException")]
    [InlineData("import", "after an error", ErrorKind.Unspecified, "System.TimeoutException: too slow")]
    [InlineData("import", "misuse", ErrorKind.Unspecified, "System.ArgumentException: Can't add the main output: it has been added already. (Parameter 'output')")]
    [InlineData("import", "file system", ErrorKind.Unspecified, "System.TimeoutException: too slow")]
    public void ThrowingImporter(string method, string thrown, ErrorKind kind, string text)
    {
        Exception exception = thrown switch
        {
            "memory" => new InsufficientMemoryException("too big"), // An OutOfMemoryException that code may throw.
            "no message" => new OddException(() => string.Empty),
            "null message" => new OddException(() => null!),
            "throwing message" => new OddException(() => throw new InvalidOperationException()),
            _ => new TimeoutException("too slow"),
        };
        ImportDiagnostic reported = new()
        {
            Severity = thrown == "after an error" ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning,
            Code = "BEC2001",
            Message = "layer 2 is broken",
        };

        SourceImportResult result = Run(
            context =>
            {
                Assert.True(context.ReadSource().IsSuccess);
                context.Report(reported);
                context.AddOutput(Output(_main, []));
                if (thrown == "misuse")
                {
                    context.AddOutput(Output(_main, []));
                }

                _files.OpenException = thrown == "file system" ? exception : null;
                _ = context.ReadSource();
                throw exception;
            },
            normalize: _ => method == "normalize" ? throw exception : new("{}"u8.ToArray()));

        // What was read and reported until then is kept, and the outputs aren't.
        string message = $"the importer 'broken' threw {text}";
        AssertFailed(result, kind, $"{SourcePath}: {message}");
        Assert.Equal(method == "import" ? [SourcePath, MetaPath] : [MetaPath], result.Reads.Select(r => r.Path.ToString()));
        Assert.Equal(method == "import" ? [reported] : [], result.Diagnostics.SkipLast(1));
        Assert.Equal(("BEC0002", message, SourcePath), Describe(result.Diagnostics[^1]));
        Assert.Equal(0, _files.OpenStreams);
    }

    /// <summary>The result has the object that the importer threw, for a <c>BEC0002</c> and for nothing else.</summary>
    [Theory]
    [InlineData("normalize", true)]
    [InlineData("settings", true)]
    [InlineData("import", true)]
    [InlineData("memory", true)]
    [InlineData("cancelled by itself", true)]
    [InlineData("cancelled", false)]
    [InlineData("failure", false)]
    [InlineData("reported error", false)]
    [InlineData("reported error, then import", true)]
    [InlineData("refused settings", false)]
    [InlineData("success", false)]
    public void Exception_IsHandedOut(string what, bool isHandedOut)
    {
        using CancellationTokenSource source = new();
        Exception exception = what switch
        {
            "memory" => new InsufficientMemoryException("too big"),
            "cancelled" or "cancelled by itself" => new OperationCanceledException("stop"),
            _ => new TimeoutException("too slow"),
        };

        SourceImportResult result = Run(
            context =>
            {
                if (what == "cancelled")
                {
                    source.Cancel();
                }

                if (what.StartsWith("reported error", StringComparison.Ordinal))
                {
                    context.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Error, Code = "BEC2001", Message = "layer 2 is broken" });
                }

                return what switch
                {
                    "import" or "memory" or "cancelled" or "cancelled by itself" or "reported error, then import" => throw exception,
                    "failure" => new EngineError(ErrorKind.Unsupported, "no layers"),
                    _ => AddMain(context),
                };
            },
            request => request with { CancellationToken = source.Token },
            normalize: _ => what switch
            {
                "normalize" => throw exception,
                "settings" => (ReadOnlyMemory<byte>)new LostMemory(exception).Create(),
                "refused settings" => (ReadOnlyMemory<byte>)"[]"u8.ToArray(),
                _ => new Result<ReadOnlyMemory<byte>>("{}"u8.ToArray()),
            });

        Assert.Equal(what == "success", result.Error is null);
        Assert.Equal(isHandedOut, result.Diagnostics.Any(d => d.Code == "BEC0002"));
        Assert.Same(isHandedOut ? exception : null, result.Exception);
    }

    /// <summary>The settings are in memory of the importer, and reading it can throw as well.</summary>
    [Fact]
    public void SettingsThatCantBeRead_FailTheRun()
    {
        SourceImportResult result = Run(AddMain, normalize: _ => (ReadOnlyMemory<byte>)new LostMemory(new TimeoutException("lost")).Create());

        AssertFailed(result, ErrorKind.Unspecified, $"{SourcePath}: the importer 'broken' threw System.TimeoutException: lost");
        Assert.Equal(("BEC0002", "the importer 'broken' threw System.TimeoutException: lost", SourcePath), Describe(Assert.Single(result.Diagnostics)));
    }

    [Fact]
    public void ExceptionMessage_IsCutAndEscaped()
    {
        string xs = new('x', 5000);

        // Each character that is escaped counts as the one it was. A pair of surrogates is kept whole or left out.
        Assert.Equal(@"a\u000D\u000A\u0000\u0085\u2028\u202Eb" + xs[..1016], Shown("a\r\n\0\u0085\u2028\u202Eb" + xs));
        Assert.Equal(xs[..1024], Shown(xs[..1024]));
        Assert.Equal(xs[..1022] + "\U0001F600", Shown(xs[..1022] + "\U0001F600"));
        Assert.Equal(xs[..1022] + "\U0001F600", Shown(xs[..1022] + "\U0001F600x"));
        Assert.Equal(xs[..1023], Shown(xs[..1023] + "\U0001F600x"));

        string Shown(string message)
        {
            const string Prefix = "the importer 'broken' threw System.TimeoutException: ";
            string shown = Assert.Single(Run(_ => throw new TimeoutException(message)).Diagnostics).Message;
            Assert.StartsWith(Prefix, shown, StringComparison.Ordinal);
            return shown[Prefix.Length..];
        }
    }

    [Theory]
    [InlineData("normalize", true, "System.OperationCanceledException", ErrorKind.Cancelled)]
    [InlineData("import", true, "System.OperationCanceledException", ErrorKind.Cancelled)]
    [InlineData("import", true, "System.Threading.Tasks.TaskCanceledException", ErrorKind.Cancelled)]
    [InlineData("import", true, "System.TimeoutException", ErrorKind.Unspecified)]
    [InlineData("normalize", false, "System.OperationCanceledException", ErrorKind.Unspecified)]
    [InlineData("import", false, "System.OperationCanceledException", ErrorKind.Unspecified)]
    public void Cancellation(string method, bool isCancelled, string type, ErrorKind kind)
    {
        using CancellationTokenSource source = new();
        Exception exception = type switch
        {
            "System.OperationCanceledException" => new OperationCanceledException("stop"),
            "System.TimeoutException" => new TimeoutException("stop"),
            _ => new System.Threading.Tasks.TaskCanceledException("stop"),
        };

        SourceImportResult result = Run(
            _ => throw Cancelled(),
            request => request with { CancellationToken = source.Token },
            normalize: _ => method == "normalize" ? throw Cancelled() : new("{}"u8.ToArray()));

        bool isFailure = kind == ErrorKind.Unspecified;
        string message = isFailure ? $"the importer 'broken' threw {type}: stop" : $"'{SourcePath}' wasn't imported: the import was cancelled";
        AssertFailed(result, kind, isFailure ? $"{SourcePath}: {message}" : message);
        Assert.Equal((isFailure ? "BEC0002" : "BEC0004", message, SourcePath), Describe(Assert.Single(result.Diagnostics)));

        Exception Cancelled()
        {
            if (isCancelled)
            {
                source.Cancel();
            }

            return exception;
        }
    }

    /// <summary>What <c>Task.Wait</c> throws for a cancelled task is a cancellation, unless something else went wrong too.</summary>
    [Theory]
    [InlineData("cancelled", true, ErrorKind.Cancelled)]
    [InlineData("cancelled, nested", true, ErrorKind.Cancelled)]
    [InlineData("cancelled, and a timeout", true, ErrorKind.Unspecified)]
    [InlineData("cancelled, and a nested timeout", true, ErrorKind.Unspecified)]
    [InlineData("nothing", true, ErrorKind.Unspecified)]
    [InlineData("nothing, nested", true, ErrorKind.Unspecified)]
    [InlineData("cancelled", false, ErrorKind.Unspecified)]
    public void CancellationInAnAggregate(string inner, bool isCancelled, ErrorKind kind)
    {
        using CancellationTokenSource source = new();
        System.Threading.Tasks.TaskCanceledException cancelled = new("a task was cancelled");
        TimeoutException timeout = new("too slow");
        AggregateException exception = inner switch
        {
            "cancelled" => new AggregateException("waiting failed", cancelled),
            "cancelled, nested" => new AggregateException("waiting failed", cancelled, new AggregateException(new OperationCanceledException("stop"))),
            "cancelled, and a timeout" => new AggregateException("waiting failed", cancelled, timeout),
            "cancelled, and a nested timeout" => new AggregateException("waiting failed", cancelled, new AggregateException(timeout)),
            "nothing, nested" => new AggregateException("waiting failed", new AggregateException()),
            _ => new AggregateException("waiting failed"),
        };

        SourceImportResult result = Run(
            _ =>
            {
                if (isCancelled)
                {
                    source.Cancel();
                }

                throw exception;
            },
            request => request with { CancellationToken = source.Token });

        Assert.Equal(kind, result.Error?.Kind);
        (string code, string message, _) = Describe(Assert.Single(result.Diagnostics));
        Assert.Equal(kind == ErrorKind.Cancelled ? "BEC0004" : "BEC0002", code);
        Assert.Contains(kind == ErrorKind.Cancelled ? "the import was cancelled" : "threw System.AggregateException: waiting failed", message, StringComparison.Ordinal);
    }

    /// <summary>The message of an aggregate that the importer declared is its code too, and says nothing about a cancellation.</summary>
    [Theory]
    [InlineData("nothing", ErrorKind.Unspecified)]
    [InlineData("cancelled", ErrorKind.Cancelled)]
    [InlineData("a timeout", ErrorKind.Unspecified)]
    public void AggregateWhoseMessageThrows(string inner, ErrorKind kind)
    {
        using CancellationTokenSource source = new();
        SilentAggregate exception = inner switch
        {
            "cancelled" => new(new OperationCanceledException("stop")),
            "a timeout" => new(new TimeoutException("too slow")),
            _ => new(),
        };

        SourceImportResult result = Run(
            _ =>
            {
                source.Cancel();
                throw exception;
            },
            request => request with { CancellationToken = source.Token });

        Assert.Equal(kind, result.Error?.Kind);
        Assert.Same(kind == ErrorKind.Cancelled ? null : exception, result.Exception);
    }

    /// <summary>An importer that keeps its context can't use it after the run, whether it returned or threw.</summary>
    [Theory]
    [InlineData("ReadSource")]
    [InlineData("ReadFile")]
    [InlineData("ResolveAsset")]
    [InlineData("ListDirectory")]
    [InlineData("GetOutputId")]
    [InlineData("AddOutput")]
    [InlineData("Report")]
    public void ContextAfterTheRun_Throws(string member)
    {
        foreach (bool throws in (bool[])[false, true])
        {
            ImportContext kept = null!;
            SourceImportResult result = Run(context =>
            {
                kept = context;
                return throws ? throw new TimeoutException() : AddMain(context);
            });
            Assert.Equal(throws, result.Error is not null);
            int opens = _files.Opens;

            Action call = member switch
            {
                "ReadSource" => () => _ = kept.ReadSource(),
                "ReadFile" => () => _ = kept.ReadFile(kept.SourcePath),
                "ResolveAsset" => () => _ = kept.ResolveAsset(kept.SourcePath),
                "ListDirectory" => () => _ = kept.ListDirectory(VfsPath.Parse("res://")),
                "GetOutputId" => () => _ = kept.GetOutputId("idle"),
                "AddOutput" => () => kept.AddOutput(Output(_idle, [])),
                _ => () => kept.Report(new ImportDiagnostic { Severity = DiagnosticSeverity.Info, Code = "BEC2001", Message = "too late" }),
            };
            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(call);

            Assert.Equal($"The import of '{SourcePath}' has ended: an importer uses its context only during its Import call.", exception.Message);
            Assert.Equal((opens, 0), (_files.Opens, _files.Lists));
        }
    }

    /// <summary>A thread that the importer left behind is in the middle of a call when the importer returns.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public void CallInProgress_IsFinishedFirst(int earlier)
    {
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim released = new();
        SourceImportResult result = null!;
        ImportDiagnostic late = new() { Severity = DiagnosticSeverity.Warning, Code = "BEC2001", Message = "the last layer is empty" };
        Exception? refused = null;
        bool hasReturned = false;
        Thread? leftBehind = null;
        Thread run = new(() => result = Run(context =>
        {
            for (int i = 0; i < earlier; i++)
            {
                context.Report(late with { Message = "an earlier one" });
            }

            // The context copies the dependencies during the call. Another call can be made inside it, on the same thread.
            ImportOutput output = Output(_main, []) with { Dependencies = new BlockingList(entered, released, () => context.Report(late)) };
            leftBehind = new Thread(() => refused = Record.Exception(() => context.AddOutput(output)));
            leftBehind.Start();
            entered.Wait(TestContext.Current.CancellationToken);
            Volatile.Write(ref hasReturned, true);
            return Result.Success;
        }));
        run.Start();

        // Let the call go on only when the run waits for it, or didn't and has ended.
        SpinWait.SpinUntil(() => Volatile.Read(ref hasReturned) && (run.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0);
        released.Set();
        run.Join();
        leftBehind!.Join();

        Assert.Null(result.Error);
        Assert.Null(refused);
        Assert.Equal([string.Empty], result.Outputs.Select(o => o.Name));

        // Behind 1,000 others it is only counted.
        ImportDiagnostic last = Assert.Single(result.Diagnostics.Skip(earlier));
        Assert.Equal(earlier == 0 ? late : last with { Message = "not listed: 1 more that the import reported" }, last);
    }

    /// <summary>
    /// Whatever an importer does, the run gives a result. It is a success exactly when <see cref="Succeeds"/> says so, which
    /// lists the rules without looking at how the library checks them.
    /// </summary>
    [Fact]
    public void RandomImporters_NeverThrow()
    {
        string[] actions = ["throw", "fail", "error", "warning", "refused read", "whole read", "refused file", "whole file", "new id"];
        var step = Gen.Select(Gen.Int[0, 29], Gen.Int[0, 19], Gen.Int[0, 19], Gen.Int[0, 19], Gen.Int[0, 19], Gen.Int[0, 19], (action, name, kind, size, first, second) =>
            new Step(action < actions.Length ? actions[action] : "add", name, kind, size, first, second));
        int successes = 0;
        int failures = 0;

        Gen.Select(Gen.Int[0, 29], Gen.Bool, step.Array[0, 4]).Sample(
            (normalize, allowNewOutputs, steps) =>
            {
                SourceImportResult result = new SourceImportFailureTests().RunSteps(normalize, allowNewOutputs, steps);

                bool succeeds = Succeeds(normalize, allowNewOutputs, steps);
                Assert.True(succeeds == result.Error is null, $"{result.Error}");
                _ = Interlocked.Increment(ref succeeds ? ref successes : ref failures);
                Assert.Equal(succeeds ? steps.Count(s => s.Action == "add") : 0, result.Outputs.Count);
                Assert.Equal(!succeeds, result.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error));
                Assert.True(succeeds || !result.MetaChanged);
            },
            iter: 2_000,
            print: plan => $"normalize {plan.Item1}, new outputs {plan.Item2}: {string.Join(", ", plan.Item3)}");

        Assert.True(successes > 0 && failures > 0, $"{successes} successes, {failures} failures");
    }

    private static bool Succeeds(int normalize, bool allowNewOutputs, Step[] steps)
    {
        List<string> added = [];
        for (int i = 0; i < steps.Length; i++)
        {
            Step step = steps[i];
            string name = step.NameAt(i);
            bool isNew = name == "page";
            if (step.Action is "throw" or "fail" or "error" || (step.Action == "new id" && !allowNewOutputs))
            {
                return false;
            }

            if (step.Action != "add")
            {
                continue;
            }

            // No kind at all, or another one than the sidecar's. Then the length, and dependencies: none, twice, itself.
            if (name == "Not a name" || added.Contains(name) || (isNew && !allowNewOutputs)
                || step.Kind == 0 || (step.Kind == 1 && !isNew) || step.Size == 0
                || step.First == 0 || step.Second == 0 || (step.First == step.Second && step.First < Step.NoDependency)
                || (name.Length == 0 && (step.First == 1 || step.Second == 1))
                || (name == "idle" && (step.First == 2 || step.Second == 2))
                || (name == "run" && (step.First == 3 || step.Second == 3)))
            {
                return false;
            }

            added.Add(name);
        }

        return normalize > 2 && added.Contains(string.Empty) && !IsUnread("read") && !IsUnread("file");

        bool IsUnread(string what) => steps.Any(s => s.Action == "refused " + what) && !steps.Any(s => s.Action == "whole " + what);
    }

    private SourceImportResult RunSteps(int normalize, bool allowNewOutputs, Step[] steps) => Run(
        context =>
        {
            for (int i = 0; i < steps.Length; i++)
            {
                Step step = steps[i];
                switch (step.Action)
                {
                    case "throw":
                        throw new TimeoutException();
                    case "fail":
                        return new EngineError(ErrorKind.Unsupported, string.Empty);
                    case "error" or "warning":
                        DiagnosticSeverity severity = step.Action == "error" ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                        context.Report(new ImportDiagnostic { Severity = severity, Code = "BEC2001", Message = "layer 2 is broken" });
                        break;
                    case "refused read" or "whole read" or "refused file" or "whole file":
                        _files.OpenError = step.Action.StartsWith("refused", StringComparison.Ordinal) ? new EngineError(ErrorKind.Io, "a cable is loose") : null;
                        _ = step.Action.EndsWith("read", StringComparison.Ordinal) ? context.ReadSource() : context.ReadFile(VfsPath.Parse("res://other.bin"));
                        _files.OpenError = null;
                        break;
                    case "new id":
                        _ = context.GetOutputId("page");
                        break;
                    default:
                        context.AddOutput(step.OutputAt(i));
                        break;
                }
            }

            return Result.Success;
        },
        request => request with { AllowNewOutputs = allowNewOutputs, Limits = new ImportLimits { MaxOutputBytes = 8 } },
        normalize: _ => normalize switch
        {
            0 => throw new TimeoutException(),
            1 => new EngineError(ErrorKind.InvalidData, "size is wrong"),
            2 => (ReadOnlyMemory<byte>)"[]"u8.ToArray(),
            _ => (ReadOnlyMemory<byte>)"{}"u8.ToArray(),
        });

    /// <summary>One thing that a random importer does. A number that is high enough means nothing special.</summary>
    private readonly record struct Step(string Action, int Name, int Kind, int Size, int First, int Second)
    {
        /// <summary>The first number that is no dependency: 0 is the default id, 1 to 3 are the sidecar's, others are elsewhere.</summary>
        public const int NoDependency = 8;

        /// <summary>The name of the output that this adds as the importer's step <paramref name="index"/>.</summary>
        public string NameAt(int index) => Name switch
        {
            0 => "Not a name",
            1 => string.Empty,
            _ => ((string[])[string.Empty, "idle", "run", "page"])[index],
        };

        public ImportOutput OutputAt(int index)
        {
            string name = NameAt(index);
            AssetKind kind = Kind switch
            {
                0 => default,
                1 => AssetKind.FromCode("FONT"),
                _ => name.Length == 0 ? _mainKind : AssetKind.Texture,
            };
            return new ImportOutput(name, kind, new byte[Size == 0 ? 9 : 8], [.. ((int[])[First, Second]).Where(d => d < NoDependency).Select(IdOf)]);
        }

        private static AssetId IdOf(int dependency) => dependency switch
        {
            0 => default,
            1 => SourceImportFailureTests._main.Id,
            2 => _idle.Id,
            3 => _run.Id,
            _ => AssetId.FromGuid(new Guid(dependency, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0)),
        };
    }

    /// <summary>
    /// The importer is told a failure when it asks for something other than its source, and returns success. That fails the
    /// run unless the path is recorded at the end, or can't be read by any import.
    /// </summary>
    [Theory]
    [InlineData("ReadFile", "I/O error", ErrorKind.Io, "res://deep/a.bin: a cable is loose")]
    [InlineData("ReadFile", "in use", ErrorKind.Unavailable, "res://deep/a.bin: another program has it")]
    [InlineData("ReadFile", "cancelled", ErrorKind.Cancelled, "'res://deep/a.bin' wasn't read: the import was cancelled")]
    [InlineData("ReadFile", "no reads left", ErrorKind.InvalidData, "'res://deep/a.bin' can't be read: the import has made the 1 reads that MaxReadFiles allows")]
    [InlineData("ResolveAsset", "I/O error", ErrorKind.Io, "res://deep/a.bin.meta: a cable is loose")]
    [InlineData("ResolveAsset", "in use", ErrorKind.Unavailable, "res://deep/a.bin.meta: another program has it")]
    [InlineData("ResolveAsset", "cancelled", ErrorKind.Cancelled, "'res://deep/a.bin.meta' wasn't read: the import was cancelled")]
    [InlineData("ResolveAsset", "no reads left", ErrorKind.InvalidData, "'res://deep/a.bin.meta' can't be read: the import has made the 1 reads that MaxReadFiles allows")]
    [InlineData("ListDirectory", "I/O error", ErrorKind.Io, "res://deep: a cable is loose")]
    [InlineData("ListDirectory", "in use", ErrorKind.Unavailable, "res://deep: another program has it")]
    [InlineData("ListDirectory", "cancelled", ErrorKind.Cancelled, "'res://deep' wasn't read: the import was cancelled")]
    [InlineData("ListDirectory", "no reads left", ErrorKind.InvalidData, "'res://deep' can't be read: the import has made the 1 reads that MaxReadFiles allows")]
    [InlineData("ReadFile", "missing", null, null)]
    [InlineData("ResolveAsset", "missing", null, null)]
    [InlineData("ListDirectory", "missing", null, null)]
    [InlineData("ReadFile", "too long", null, null)]
    [InlineData("ResolveAsset", "too long", null, null)]
    [InlineData("ReadFile", "I/O error once", null, null)]
    [InlineData("ResolveAsset", "I/O error once", null, null)]
    [InlineData("ListDirectory", "I/O error once", null, null)]
    [InlineData("ReadFile", "cancelled after it was read", null, null)]
    [InlineData("ReadFile", "another scheme", null, null)]
    [InlineData("ResolveAsset", "another scheme", null, null)]
    [InlineData("ListDirectory", "another scheme", null, null)]
    [InlineData("ReadFile", "another scheme, cancelled", null, null)]
    [InlineData("ResolveAsset", "no possible sidecar", null, null)]
    [InlineData("ResolveAsset", "no possible sidecar, cancelled", null, null)]
    public void DroppedFailures_FailTheRun(string call, string reason, ErrorKind? kind, string? message)
    {
        using CancellationTokenSource cancellation = new();
        Write("res://deep/a.bin", new byte[reason == "too long" ? 9 : 8]);
        Write("res://deep/a.bin.meta", reason == "too long" ? new byte[(1024 * 1024) + 1] : _mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value);
        string path = reason.Split(',')[0] switch
        {
            "missing" => "res://deep/none",
            "another scheme" => "user://deep/a.bin",
            "no possible sidecar" => "res://",
            _ => call == "ListDirectory" ? "res://deep" : "res://deep/a.bin",
        };

        SourceImportResult result = Run(
            context =>
            {
                Assert.True(context.ReadSource().IsSuccess);
                Assert.True(reason is not ("no reads left" or "cancelled after it was read") || Call(context, "ReadFile", reason == "no reads left" ? SourcePath : path));
                if (reason.Contains("cancelled", StringComparison.Ordinal))
                {
                    cancellation.Cancel();
                }

                EngineError? error = reason.StartsWith("I/O error", StringComparison.Ordinal) ? new EngineError(ErrorKind.Io, "a cable is loose", 5)
                    : reason == "in use" ? new EngineError(ErrorKind.Unavailable, "another program has it", 5)
                    : null;
                _files.OpenError = error;
                _files.Listed = error is { } unlisted ? _ => unlisted : null;
                Assert.False(Call(context, call, path));
                _files.OpenError = null;
                _files.Listed = null;
                Assert.True(reason != "I/O error once" || Call(context, call, path));
                return AddMain(context);
            },
            request => request with
            {
                CancellationToken = cancellation.Token,
                Limits = new ImportLimits { MaxReadFiles = reason == "no reads left" ? 1 : 8, MaxReadBytes = 11 },
            });

        if (kind is { } expected)
        {
            AssertFailed(result, expected, $"{SourcePath}: {message}", reason is "I/O error" or "in use" ? 5 : 0);
        }
        else
        {
            Assert.Null(result.Error);
            Assert.Single(result.Outputs);
        }
    }

    /// <summary>Of several dropped failures, the first whose path has no record at the end counts.</summary>
    [Theory]
    [InlineData(3, "res://b: number 2")]
    [InlineData(4, "'res://c' can't be read: the import has made the 4 reads that MaxReadFiles allows")]
    public void DroppedFailures_TheFirstWithoutARecordCounts(int maxReadFiles, string message)
    {
        Write("res://a", [1]);
        Write("res://b", [2]);

        SourceImportResult result = Run(
            context =>
            {
                _files.OpenError = new EngineError(ErrorKind.Io, "number 1");
                Assert.False(Call(context, "ReadFile", "res://a"));
                _files.OpenError = new EngineError(ErrorKind.Io, "number 2");
                Assert.False(Call(context, "ReadFile", "res://b"));
                _files.OpenError = null;
                Assert.True(Call(context, "ReadFile", "res://a"));
                Assert.Equal(maxReadFiles == 4, Call(context, "ReadFile", "res://b"));
                Assert.False(Call(context, "ListDirectory", "res://c"));
                Assert.False(Call(context, "ReadFile", "res://d"));
                return AddMain(context);
            },
            request => request with { Limits = new ImportLimits { MaxReadFiles = maxReadFiles } });

        AssertFailed(result, maxReadFiles == 4 ? ErrorKind.InvalidData : ErrorKind.Io, $"{SourcePath}: {message}");
    }

    /// <summary>
    /// A file system that throws, which it shouldn't, and an importer that catches it and returns success. That is a failure
    /// like any other: the run succeeds only when the importer got what it asked for after all.
    /// </summary>
    [Theory]
    [InlineData("ReadSource", "opening")]
    [InlineData("ReadSource", "reading")]
    [InlineData("ReadSource", "closing")]
    [InlineData("ReadFile", "opening")]
    [InlineData("ReadFile", "reading")]
    [InlineData("ReadFile", "closing")]
    [InlineData("ResolveAsset", "opening")]
    [InlineData("ResolveAsset", "reading")]
    [InlineData("ResolveAsset", "closing")]
    [InlineData("ListDirectory", "opening")]
    [InlineData("ListDirectory", "reading")]
    public void CaughtFileSystemException_FailsTheRun(string call, string where)
    {
        Write("res://deep/a.bin", new byte[8]);
        Write("res://deep/a.bin.meta", _mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value);
        string path = call switch { "ReadSource" => SourcePath, "ReadFile" => "res://deep/a.bin", "ResolveAsset" => "res://deep/a.bin.meta", _ => "res://deep" };
        TimeoutException thrown = new("a bug");

        foreach (bool triesAgain in (bool[])[false, true])
        {
            SourceImportResult result = Run(context =>
            {
                _files.OpenException = where == "opening" ? thrown : null;
                _files.Listed = _ => where == "opening" ? throw thrown : new(new BrokenList(thrown));
                _files.ReadError = where == "reading" ? thrown : null;
                _files.DisposeError = where == "closing" ? thrown : null;
                Assert.Same(thrown, Record.Exception(() => Ask(context)));
                _files.OpenException = _files.ReadError = _files.DisposeError = null;
                _files.Listed = null;
                Assert.True(!triesAgain || Ask(context));
                return AddMain(context);
            });

            Assert.Equal(triesAgain, result.Error is null);
            Assert.True(triesAgain || result.Error!.Value.Message.Contains(path, StringComparison.Ordinal));
            Assert.Equal(triesAgain ? 1 : 0, result.Outputs.Count);
        }

        bool Ask(ImportContext context) => call == "ReadSource" ? context.ReadSource().IsSuccess : Call(context, call, call == "ListDirectory" ? path : "res://deep/a.bin");
    }

    /// <summary>
    /// The importer drops a failure for a path that is recorded all the same: by the run, which reads the source and its
    /// sidecar, or by another call, before or after it. Only a call that gets the same thing makes the failure good.
    /// </summary>
    [Theory]
    [InlineData("ReadFile", MetaPath, "I/O error", null, null, ErrorKind.Io)]
    [InlineData("ReadFile", MetaPath, "damaged", null, null, ErrorKind.InvalidData)]
    [InlineData("ReadFile", MetaPath, "cancelled", null, null, ErrorKind.Cancelled)]
    [InlineData("ReadFile", MetaPath, "I/O error", "ResolveAsset", SourcePath, ErrorKind.Io)]
    [InlineData("ReadFile", MetaPath, "I/O error", "ReadFile", MetaPath, null)]
    [InlineData("ResolveAsset", SourcePath, "I/O error", null, null, ErrorKind.Io)]
    [InlineData("ResolveAsset", SourcePath, "I/O error", "ReadFile", MetaPath, ErrorKind.Io)]
    [InlineData("ResolveAsset", SourcePath, "I/O error", "ResolveAsset", SourcePath, null)]
    [InlineData("ListDirectory", SourcePath, "cancelled", null, null, ErrorKind.Cancelled)]
    [InlineData("ReadFile", "res://a.meta", "I/O error", "ResolveAsset", "res://a", ErrorKind.Io)]
    [InlineData("ReadFile", "res://a.meta", "damaged", "ResolveAsset", "res://a", ErrorKind.InvalidData)]
    [InlineData("ReadFile", "res://a.meta", "too long", "ResolveAsset", "res://a", null)]
    [InlineData("ReadFile", "res://a.meta", "missing", "ResolveAsset", "res://a.png", null)]
    [InlineData("ListDirectory", "res://a.meta", "not a directory", "ReadFile", "res://a.meta", ErrorKind.Unavailable)]
    public void DroppedFailures_ARecordAloneIsNotEnough(string call, string path, string reason, string? otherCall, string? otherPath, ErrorKind? kind)
    {
        foreach (bool isBefore in (bool[])[true, false])
        {
            using CancellationTokenSource cancellation = new();
            if (reason != "missing")
            {
                Write("res://a.meta", _mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value);
            }

            SourceImportResult result = Run(
                context =>
                {
                    // Another call for a file that is missing gets nothing either; and what isn't a directory is missing at first.
                    bool isGiven = reason != "missing" && (isBefore || reason != "not a directory");
                    Assert.True(otherCall is null || !isBefore || Call(context, otherCall, otherPath!) == isGiven);
                    if (reason == "cancelled")
                    {
                        cancellation.Cancel();
                    }

                    _files.OpenError = reason switch
                    {
                        "I/O error" => new EngineError(ErrorKind.Io, "a cable is loose"),
                        "damaged" => new EngineError(ErrorKind.InvalidData, "entry 4 of the pack is damaged"),
                        _ => null,
                    };
                    Assert.False(Call(context, call, path));
                    _files.OpenError = null;
                    Assert.True(otherCall is null || isBefore || Call(context, otherCall, otherPath!) == isGiven);
                    return AddMain(context);
                },
                request => request with
                {
                    CancellationToken = cancellation.Token,
                    Limits = new ImportLimits { MaxReadBytes = reason == "too long" ? 3 : 1000 },
                });

            Assert.Equal((kind, isBefore), (result.Error?.Kind, isBefore));
            Assert.Equal(kind is null ? 1 : 0, result.Outputs.Count);
        }
    }

    /// <summary>What isn't a file is recorded as missing, so listing it then fails, and the importer never had the entries.</summary>
    [Fact]
    public void DirectoryAskedForAsAFileFirst_FailsTheRun()
    {
        Write("res://deep/a.bin", new byte[8]);

        SourceImportResult result = Run(context =>
        {
            Assert.False(Call(context, "ReadFile", "res://deep"));
            Assert.False(Call(context, "ListDirectory", "res://deep"));
            return AddMain(context);
        });

        AssertFailed(result, ErrorKind.Unavailable, $"{SourcePath}: 'res://deep' changed during the import");
    }

    /// <summary>The source comes first, also when it was asked for later and something else has recorded it.</summary>
    [Fact]
    public void UnreadSource_ComesBeforeAnEarlierFailure()
    {
        Write("res://a.meta", _mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value);
        Write("res://a.meta.meta", _mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value);

        SourceImportResult result = Run(
            context =>
            {
                _files.OpenError = new EngineError(ErrorKind.Io, "a cable is loose");
                Assert.False(Call(context, "ReadFile", "res://other.bin"));
                Assert.True(context.ReadSource().IsFailure);
                _files.OpenError = null;
                Assert.True(Call(context, "ResolveAsset", "res://a"));
                return AddMain(context);
            },
            request => request with { MetaPath = VfsPath.Parse("res://a.meta.meta") });

        Assert.Equal(new EngineError(ErrorKind.Io, "res://a.meta: a cable is loose"), result.Error);
    }

    /// <summary>Whether one of the three calls for something other than the source succeeds.</summary>
    private static bool Call(ImportContext context, string call, string path) => call switch
    {
        "ReadFile" => context.ReadFile(VfsPath.Parse(path)).IsSuccess,
        "ResolveAsset" => context.ResolveAsset(VfsPath.Parse(path)).IsSuccess,
        _ => context.ListDirectory(VfsPath.Parse(path)).IsSuccess,
    };

    private static (string Code, string Message, string? File) Describe(ImportDiagnostic diagnostic)
    {
        Assert.Equal((DiagnosticSeverity.Error, 0, 0), (diagnostic.Severity, diagnostic.Line, diagnostic.Column));
        return (diagnostic.Code, diagnostic.Message, diagnostic.File?.ToString());
    }

    private static ImportOutput Output(AssetMetaEntry entry, AssetId[] dependencies) => new(entry.Name, entry.Name.Length == 0 ? _mainKind : entry.Kind, new byte[1], dependencies);

    private static Result AddMain(ImportContext context)
    {
        context.AddOutput(Output(_main, []));
        return Result.Success;
    }

    /// <summary>A failed run gives no outputs, and leaves the sidecar as it was read.</summary>
    private void AssertFailed(SourceImportResult result, ErrorKind kind, string message, int nativeCode = 0)
    {
        Assert.Equal(new EngineError(kind, message, nativeCode), result.Error);
        Assert.Empty(result.Outputs);
        Assert.False(result.MetaChanged);
        Assert.Equal(_mounts.ReadAllBytes(VfsPath.Parse(MetaPath)).Value, result.Meta!.ToJson());
    }

    private void Write(string path, byte[] contents) => Assert.True(_mounts.WriteAllBytes(VfsPath.Parse(path), contents).IsSuccess);

    /// <summary>Writes the sidecar in its canonical form, unless its settings are too long for that.</summary>
    private void WriteSidecar(string settings, params AssetMetaEntry[] assets)
    {
        IEnumerable<string> entries = assets.Select(e => $$"""{ "name": "{{e.Name}}", "id": "{{e.Id}}", "kind": "{{e.Kind}}" }""");
        byte[] text = Encoding.UTF8.GetBytes(
            $$"""{ "version": 1, "importer": "broken", "settingsVersion": 1, "settings": {{settings}}, "assets": [{{string.Join(", ", entries)}}] }""");
        Write(MetaPath, settings.Length > 1000 ? text : AssetMeta.Read(text, VfsPath.Parse(MetaPath)).Value.ToJson());
    }

    /// <summary>Runs an import of the source with an importer that does what it is given.</summary>
    private SourceImportResult Run(
        Func<ImportContext, Result> import,
        Func<SourceImportRequest, SourceImportRequest>? change = null,
        Func<JsonElement, Result<ReadOnlyMemory<byte>>>? normalize = null)
    {
        TestImporter importer = new("broken", ".png")
        {
            Normalizing = (settings, _) => normalize is null ? new("{}"u8.ToArray()) : normalize(settings),
            Importing = import,
        };
        ImporterRegistry registry = new();
        registry.Add(importer);
        registry.Freeze();
        SourceImportRequest request = new() { Files = _mounts, MetaPath = VfsPath.Parse(MetaPath), Registry = registry };
        SourceImportResult result = SourceImport.Run(change is null ? request : change(request));
        importer.ThrowIfAnAssertFailed();
        return result;
    }

    /// <summary>An exception whose message is whatever a test makes of it.</summary>
    private sealed class OddException(Func<string> message) : Exception
    {
        public override string Message => message();
    }

    private sealed class SilentAggregate(params Exception[] inner) : AggregateException(inner)
    {
        public override string Message => throw new TimeoutException("the message throws");
    }

    /// <summary>Memory that throws when it is read, as that of a disposed buffer can.</summary>
    private sealed class LostMemory(Exception exception) : MemoryManager<byte>
    {
        public Memory<byte> Create() => CreateMemory(2);

        public override Span<byte> GetSpan() => throw exception;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }
    }

    /// <summary>The entries of a directory that can't be read, as those of a file system that reads them late.</summary>
    [SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "A list, not a collection of its own kind.")]
    private sealed class BrokenList(Exception exception) : IReadOnlyList<VfsEntry>
    {
        public int Count => 1;

        public VfsEntry this[int index] => throw exception;

        public IEnumerator<VfsEntry> GetEnumerator() => throw exception;

        IEnumerator IEnumerable.GetEnumerator() => throw exception;
    }

    /// <summary>Dependencies, none in fact, that keep whoever copies them waiting, and then do one thing more.</summary>
    [SuppressMessage("Naming", "CA1710:Identifiers should have correct suffix", Justification = "A list, not a collection of its own kind.")]
    private sealed class BlockingList(ManualResetEventSlim entered, ManualResetEventSlim released, Action last) : IReadOnlyList<AssetId>
    {
        public int Count => 0;

        public AssetId this[int index] => throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<AssetId> GetEnumerator()
        {
            entered.Set();
            released.Wait();
            last();
            yield break;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
