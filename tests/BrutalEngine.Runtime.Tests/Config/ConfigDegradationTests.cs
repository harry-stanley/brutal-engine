using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Config;

/// <summary>
/// The two config-file keys that are valid but can still fail at the GraphicsDevice step degrade it instead
/// (docs/design/runtime.md section 1, "Config file"): a file adapter that matches no suitable adapter becomes Auto, and
/// file validation whose Create fails with Unavailable is retried once without it. The same values from code or the
/// command line stay fatal.
/// </summary>
public sealed class ConfigDegradationTests
{
    [Theory]
    [InlineData("index:2", false, false, 0)] // past the last adapter
    [InlineData("name:Radeon", false, false, 0)]
    [InlineData("type:cpu", false, false, 0)] // both fake adapters are discrete
    [InlineData("index:1", false, true, 0)] // adapter 1 exists but is rejected
    [InlineData("index:0", true, false, 1)] // adapter 0 is rejected, so Auto picks adapter 1, not index 0
    [InlineData("name:GPU 0", true, false, 1)]
    public void FileAdapter_NoMatch_FallsBackToAuto(string adapter, bool rejectFirst, bool rejectSecond, int expectedAdapter)
    {
        using ConfigFixture fixture = new($$"""{"graphics.adapter":"{{adapter}}"}""");
        Reject(fixture, rejectFirst, rejectSecond);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Contains($" adapter{expectedAdapter} ", fixture.Effective(), StringComparison.Ordinal);
        HostFailure degradation = Assert.Single(result.Degradations);
        Assert.Equal(HostStep.GraphicsDevice, degradation.Step);
        Assert.Equal(ErrorKind.Unsupported, degradation.Error.Kind);
        Assert.Contains($"'{adapter}'", degradation.Error.Message, StringComparison.Ordinal);
        string warning = Assert.Single(fixture.Warnings());
        Assert.StartsWith("Warning Runtime ", warning, StringComparison.Ordinal);
        Assert.Contains($"'{adapter}'", warning, StringComparison.Ordinal);
        Assert.Contains("user://engine.json", warning, StringComparison.Ordinal);
        Assert.Equal([HostStep.GraphicsDevice], fixture.Harness.Context!.Degradations.Select(failure => failure.Step));
    }

    [Theory]
    [InlineData("index:1", false, 1)]
    [InlineData("name:gpu 1", false, 1)] // the name matches ignoring case
    [InlineData("type:discrete", true, 1)] // adapter 0 is rejected; adapter 1 is discrete
    [InlineData("auto", true, 1)]
    public void FileAdapter_Matches_IsUsedWithoutDegradation(string adapter, bool rejectFirst, int expectedAdapter)
    {
        using ConfigFixture fixture = new($$"""{"graphics.adapter":"{{adapter}}"}""");
        Reject(fixture, rejectFirst, rejectSecond: false);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Contains($" adapter{expectedAdapter} ", fixture.Effective(), StringComparison.Ordinal);
        Assert.Empty(result.Degradations);
        Assert.Empty(fixture.Warnings());
    }

    [Theory]
    [InlineData(null, "--gpu|index:2", "index:2")] // the command line alone
    [InlineData("""{"graphics.adapter":"index:1"}""", "--gpu|index:2", "index:2")] // the command line over a matching file adapter
    [InlineData("""{"graphics.adapter":"index:3"}""", "--gpu|name:Radeon", "name:Radeon")] // both match nothing
    [InlineData("""{"window.size":"800x600"}""", "", "index:2")] // from code, with a file that doesn't set it
    public void CommandLineAdapter_NoMatch_Exit3(string? contents, string commandLine, string selection)
    {
        using ConfigFixture fixture = new(contents);
        string[] arguments = commandLine.Length == 0 ? [] : commandLine.Split('|');
        Func<EngineOptions, EngineOptions> profile = commandLine.Length == 0
            ? o => ConfigFixture.ProfileB(o) with { Graphics = o.Graphics with { Validation = false, Adapter = AdapterSelection.ByIndex(2) } }
            : ConfigFixture.ProfileB;

        HostRunResult result = fixture.Run(profile, arguments);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = result.Failure!.Value;
        Assert.Equal(HostStep.GraphicsDevice, failure.Step);
        Assert.Equal(ErrorKind.Unsupported, failure.Error.Kind);
        Assert.Contains($"'{selection}' matches no suitable adapter", failure.Error.Message, StringComparison.Ordinal);
        Assert.Empty(result.Degradations);
        Assert.Null(fixture.Harness.Backend.LastDevice);
    }

    [Fact]
    public void CommandLineAdapter_Matches_FileAdapterIsNotChecked()
    {
        using ConfigFixture fixture = new("""{"graphics.adapter":"index:5"}""");

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB, "--gpu", "index:1");

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Contains(" adapter1 ", fixture.Effective(), StringComparison.Ordinal);
        Assert.Empty(result.Degradations);
        Assert.Empty(fixture.Warnings());
    }

    [Fact]
    public void FileAdapter_EnumerationFails_Exit3WithThatError()
    {
        using ConfigFixture fixture = new("""{"graphics.adapter":"index:2"}""");
        EngineError lost = new(ErrorKind.Unavailable, "no Vulkan runtime");
        fixture.Harness.Backend.Script.FailNext(FakeBackendOperation.EnumerateAdapters, lost);

        HostRunResult result = fixture.Run(ConfigFixture.ProfileB);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, lost), result.Failure);
        Assert.Empty(result.Degradations);
        Assert.Null(fixture.Harness.Backend.LastDevice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // code sets it too: the file's value is the one used, so it degrades
    public void FileValidation_Unavailable_RetriedWithout(bool codeValidation)
    {
        using ConfigFixture fixture = new("""{"graphics.validation":true}""");
        EngineError unavailable = new(ErrorKind.Unavailable, "validation layer not installed");
        var backend = new FailingBackend(fixture.Harness.Backend, unavailable);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o) with { Graphics = o.Graphics with { Validation = codeValidation } }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([true, false], backend.Validation);
        Assert.Contains(" validation:False ", fixture.Effective(), StringComparison.Ordinal);
        Assert.Equal([new HostFailure(HostStep.GraphicsDevice, unavailable)], result.Degradations);
        string warning = Assert.Single(fixture.Warnings());
        Assert.StartsWith("Warning Runtime ", warning, StringComparison.Ordinal);
        Assert.Contains("user://engine.json", warning, StringComparison.Ordinal);
        Assert.Contains("validation layer not installed", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void FileValidation_RetryFails_Exit3WithTheRetrysError()
    {
        using ConfigFixture fixture = new("""{"graphics.validation":true}""");
        EngineError unavailable = new(ErrorKind.Unavailable, "validation layer not installed");
        EngineError second = new(ErrorKind.Unsupported, "no Vulkan 1.3 device");
        var backend = new FailingBackend(fixture.Harness.Backend, unavailable, second);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o)));

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, second), result.Failure);
        Assert.Equal([true, false], backend.Validation);
        Assert.Equal([new HostFailure(HostStep.GraphicsDevice, unavailable)], result.Degradations);
    }

    [Theory]
    [InlineData("""{"graphics.validation":true}""", ErrorKind.Unsupported)] // only Unavailable is retried
    [InlineData("""{"graphics.validation":true}""", ErrorKind.OutOfMemory)]
    [InlineData("""{"graphics.validation":false}""", ErrorKind.Unavailable)] // the code's validation is on, the file's off
    [InlineData("""{"window.size":"800x600"}""", ErrorKind.Unavailable)] // validation from code
    public void FileValidation_NotRetried_Exit3(string contents, ErrorKind kind)
    {
        using ConfigFixture fixture = new(contents);
        EngineError error = new(kind, "device creation failed");
        var backend = new FailingBackend(fixture.Harness.Backend, error);

        // Validation on from code (profile A), with the adapter left to Auto.
        HostRunResult result = fixture.Run(o => backend.Use(WithAutoAdapter(ConfigFixture.ProfileA(o))));

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, error), result.Failure);
        Assert.Single(backend.Validation);
        Assert.Empty(result.Degradations);
    }

    [Theory]
    [InlineData(null, "--validation")] // the command line alone
    [InlineData("""{"graphics.validation":true}""", "--validation")] // the command line over the same file value
    [InlineData("""{"graphics.validation":false}""", "--validation")]
    public void CommandLineValidation_Unavailable_Exit3(string? contents, string commandLine)
    {
        using ConfigFixture fixture = new(contents);
        EngineError unavailable = new(ErrorKind.Unavailable, "validation layer not installed");
        var backend = new FailingBackend(fixture.Harness.Backend, unavailable);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o)), commandLine);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, unavailable), result.Failure);
        Assert.Equal([true], backend.Validation);
        Assert.Empty(result.Degradations);
    }

    [Fact]
    public void FileAdapterAndValidation_BothDegrade_InStepOrder()
    {
        using ConfigFixture fixture = new("""{"graphics.adapter":"index:9","graphics.validation":true}""");
        EngineError unavailable = new(ErrorKind.Unavailable, "validation layer not installed");
        var backend = new FailingBackend(fixture.Harness.Backend, unavailable);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o)));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([true, false], backend.Validation);
        Assert.Equal(2, result.Degradations.Count);
        Assert.Equal(ErrorKind.Unsupported, result.Degradations[0].Error.Kind);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, unavailable), result.Degradations[1]);
        Assert.Equal(2, fixture.Warnings().Count);
        Assert.Equal("1280x720 Windowed adapter0 Fifo validation:False Information/Information", fixture.Effective());
    }

    // GraphicsAdapterInfo doesn't rule out a negative index or an undefined type (a third-party backend); the file
    // adapter's check skips such an adapter for that part of the rule, as GraphicsDevice.Create's matching does.
    [Theory]
    [InlineData("index:1", -1, AdapterType.Discrete)] // a suitable adapter listed first with index -1
    [InlineData("type:discrete", 0, (AdapterType)99)] // adapter 0 has an undefined type
    [InlineData("type:other", 1, AdapterType.Other)] // the first and last defined types still match
    [InlineData("type:cpu", 1, AdapterType.Cpu)]
    public void FileAdapter_OddAdapterInfo_IsMatchedWithoutThrowing(string adapter, int oddIndex, AdapterType oddType)
    {
        using ConfigFixture fixture = new($$"""{"graphics.adapter":"{{adapter}}"}""");
        var backend = new OddAdapterBackend(fixture.Harness.Backend, oddIndex, oddType);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o)));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Contains(" adapter1 ", fixture.Effective(), StringComparison.Ordinal);
        Assert.Empty(result.Degradations);
        Assert.Empty(fixture.Warnings());
    }

    // The Vulkan backend's enumeration creates an instance with the request's validation, so without the layer it fails
    // with Unavailable as Create does (VulkanBackend.EnumerateAdapters): the file adapter's check must not stop the run.
    [Theory]
    [InlineData("index:1", 1, false)] // the file adapter matches
    [InlineData("index:9", 0, true)] // it matches nothing, so Auto
    public void FileAdapterAndValidation_LayerMissingInEnumerationToo_BothDegrade(string adapter, int expectedAdapter, bool adapterDegraded)
    {
        using ConfigFixture fixture = new($$"""{"graphics.adapter":"{{adapter}}","graphics.validation":true}""");
        var backend = new NoValidationLayerBackend(fixture.Harness.Backend);

        HostRunResult result = fixture.Run(o => backend.Use(ConfigFixture.ProfileB(o)));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal($"1280x720 Windowed adapter{expectedAdapter} Fifo validation:False Information/Information", fixture.Effective());
        // The adapter check enumerates without validation; Create's own enumeration hits the missing layer; the retry runs.
        Assert.Equal(["enumerate False", "enumerate True", "enumerate False", "create False"], backend.Calls);
        Assert.Equal(adapterDegraded ? [ErrorKind.Unsupported, ErrorKind.Unavailable] : [ErrorKind.Unavailable], result.Degradations.Select(failure => failure.Error.Kind));
        Assert.All(result.Degradations, failure => Assert.Equal(HostStep.GraphicsDevice, failure.Step));
        Assert.Equal(NoValidationLayerBackend.Missing, result.Degradations[^1].Error);
        List<string> warnings = fixture.Warnings();
        Assert.Equal(adapterDegraded ? 2 : 1, warnings.Count);
        Assert.Contains("validation layer not installed", warnings[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--validation", false)] // validation from the command line, the adapter from the file
    [InlineData("", true)] // validation from code
    public void FileAdapter_ValidationNotFromFile_LayerMissing_Exit3(string commandLine, bool codeValidation)
    {
        using ConfigFixture fixture = new("""{"graphics.adapter":"index:1"}""");
        var backend = new NoValidationLayerBackend(fixture.Harness.Backend);
        string[] arguments = commandLine.Length == 0 ? [] : [commandLine];

        HostRunResult result = fixture.Run(
            o => backend.Use(ConfigFixture.ProfileB(o) with { Graphics = o.Graphics with { Validation = codeValidation } }),
            arguments);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(HostStep.GraphicsDevice, NoValidationLayerBackend.Missing), result.Failure);
        Assert.Empty(result.Degradations);
        Assert.Equal(["enumerate False", "enumerate True"], backend.Calls);
        Assert.Null(fixture.Harness.Backend.LastDevice);
    }

    private static EngineOptions WithAutoAdapter(EngineOptions options) =>
        options with { Graphics = options.Graphics with { Adapter = AdapterSelection.Auto } };

    private static void Reject(ConfigFixture fixture, bool rejectFirst, bool rejectSecond)
    {
        List<GraphicsAdapterInfo> adapters = fixture.Harness.Backend.Script.Adapters;
        adapters[0] = rejectFirst ? FakeBackendScript.CreateAdapter(0, "rejected for the test") : adapters[0];
        adapters[1] = rejectSecond ? FakeBackendScript.CreateAdapter(1, "rejected for the test") : adapters[1];
    }

    /// <summary>
    /// The fake backend, listing one adapter with an odd index or type: index -1 is listed first as an extra, suitable
    /// adapter; any other index has its type replaced. Device creation goes to the fake's real adapters.
    /// </summary>
    private sealed class OddAdapterBackend(FakeGraphicsBackend inner, int oddIndex, AdapterType oddType) : IGraphicsBackend
    {
        public string Name => inner.Name;

        public EngineOptions Use(EngineOptions options) => options with { Backends = options.Backends with { Graphics = this } };

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request)
        {
            List<GraphicsAdapterInfo> adapters = [.. inner.EnumerateAdapters(request).Value];
            if (oddIndex < 0)
            {
                adapters.Insert(0, FakeBackendScript.CreateAdapter(0) with { Index = oddIndex, Type = oddType, Name = "Odd GPU" });
            }
            else
            {
                adapters[oddIndex] = adapters[oddIndex] with { Type = oddType };
            }

            return adapters;
        }

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects) =>
            inner.CreateDevice(request, adapterIndex, objects);
    }

    /// <summary>
    /// The fake backend on a machine without the validation layer: enumeration and device creation both fail with
    /// <see cref="ErrorKind.Unavailable"/> when the request asks for validation, as the Vulkan backend's do.
    /// </summary>
    private sealed class NoValidationLayerBackend(FakeGraphicsBackend inner) : IGraphicsBackend
    {
        public static readonly EngineError Missing = new(ErrorKind.Unavailable, "validation layer not installed");

        // Each call with the request's validation: "enumerate True", "create False".
        public List<string> Calls { get; } = [];

        public string Name => inner.Name;

        public EngineOptions Use(EngineOptions options) => options with { Backends = options.Backends with { Graphics = this } };

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request)
        {
            Calls.Add($"enumerate {request.Validation}");
            return request.Validation ? Missing : inner.EnumerateAdapters(request);
        }

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
        {
            Calls.Add($"create {request.Validation}");
            return request.Validation ? Missing : inner.CreateDevice(request, adapterIndex, objects);
        }
    }

    /// <summary>The fake backend, failing its first device creations with the given errors and recording each request's validation.</summary>
    private sealed class FailingBackend(FakeGraphicsBackend inner, params EngineError[] failures) : IGraphicsBackend
    {
        public List<bool> Validation { get; } = [];

        public string Name => inner.Name;

        public EngineOptions Use(EngineOptions options) => options with { Backends = options.Backends with { Graphics = this } };

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
        {
            Validation.Add(request.Validation);
            return Validation.Count <= failures.Length ? failures[Validation.Count - 1] : inner.CreateDevice(request, adapterIndex, objects);
        }
    }
}
