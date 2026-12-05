using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>The fake backend device's shader module, layout and pipeline members, and their contract checks.</summary>
public sealed partial class FakeBackendDeviceTests
{
    private static readonly byte[] _spirV = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00];

    public static TheoryData<FakeBackendOperation> PipelineOperations() =>
    [
        FakeBackendOperation.CreateShaderModule,
        FakeBackendOperation.CreateBindGroupLayout,
        FakeBackendOperation.CreatePipelineLayout,
        FakeBackendOperation.CreateGraphicsPipeline,
        FakeBackendOperation.CreateComputePipeline,
    ];

    [Theory]
    [MemberData(nameof(PipelineOperations))]
    public void PipelineObject_CreatedRecordedAndDestroyed(FakeBackendOperation operation)
    {
        FakeBackendDevice device = _fixture.CreateDevice();
        PipelineObjects objects = CreatePipelineObjects(device);
        int liveBefore = device.LiveObjectCount;

        ulong id = InvokePipeline(device, operation, objects).Value;

        BackendObjectKind kind = PipelineKindOf(operation);
        Assert.Equal(new FakeBackendCall(operation, kind, id, -1), device.Calls[^1]);
        Assert.Equal(liveBefore + 1, device.LiveObjectCount);
        device.SetDebugName(kind, id, "named"u8);
        device.Destroy(kind, id);
        Assert.Equal(liveBefore, device.LiveObjectCount);
    }

    [Theory]
    [MemberData(nameof(PipelineOperations))]
    public void PipelineObject_ScriptedFailure_ReturnedOnce(FakeBackendOperation operation)
    {
        FakeBackendDevice device = _fixture.CreateDevice();
        PipelineObjects objects = CreatePipelineObjects(device);
        int liveBefore = device.LiveObjectCount;
        var error = new EngineError(ErrorKind.InvalidData, "scripted", nativeCode: -13);
        _fixture.Script.FailNext(operation, error);

        Result<ulong> first = InvokePipeline(device, operation, objects);
        FakeBackendCall failedCall = device.Calls[^1];
        Result<ulong> second = InvokePipeline(device, operation, objects);

        Assert.Equal(error, first.Error);
        Assert.Equal(new FakeBackendCall(operation, PipelineKindOf(operation), 0, -1), failedCall);
        Assert.True(second.IsSuccess, second.ToString());
        Assert.Equal(liveBefore + 1, device.LiveObjectCount);
    }

    [Fact]
    public void CreateShaderModule_WithoutSpirV_ReturnsUnsupported_CreatesNothing()
    {
        FakeBackendDevice device = _fixture.CreateDevice();

        Result<ulong> created = device.CreateShaderModule(new ShaderModuleDescription { Code = Array.Empty<ShaderCode>() });

        Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
        Assert.Equal(new FakeBackendCall(FakeBackendOperation.CreateShaderModule, BackendObjectKind.ShaderModule, 0, -1), device.Calls[^1]);
        Assert.Equal(0, device.LiveObjectCount);
    }

    public static TheoryData<string> PipelineViolations() =>
    [
        "CreatePipelineLayout of a destroyed bind group layout",
        "CreatePipelineLayout of a non-layout id",
        "CreateGraphicsPipeline of a destroyed layout",
        "CreateGraphicsPipeline of a destroyed vertex module",
        "CreateGraphicsPipeline of a destroyed fragment module",
        "CreateComputePipeline of a destroyed layout",
        "CreateComputePipeline of a non-module id",
        "CreatePipelineLayout after Dispose",
        "CreateShaderModule after Dispose",
        "CreateBindGroupLayout after Dispose",
        "CreateGraphicsPipeline after Dispose",
        "CreateComputePipeline after Dispose",
    ];

    [Theory]
    [MemberData(nameof(PipelineViolations))]
    public void PipelineContractViolation_Throws(string violation)
    {
        FakeBackendDevice device = _fixture.CreateDevice();
        PipelineObjects live = CreatePipelineObjects(device);
        PipelineObjects dead = CreatePipelineObjects(device, firstHandleIndex: 30);
        device.Destroy(BackendObjectKind.PipelineLayout, dead.PipelineLayoutId);
        device.Destroy(BackendObjectKind.BindGroupLayout, dead.GroupLayoutId);
        device.Destroy(BackendObjectKind.ShaderModule, dead.ModuleId);
        ulong sampler = device.CreateSampler(new SamplerDescription()).Value;
        GraphicsPipelineDescription graphics = GraphicsPipelineOf(live);
        ComputePipelineDescription compute = ComputePipelineOf(live);
        Action call = violation switch
        {
            "CreatePipelineLayout of a destroyed bind group layout" => () => device.CreatePipelineLayout(PipelineLayoutOf(dead.GroupLayout)),
            "CreatePipelineLayout of a non-layout id" => () => device.CreatePipelineLayout(PipelineLayoutOf(PipelineHandles.NewBindGroupLayoutHandle(Record(BackendObjectKind.BindGroupLayout, sampler, 41)))),
            "CreateGraphicsPipeline of a destroyed layout" => () => device.CreateGraphicsPipeline(graphics with { Layout = dead.PipelineLayout }),
            "CreateGraphicsPipeline of a destroyed vertex module" => () => device.CreateGraphicsPipeline(graphics with { Vertex = new(dead.Module, "main") }),
            "CreateGraphicsPipeline of a destroyed fragment module" => () => device.CreateGraphicsPipeline(graphics with { Fragment = new ShaderStage(dead.Module, "main") }),
            "CreateComputePipeline of a destroyed layout" => () => device.CreateComputePipeline(compute with { Layout = dead.PipelineLayout }),
            "CreateComputePipeline of a non-module id" => () => device.CreateComputePipeline(compute with { Compute = new(PipelineHandles.NewShaderModuleHandle(Record(BackendObjectKind.ShaderModule, sampler, 42)), "main") }),
            "CreatePipelineLayout after Dispose" => AfterDispose(() => device.CreatePipelineLayout(PipelineLayoutOf(live.GroupLayout))),
            "CreateShaderModule after Dispose" => AfterDispose(() => device.CreateShaderModule(Module())),
            "CreateBindGroupLayout after Dispose" => AfterDispose(() => device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() })),
            "CreateGraphicsPipeline after Dispose" => AfterDispose(() => device.CreateGraphicsPipeline(graphics)),
            _ => AfterDispose(() => device.CreateComputePipeline(compute)),
        };
        int callsBefore = device.Calls.Count;

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(call);

        Assert.StartsWith("contract violation: ", exception.Message, StringComparison.Ordinal);
        Assert.Equal(callsBefore, device.Calls.Count);

        Action AfterDispose(Action action)
        {
            device.Dispose();
            return action;
        }
    }

    [Fact]
    public void CreatePipelines_NullDescription_ThrowsArgumentNull()
    {
        FakeBackendDevice device = _fixture.CreateDevice();

        Assert.Throws<ArgumentNullException>(() => device.CreateGraphicsPipeline(null!));
        Assert.Throws<ArgumentNullException>(() => device.CreateComputePipeline(null!));
    }

    private static BackendObjectKind PipelineKindOf(FakeBackendOperation operation) => operation switch
    {
        FakeBackendOperation.CreateShaderModule => BackendObjectKind.ShaderModule,
        FakeBackendOperation.CreateBindGroupLayout => BackendObjectKind.BindGroupLayout,
        FakeBackendOperation.CreatePipelineLayout => BackendObjectKind.PipelineLayout,
        FakeBackendOperation.CreateGraphicsPipeline => BackendObjectKind.GraphicsPipeline,
        _ => BackendObjectKind.ComputePipeline,
    };

    private static ShaderModuleDescription Module() => new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, _spirV) } };

    private static BindGroupLayoutDescription EmptyLayout() => new() { Entries = Array.Empty<BindGroupLayoutEntry>() };

    private static PipelineLayoutDescription PipelineLayoutOf(BindGroupLayoutHandle layout) =>
        new() { BindGroupLayouts = new[] { layout } };

    private static GraphicsPipelineDescription GraphicsPipelineOf(PipelineObjects objects) => new()
    {
        Layout = objects.PipelineLayout,
        Vertex = new(objects.Module, "vertexMain"),
        Fragment = new ShaderStage(objects.Module, "fragmentMain"),
        ColorTargets = new[] { new ColorTargetState(TextureFormat.Rgba8Unorm, null) },
    };

    private static ComputePipelineDescription ComputePipelineOf(PipelineObjects objects) =>
        new() { Layout = objects.PipelineLayout, Compute = new(objects.Module, "main") };

    private static Result<ulong> InvokePipeline(FakeBackendDevice device, FakeBackendOperation operation, PipelineObjects objects) => operation switch
    {
        FakeBackendOperation.CreateShaderModule => device.CreateShaderModule(Module()),
        FakeBackendOperation.CreateBindGroupLayout => device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture) },
        }),
        FakeBackendOperation.CreatePipelineLayout => device.CreatePipelineLayout(PipelineLayoutOf(objects.GroupLayout)),
        FakeBackendOperation.CreateGraphicsPipeline => device.CreateGraphicsPipeline(GraphicsPipelineOf(objects)),
        _ => device.CreateComputePipeline(ComputePipelineOf(objects)),
    };

    // The objects the pipeline members' descriptions refer to, each recorded in the table under a handle of its own, as
    // the front end records them.
    private PipelineObjects CreatePipelineObjects(FakeBackendDevice device, uint firstHandleIndex = 20)
    {
        ulong groupLayoutId = device.CreateBindGroupLayout(EmptyLayout()).Value;
        BindGroupLayoutHandle groupLayout = PipelineHandles.NewBindGroupLayoutHandle(Record(BackendObjectKind.BindGroupLayout, groupLayoutId, firstHandleIndex));
        ulong moduleId = device.CreateShaderModule(Module()).Value;
        ShaderModuleHandle module = PipelineHandles.NewShaderModuleHandle(Record(BackendObjectKind.ShaderModule, moduleId, firstHandleIndex));
        ulong pipelineLayoutId = device.CreatePipelineLayout(PipelineLayoutOf(groupLayout)).Value;
        PipelineLayoutHandle pipelineLayout = PipelineHandles.NewPipelineLayoutHandle(Record(BackendObjectKind.PipelineLayout, pipelineLayoutId, firstHandleIndex));
        return new PipelineObjects(groupLayout, groupLayoutId, module, moduleId, pipelineLayout, pipelineLayoutId);
    }

    // Records an id in the table under a new handle of the kind, as the front end does.
    private Handle Record(BackendObjectKind kind, ulong id, uint handleIndex)
    {
        var handle = new Handle(handleIndex, 1);
        GraphicsInternals.SetEntry(_fixture.Objects, kind, handle, id);
        return handle;
    }

    private sealed record PipelineObjects(
        BindGroupLayoutHandle GroupLayout,
        ulong GroupLayoutId,
        ShaderModuleHandle Module,
        ulong ModuleId,
        PipelineLayoutHandle PipelineLayout,
        ulong PipelineLayoutId);

    /// <summary>
    /// The internal handle constructors these tests need, reached as <see cref="GraphicsInternals"/> reaches its members:
    /// each accessor binds when first called, so a renamed constructor fails its test with
    /// <see cref="MissingMethodException"/>.
    /// </summary>
    private static class PipelineHandles
    {
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        public static extern BindGroupLayoutHandle NewBindGroupLayoutHandle(Handle value);

        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        public static extern ShaderModuleHandle NewShaderModuleHandle(Handle value);

        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        public static extern PipelineLayoutHandle NewPipelineLayoutHandle(Handle value);
    }
}
