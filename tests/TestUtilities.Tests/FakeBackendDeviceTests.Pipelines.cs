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
        "CreatePipelineLayout after Dispose",
        "CreateShaderModule after Dispose",
        "CreateBindGroupLayout after Dispose",
    ];

    [Theory]
    [MemberData(nameof(PipelineViolations))]
    public void PipelineContractViolation_Throws(string violation)
    {
        FakeBackendDevice device = _fixture.CreateDevice();
        PipelineObjects objects = CreatePipelineObjects(device);
        ulong destroyedLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() }).Value;
        device.Destroy(BackendObjectKind.BindGroupLayout, destroyedLayout);
        ulong sampler = device.CreateSampler(new SamplerDescription()).Value;
        Action call = violation switch
        {
            "CreatePipelineLayout of a destroyed bind group layout" => () => device.CreatePipelineLayout(PipelineLayoutOf(Record(BackendObjectKind.BindGroupLayout, destroyedLayout, 40))),
            "CreatePipelineLayout of a non-layout id" => () => device.CreatePipelineLayout(PipelineLayoutOf(Record(BackendObjectKind.BindGroupLayout, sampler, 41))),
            "CreatePipelineLayout after Dispose" => AfterDispose(() => device.CreatePipelineLayout(PipelineLayoutOf(objects.GroupLayout))),
            "CreateShaderModule after Dispose" => AfterDispose(() => device.CreateShaderModule(Module())),
            _ => AfterDispose(() => device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() })),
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

    private static BackendObjectKind PipelineKindOf(FakeBackendOperation operation) => operation switch
    {
        FakeBackendOperation.CreateShaderModule => BackendObjectKind.ShaderModule,
        FakeBackendOperation.CreateBindGroupLayout => BackendObjectKind.BindGroupLayout,
        _ => BackendObjectKind.PipelineLayout,
    };

    private static ShaderModuleDescription Module() => new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, _spirV) } };

    private static PipelineLayoutDescription PipelineLayoutOf(BindGroupLayoutHandle layout) =>
        new() { BindGroupLayouts = new[] { layout } };

    private static Result<ulong> InvokePipeline(FakeBackendDevice device, FakeBackendOperation operation, PipelineObjects objects) => operation switch
    {
        FakeBackendOperation.CreateShaderModule => device.CreateShaderModule(Module()),
        FakeBackendOperation.CreateBindGroupLayout => device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture) },
        }),
        _ => device.CreatePipelineLayout(PipelineLayoutOf(objects.GroupLayout)),
    };

    // The objects the pipeline members' descriptions refer to, each recorded in the table under a handle of its own.
    private PipelineObjects CreatePipelineObjects(FakeBackendDevice device)
    {
        ulong layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() }).Value;
        return new PipelineObjects(Record(BackendObjectKind.BindGroupLayout, layout, 20));
    }

    // Records an id in the table under a new handle of the kind, as the front end does, and returns the typed handle.
    private BindGroupLayoutHandle Record(BackendObjectKind kind, ulong id, uint handleIndex)
    {
        var handle = new Handle(handleIndex, 1);
        GraphicsInternals.SetEntry(_fixture.Objects, kind, handle, id);
        return PipelineHandles.NewBindGroupLayoutHandle(handle);
    }

    private sealed record PipelineObjects(BindGroupLayoutHandle GroupLayout);

    /// <summary>
    /// The internal handle constructors these tests need, reached as <see cref="GraphicsInternals"/> reaches its members:
    /// each accessor binds when first called, so a renamed constructor fails its test with
    /// <see cref="MissingMethodException"/>.
    /// </summary>
    private static class PipelineHandles
    {
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        public static extern BindGroupLayoutHandle NewBindGroupLayoutHandle(Handle value);
    }
}
