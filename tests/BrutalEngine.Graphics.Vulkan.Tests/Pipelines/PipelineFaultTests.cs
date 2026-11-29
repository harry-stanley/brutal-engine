using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Pipeline creation failures: injected through the fault injector on real devices of one shared validated instance
/// (<see cref="GpuResourceFixture"/>), and returned by a scripted seam, which pins how many native calls ran whatever
/// adapters the host has. Every code that isn't out of memory or a lost device is the driver rejecting the pipeline,
/// <see cref="ErrorKind.InvalidData"/> (docs/design/graphics-vulkan.md section 13's override).
/// </summary>
public sealed class PipelineFaultTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // The pipeline kind, the result, its kind and whether the gate is marked lost.
    public static TheoryData<string, VkResult, ErrorKind, bool> Faults
    {
        get
        {
            TheoryData<string, VkResult, ErrorKind, bool> rows = [];
            foreach (string kind in Kinds)
            {
                rows.Add(kind, VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false);
                rows.Add(kind, VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false);
                rows.Add(kind, VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true);
                rows.Add(kind, VkResult.ErrorUnknown, ErrorKind.InvalidData, false);
                rows.Add(kind, VkResult.ErrorInitializationFailed, ErrorKind.InvalidData, false);
                rows.Add(kind, VkResult.ErrorInvalidShaderNV, ErrorKind.InvalidData, false);
            }

            return rows;
        }
    }

    private static string[] Kinds => ["compute", "graphics"];

    // Nothing is created, and the fault fires once, so the next creation reaches the driver and succeeds.
    [Theory]
    [Trait("Category", "Gpu")]
    [MemberData(nameof(Faults))]
    public void Create_Injected_MapsKind(string kind, VkResult code, ErrorKind expected, bool lost)
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            VulkanCallGate gate = new();
            using RealPipelines real = new(gpu.Core, gate);
            Kind factory = Real(kind, real);
            VulkanFaultInjector faults = new();
            faults.FailNth(factory.Call, 1, code);
            gate.Faults = faults;

            Result<ulong> result = factory.Create("injected");

            Assert.Equal(new EngineError(expected, factory.Failed, (int)code), result.Error);
            Assert.Equal((lost, 0), (gate.IsLost, factory.Table.Count));
            Result<ulong> after = factory.Create("after");
            Assert.True(after.IsSuccess, $"{gpu.Name}: {after}");
            Assert.True(factory.Destroy(after.Value));
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // The same codes returned by the driver itself: one native call, nothing kept, destroyed or named.
    [Theory]
    [MemberData(nameof(Faults))]
    public void Create_NativeFailure_MapsKind(string kind, VkResult code, ErrorKind expected, bool lost)
    {
        ScriptedPipelines scripted = new();
        Kind factory = Scripted(kind, scripted);
        scripted.Native.Result = code;

        Result<ulong> result = factory.Create("failed");

        Assert.Equal(new EngineError(expected, factory.Failed, (int)code), result.Error);
        Assert.Equal(lost, scripted.Gate.IsLost);
        Assert.Equal((1, 0), (factory.Calls(), factory.Table.Count));
        Assert.Empty(scripted.Native.Destroyed);
        Assert.Empty(scripted.Native.ObjectNames);
    }

    // Occurrence 1 replaces the first call, which never reaches the seam; occurrence 2 the second, after one call.
    [Theory]
    [InlineData("compute", 1)]
    [InlineData("compute", 2)]
    [InlineData("graphics", 1)]
    [InlineData("graphics", 2)]
    public void Create_InjectedOccurrence_SkipsOnlyThatCall(string kind, int occurrence)
    {
        ScriptedPipelines scripted = new();
        Kind factory = Scripted(kind, scripted);
        scripted.Faults.FailNth(factory.Call, occurrence, VkResult.ErrorDeviceLost);
        for (int i = 1; i < occurrence; i++)
        {
            Assert.True(factory.Create("first").IsSuccess);
        }

        Result<ulong> result = factory.Create("injected");

        Assert.Equal(new EngineError(ErrorKind.Unavailable, factory.Failed, (int)VkResult.ErrorDeviceLost), result.Error);
        Assert.True(scripted.Gate.IsLost);
        Assert.Equal((occurrence - 1, occurrence - 1, occurrence - 1), (factory.Calls(), factory.Table.Count, scripted.Native.ObjectNames.Count));
        Assert.True(factory.Create(null).IsSuccess);
        Assert.Equal(occurrence, factory.Calls());
    }

    private static Kind Real(string kind, RealPipelines real) => kind switch
    {
        "compute" => Compute(real.ComputeFactory(), real.ComputeLayout, real.Compute, () => 0),
        "graphics" => Graphics(real.GraphicsFactory(), real.GraphicsObjects, () => 0),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a pipeline kind."),
    };

    private static Kind Scripted(string kind, ScriptedPipelines scripted) => kind switch
    {
        "compute" => Compute(scripted.ComputeFactory(), scripted.Layout, scripted.Compute, () => scripted.Native.ComputeCalls),
        "graphics" => Graphics(scripted.GraphicsFactory(), scripted.GraphicsObjects, () => scripted.Native.GraphicsCalls),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a pipeline kind."),
    };

    private static Kind Compute(ComputePipelineFactory factory, ulong layout, ulong module, Func<int> calls) => new(
        VulkanCall.CreateComputePipelines,
        "vkCreateComputePipelines failed",
        name => factory.Create(ComputePipelineFactoryTests.Description(name), layout, module),
        factory.Destroy,
        factory.Table,
        calls);

    private static Kind Graphics(GraphicsPipelineFactory factory, GraphicsPipelineFactory.Objects objects, Func<int> calls) => new(
        VulkanCall.CreateGraphicsPipelines,
        "vkCreateGraphicsPipelines failed",
        name => factory.Create(GraphicsPipelineFactoryTests.FullState(name), objects),
        factory.Destroy,
        factory.Table,
        calls);

    // One pipeline kind's factory, its call and the message of its failures.
    private sealed record Kind(VulkanCall Call, string Failed, Func<string?, Result<ulong>> Create, Func<ulong, bool> Destroy, ObjectTable<PipelineCache.Entry> Table, Func<int> Calls);
}
