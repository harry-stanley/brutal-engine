using System;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Pipelines;

/// <summary>
/// Creating shader modules, layouts and pipelines through the device, against the fake backend (docs/design/graphics.md
/// sections 7 and 8): each kind's backend call, name, deferred destruction and leak report, and the rules that need the
/// device's limits or live objects.
/// </summary>
public sealed partial class PipelineCreationTests : IDisposable
{
    // The smallest structurally valid SPIR-V: the magic number (little-endian), then a version word.
    private static readonly byte[] _spirV = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00];

    private readonly DeviceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    public static TheoryData<string, string?> EachKind() => new()
    {
        { "ShaderModule", "Sprite shader" },
        { "ShaderModule", null },
        { "ShaderModule", "" },
        { "BindGroupLayout", "Material layout" },
        { "BindGroupLayout", null },
        { "PipelineLayout", "Sprite layout" },
        { "PipelineLayout", null },
    };

    [Theory]
    [MemberData(nameof(EachKind))]
    public void EachKind_CreatedNamedDestroyed(string kind, string? debugName)
    {
        var counting = new CountingBackend(_fixture.Backend);
        using GraphicsDevice device = GraphicsDevice.Create(counting, _fixture.Options()).Value;
        FakeBackendDevice backend = _fixture.BackendDevice;
        BackendObjectKind expectedKind = Enum.Parse<BackendObjectKind>(kind);
        Made made = Make(device, expectedKind, debugName);

        // Exactly one backend creation, of this kind, whose id the table resolves the new handle to.
        FakeBackendCall create = Assert.Single(backend.Calls.Skip(made.CallsBefore), call => call.Operation != FakeBackendOperation.SetDebugName);
        Assert.Equal((CreateOperation(expectedKind), (BackendObjectKind?)expectedKind), (create.Operation, create.Kind));
        Assert.Equal(create.Id, made.TableId(backend.Objects));
        (BackendObjectKind, ulong, string)[] expectedNames = string.IsNullOrEmpty(debugName)
            ? []
            : [(expectedKind, create.Id, Convert.ToHexString(Encoding.UTF8.GetBytes(debugName)))];
        Assert.Equal(expectedNames, counting.LastDevice!.Names.Where(name => name.Id == create.Id).Select(name => (name.Kind, name.Id, Convert.ToHexString(name.Utf8Name))));

        // The leak report lists it, last (created after its prerequisites).
        GpuResourceLeakException leaks = Assert.Throws<GpuResourceLeakException>(device.ThrowIfLeaks);
        Assert.EndsWith($"{kind} '{debugName}'.", leaks.Message, StringComparison.Ordinal);

        // Destroyed in an open frame: the handle is stale at once, the backend object only once that frame completed.
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        made.Destroy();
        Assert.Throws<StaleHandleException>(() => made.TableId(backend.Objects));
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.DoesNotContain(backend.Calls, call => call.Operation == FakeBackendOperation.Destroy && call.Id == create.Id);
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Single(backend.Calls, call => call.Operation == FakeBackendOperation.Destroy && call.Id == create.Id && call.Kind == expectedKind);

        made.DestroyPrerequisites();
        device.ThrowIfLeaks();
    }

    public static TheoryData<string> BackendFailureKinds() => ["ShaderModule", "BindGroupLayout", "PipelineLayout"];

    [Theory]
    [MemberData(nameof(BackendFailureKinds))]
    public void Create_BackendFailure_ReturnedUnchanged_CreatesNothing(string kind)
    {
        GraphicsDevice device = _fixture.Create();
        BackendObjectKind objectKind = Enum.Parse<BackendObjectKind>(kind);
        Prerequisites prerequisites = CreatePrerequisites(device);
        var error = new EngineError(ErrorKind.InvalidData, "the driver rejected it", nativeCode: -13);
        _fixture.Script.FailNext(CreateOperation(objectKind), error);

        EngineError returned = Assert.IsType<EngineError>(CreateOnly(device, objectKind, prerequisites, "Failing").Error);

        Assert.Equal(error, returned);
        Assert.False(device.IsLost);
        Assert.Equal(prerequisites.LiveCount, _fixture.BackendDevice.LiveObjectCount);
        prerequisites.Destroy(device);
    }

    [Theory]
    [MemberData(nameof(BackendFailureKinds))]
    public void Create_BackendLoss_MarksDeviceLost_ThenRefusesWithoutBackendCall(string kind)
    {
        GraphicsDevice device = _fixture.Create();
        BackendObjectKind objectKind = Enum.Parse<BackendObjectKind>(kind);
        Prerequisites prerequisites = CreatePrerequisites(device);
        string? lostIn = null;
        device.DeviceLost += (_, args) => lostIn = args.Operation;
        _fixture.Script.FailNext(CreateOperation(objectKind), new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));

        Result first = CreateOnly(device, objectKind, prerequisites, "Lost");
        int callsAfterLoss = _fixture.BackendDevice.Calls.Count;
        Result second = CreateOnly(device, objectKind, prerequisites, "Refused");

        Assert.Equal((ErrorKind.Unavailable, -4), (first.Error.Kind, first.Error.NativeCode));
        Assert.Equal($"Create{kind}", lostIn);
        Assert.True(device.IsLost);
        Assert.Equal((ErrorKind.Unavailable, -4), (second.Error.Kind, second.Error.NativeCode));
        Assert.Contains($"GraphicsDevice.Create{kind}", second.Error.Message, StringComparison.Ordinal);
        Assert.Equal(callsAfterLoss, _fixture.BackendDevice.Calls.Count);
    }

    [Fact]
    public void CreateShaderModule_NoFormatTheBackendConsumes_ReturnsUnsupported()
    {
        GraphicsDevice device = _fixture.Create();

        Result<ShaderModuleHandle> created = device.CreateShaderModule(new ShaderModuleDescription { Code = Array.Empty<ShaderCode>() });

        Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
        Assert.Equal(0, _fixture.BackendDevice.LiveObjectCount);
    }

    public static TheoryData<string, Type> InvalidDescriptions() => new()
    {
        { "ShaderModule bad magic", typeof(ArgumentException) },
        { "ShaderModule format out of range", typeof(ArgumentOutOfRangeException) },
        { "BindGroupLayout duplicate binding", typeof(ArgumentException) },
        { "BindGroupLayout count 0", typeof(ArgumentOutOfRangeException) },
        { "PipelineLayout push size not a multiple of 4", typeof(ArgumentException) },
        { "PipelineLayout null layout", typeof(ArgumentException) },
        { "PipelineLayout destroyed layout", typeof(StaleHandleException) },
        // Every layout is checked, not only the first.
        { "PipelineLayout live then null layout", typeof(ArgumentException) },
        { "PipelineLayout live then destroyed layout", typeof(StaleHandleException) },
        // Misuse throws on a lost device too: the handles are checked before the lost refusal.
        { "PipelineLayout destroyed layout on a lost device", typeof(StaleHandleException) },
    };

    [Theory]
    [MemberData(nameof(InvalidDescriptions))]
    public void Create_InvalidDescription_ThrowsBeforeTheBackend(string row, Type expected)
    {
        GraphicsDevice device = _fixture.Create();
        BindGroupLayoutHandle live = device.CreateBindGroupLayout(Layout()).Value;
        BindGroupLayoutHandle destroyed = device.CreateBindGroupLayout(Layout()).Value;
        device.Destroy(destroyed);
        if (row.EndsWith("on a lost device", StringComparison.Ordinal))
        {
            _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
            _ = device.CreateSampler(new SamplerDescription());
            Assert.True(device.IsLost);
        }

        int callsBefore = _fixture.BackendDevice.Calls.Count;
        Action create = row switch
        {
            "ShaderModule bad magic" => () => device.CreateShaderModule(Module([0x01, 0x02, 0x23, 0x07])),
            "ShaderModule format out of range" => () => device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new((ShaderCodeFormat)1, _spirV) } }),
            "BindGroupLayout duplicate binding" => () => device.CreateBindGroupLayout(Layout(new(0, ShaderStages.Vertex, BindingType.UniformBuffer), new(0, ShaderStages.Fragment, BindingType.Sampler))),
            "BindGroupLayout count 0" => () => device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(0, ShaderStages.Vertex, BindingType.UniformBuffer, Count: 0))),
            "PipelineLayout push size not a multiple of 4" => () => device.CreatePipelineLayout(PipelineLayout([], new PushConstantRange(ShaderStages.Vertex, 6))),
            "PipelineLayout null layout" => () => device.CreatePipelineLayout(PipelineLayout([default])),
            "PipelineLayout live then null layout" => () => device.CreatePipelineLayout(PipelineLayout([live, default])),
            "PipelineLayout live then destroyed layout" => () => device.CreatePipelineLayout(PipelineLayout([live, destroyed])),
            _ => () => device.CreatePipelineLayout(PipelineLayout([destroyed])),
        };

        Exception thrown = Assert.Throws(expected, create);

        if (thrown is ArgumentException argument)
        {
            Assert.Equal("description", argument.ParamName);
        }

        if (thrown is StaleHandleException stale)
        {
            Assert.Equal(destroyed.Value, stale.Handle);
        }

        Assert.Equal(callsBefore, _fixture.BackendDevice.Calls.Count);
    }

    public static TheoryData<string, int, int, bool> LiveRules() => new()
    {
        // Rule, the device's limit, the description's value, whether it is accepted. Real-hardware limits (4 groups, 128
        // push-constant bytes), a device at the floor (1 group) and a large one.
        { "MaxBindGroups", 4, 0, true },
        { "MaxBindGroups", 4, 4, true },
        { "MaxBindGroups", 4, 5, false },
        { "MaxBindGroups", 1, 1, true },
        { "MaxBindGroups", 1, 2, false },
        { "MaxBindGroups", 8, 8, true },
        { "MaxPushConstantBytes", 128, 0, true },
        { "MaxPushConstantBytes", 128, 128, true },
        { "MaxPushConstantBytes", 128, 132, false },
        { "MaxPushConstantBytes", 256, 256, true },
        { "MaxPushConstantBytes", 256, 260, false },
    };

    [Theory]
    [MemberData(nameof(LiveRules))]
    public void LiveRules_Table(string rule, int limit, int value, bool accepted)
    {
        GraphicsLimits limits = FakeBackendScript.DefaultCapabilities.Limits;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities with
        {
            Limits = rule switch
            {
                "MaxBindGroups" => limits with { MaxBindGroups = limit },
                _ => limits with { MaxPushConstantBytes = limit },
            },
        };
        GraphicsDevice device = _fixture.Create();
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(Layout()).Value;
        PipelineLayoutDescription description = rule switch
        {
            "MaxBindGroups" => PipelineLayout([.. Enumerable.Repeat(layout, value)], debugName: "Rows"),
            _ => PipelineLayout([], new PushConstantRange(ShaderStages.Vertex, value), "Rows"),
        };
        int liveBefore = _fixture.BackendDevice.LiveObjectCount;

        if (accepted)
        {
            device.Destroy(device.CreatePipelineLayout(description).Value);
        }
        else
        {
            ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => device.CreatePipelineLayout(description));
            Assert.Equal("description", thrown.ParamName);
            Assert.Contains(rule, thrown.Message, StringComparison.Ordinal);
            Assert.Contains("'Rows'", thrown.Message, StringComparison.Ordinal);
            Assert.Equal(liveBefore, _fixture.BackendDevice.LiveObjectCount);
        }

        device.Destroy(layout);
    }

    private static FakeBackendOperation CreateOperation(BackendObjectKind kind) => kind switch
    {
        BackendObjectKind.ShaderModule => FakeBackendOperation.CreateShaderModule,
        BackendObjectKind.BindGroupLayout => FakeBackendOperation.CreateBindGroupLayout,
        _ => FakeBackendOperation.CreatePipelineLayout,
    };

    private static ShaderModuleDescription Module(byte[] code, string? debugName = null) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = debugName };

    private static BindGroupLayoutDescription Layout(params BindGroupLayoutEntry[] entries) => new() { Entries = entries };

    private static PipelineLayoutDescription PipelineLayout(BindGroupLayoutHandle[] layouts, PushConstantRange pushConstants = default, string? debugName = null) =>
        new() { BindGroupLayouts = layouts, PushConstants = pushConstants, DebugName = debugName };

    private Prerequisites CreatePrerequisites(GraphicsDevice device)
    {
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.Sampler))).Value;
        return new Prerequisites(layout, _fixture.BackendDevice.LiveObjectCount);
    }

    private static Result CreateOnly(GraphicsDevice device, BackendObjectKind kind, Prerequisites prerequisites, string? debugName) => kind switch
    {
        BackendObjectKind.ShaderModule => Untyped(device.CreateShaderModule(Module(_spirV, debugName))),
        BackendObjectKind.BindGroupLayout => Untyped(device.CreateBindGroupLayout(Layout() with { DebugName = debugName })),
        _ => Untyped(device.CreatePipelineLayout(PipelineLayout([prerequisites.GroupLayout], new PushConstantRange(ShaderStages.Vertex, 16), debugName))),
    };

    private static Result Untyped<T>(Result<T> result) => result.TryGetError(out EngineError error) ? error : Result.Success;

    private Made Make(GraphicsDevice device, BackendObjectKind kind, string? debugName)
    {
        Prerequisites prerequisites = CreatePrerequisites(device);
        int callsBefore = _fixture.BackendDevice.Calls.Count;
        void Cleanup() => prerequisites.Destroy(device);
        switch (kind)
        {
            case BackendObjectKind.ShaderModule:
                ShaderModuleHandle module = device.CreateShaderModule(Module(_spirV, debugName)).Value;
                return new Made(callsBefore, objects => objects.GetId(module), () => device.Destroy(module), Cleanup);
            case BackendObjectKind.BindGroupLayout:
                BindGroupLayoutHandle layout = device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(1, ShaderStages.Vertex, BindingType.UniformBuffer)) with { DebugName = debugName }).Value;
                return new Made(callsBefore, objects => objects.GetId(layout), () => device.Destroy(layout), Cleanup);
            default:
                PipelineLayoutHandle pipelineLayout = device.CreatePipelineLayout(PipelineLayout([prerequisites.GroupLayout], debugName: debugName)).Value;
                return new Made(callsBefore, objects => objects.GetId(pipelineLayout), () => device.Destroy(pipelineLayout), Cleanup);
        }
    }

    /// <summary>The objects a kind's creation needs, made first, and the backend's live count once they exist.</summary>
    private sealed record Prerequisites(BindGroupLayoutHandle GroupLayout, int LiveCount)
    {
        public void Destroy(GraphicsDevice device) => device.Destroy(GroupLayout);
    }

    /// <summary>A created object: the backend calls before it, its table lookup and its destruction.</summary>
    private sealed record Made(int CallsBefore, Func<BackendObjectTable, ulong> TableId, Action Destroy, Action DestroyPrerequisites);
}
