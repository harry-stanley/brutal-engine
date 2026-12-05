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
/// Creating shader modules, layouts, pipelines and persistent bind groups through the device, against the fake backend
/// (docs/design/graphics.md sections 7 and 8): each kind's backend call, name, deferred destruction and leak report, and
/// the rules that need the device's limits, format support or live objects. Frame groups and the bind group rules that
/// need no limit are in BindGroupTests.
/// </summary>
public sealed partial class PipelineCreationTests : IDisposable
{
    // Every FormatSupport flag.
    private const FormatSupport AllSupport = (FormatSupport)511;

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
        { "GraphicsPipeline", "Sprites" },
        { "GraphicsPipeline", null },
        { "ComputePipeline", "Particles" },
        { "ComputePipeline", null },
        { "BindGroup", "Material" },
        { "BindGroup", null },
    };

    [Theory]
    [MemberData(nameof(EachKind))]
    public void EachKind_CreatedNamedDestroyed(string kind, string? debugName)
    {
        var counting = new CountingBackend(_fixture.Backend);
        using GraphicsDevice device = GraphicsDevice.Create(counting, _fixture.Options()).Value;
        FakeBackendDevice backend = _fixture.BackendDevice;
        BackendObjectKind expectedKind = Enum.Parse<BackendObjectKind>(kind);
        Prerequisites prerequisites = CreatePrerequisites(device);
        int callsBefore = backend.Calls.Count;
        Made made = Make(device, expectedKind, prerequisites, debugName);

        // Exactly one backend creation, of this kind, whose id the table resolves the new handle to.
        FakeBackendCall create = Assert.Single(backend.Calls.Skip(callsBefore), call => call.Operation is not (FakeBackendOperation.SetDebugName or FakeBackendOperation.GetFormatSupport));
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

        prerequisites.Destroy(device);
        device.ThrowIfLeaks();
    }

    public static TheoryData<string> CreatedKinds() => ["ShaderModule", "BindGroupLayout", "PipelineLayout", "GraphicsPipeline", "ComputePipeline", "BindGroup"];

    [Theory]
    [MemberData(nameof(CreatedKinds))]
    public void Create_BackendFailure_ReturnedUnchanged_CreatesNothing(string kind)
    {
        GraphicsDevice device = _fixture.Create();
        BackendObjectKind objectKind = Enum.Parse<BackendObjectKind>(kind);
        Prerequisites prerequisites = CreatePrerequisites(device);
        int liveBefore = _fixture.BackendDevice.LiveObjectCount;
        var error = new EngineError(ErrorKind.InvalidData, "the driver rejected it", nativeCode: -13);
        _fixture.Script.FailNext(CreateOperation(objectKind), error);

        Result created = CreateOnly(device, objectKind, prerequisites, "Failing");

        Assert.Equal(error, created.Error);
        Assert.False(device.IsLost);
        Assert.Equal(liveBefore, _fixture.BackendDevice.LiveObjectCount);
        Assert.Equal(Prerequisites.Count, device.Statistics.LiveObjects);
        prerequisites.Destroy(device);
    }

    [Theory]
    [MemberData(nameof(CreatedKinds))]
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
        { "GraphicsPipeline null description", typeof(ArgumentNullException) },
        { "GraphicsPipeline empty entry point", typeof(ArgumentException) },
        { "GraphicsPipeline sample count 3", typeof(ArgumentOutOfRangeException) },
        { "GraphicsPipeline null layout", typeof(ArgumentException) },
        { "GraphicsPipeline destroyed layout", typeof(StaleHandleException) },
        { "GraphicsPipeline destroyed vertex module", typeof(StaleHandleException) },
        { "GraphicsPipeline destroyed fragment module", typeof(StaleHandleException) },
        { "ComputePipeline null description", typeof(ArgumentNullException) },
        { "ComputePipeline empty entry point", typeof(ArgumentException) },
        { "ComputePipeline destroyed layout", typeof(StaleHandleException) },
        { "ComputePipeline null module", typeof(ArgumentException) },
        { "ComputePipeline destroyed module", typeof(StaleHandleException) },
        // Every layout is checked, not only the first.
        { "PipelineLayout live then null layout", typeof(ArgumentException) },
        { "PipelineLayout live then destroyed layout", typeof(StaleHandleException) },
        // Misuse throws on a lost device too: the description, limits and handles are checked before the lost refusal.
        { "PipelineLayout destroyed layout on a lost device", typeof(StaleHandleException) },
        { "GraphicsPipeline destroyed layout on a lost device", typeof(StaleHandleException) },
        { "GraphicsPipeline 9 color targets on a lost device", typeof(ArgumentOutOfRangeException) },
        { "ComputePipeline destroyed module on a lost device", typeof(StaleHandleException) },
    };

    [Theory]
    [MemberData(nameof(InvalidDescriptions))]
    public void Create_InvalidDescription_ThrowsBeforeTheBackend(string row, Type expected)
    {
        GraphicsDevice device = _fixture.Create();
        Prerequisites live = CreatePrerequisites(device);
        Prerequisites dead = CreatePrerequisites(device);
        dead.Destroy(device);
        if (row.EndsWith("on a lost device", StringComparison.Ordinal))
        {
            _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
            _ = device.CreateSampler(new SamplerDescription());
            Assert.True(device.IsLost);
        }

        int callsBefore = _fixture.BackendDevice.Calls.Count;
        GraphicsPipelineDescription pipeline = Pipeline(live);
        var compute = new ComputePipelineDescription { Layout = live.PipelineLayout, Compute = new(live.Module, "main") };
        Action create = row switch
        {
            "ShaderModule bad magic" => () => device.CreateShaderModule(Module([0x01, 0x02, 0x23, 0x07])),
            "ShaderModule format out of range" => () => device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new((ShaderCodeFormat)1, _spirV) } }),
            "BindGroupLayout duplicate binding" => () => device.CreateBindGroupLayout(Layout(new(0, ShaderStages.Vertex, BindingType.UniformBuffer), new(0, ShaderStages.Fragment, BindingType.Sampler))),
            "BindGroupLayout count 0" => () => device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(0, ShaderStages.Vertex, BindingType.UniformBuffer, Count: 0))),
            "PipelineLayout push size not a multiple of 4" => () => device.CreatePipelineLayout(PipelineLayout([], new PushConstantRange(ShaderStages.Vertex, 6))),
            "PipelineLayout null layout" => () => device.CreatePipelineLayout(PipelineLayout([default])),
            "PipelineLayout live then null layout" => () => device.CreatePipelineLayout(PipelineLayout([live.GroupLayout, default])),
            "PipelineLayout live then destroyed layout" => () => device.CreatePipelineLayout(PipelineLayout([live.GroupLayout, dead.GroupLayout])),
            "PipelineLayout destroyed layout" or "PipelineLayout destroyed layout on a lost device" => () => device.CreatePipelineLayout(PipelineLayout([dead.GroupLayout])),
            "GraphicsPipeline null description" => () => device.CreateGraphicsPipeline(null!),
            "GraphicsPipeline empty entry point" => () => device.CreateGraphicsPipeline(pipeline with { Vertex = new(live.Module, "") }),
            "GraphicsPipeline sample count 3" => () => device.CreateGraphicsPipeline(pipeline with { SampleCount = 3 }),
            "GraphicsPipeline null layout" => () => device.CreateGraphicsPipeline(pipeline with { Layout = default }),
            "GraphicsPipeline destroyed layout" or "GraphicsPipeline destroyed layout on a lost device" => () => device.CreateGraphicsPipeline(pipeline with { Layout = dead.PipelineLayout }),
            "GraphicsPipeline 9 color targets on a lost device" => () => device.CreateGraphicsPipeline(pipeline with { ColorTargets = Enumerable.Repeat(pipeline.ColorTargets.Span[0], 9).ToArray() }),
            "GraphicsPipeline destroyed vertex module" => () => device.CreateGraphicsPipeline(pipeline with { Vertex = new(dead.Module, "main") }),
            "GraphicsPipeline destroyed fragment module" => () => device.CreateGraphicsPipeline(pipeline with { Fragment = new ShaderStage(dead.Module, "main") }),
            "ComputePipeline null description" => () => device.CreateComputePipeline(null!),
            "ComputePipeline empty entry point" => () => device.CreateComputePipeline(compute with { Compute = new(live.Module, null!) }),
            "ComputePipeline destroyed layout" => () => device.CreateComputePipeline(compute with { Layout = dead.PipelineLayout }),
            "ComputePipeline null module" => () => device.CreateComputePipeline(compute with { Compute = new(default, "main") }),
            _ => () => device.CreateComputePipeline(compute with { Compute = new(dead.Module, "main") }),
        };

        Exception thrown = Assert.Throws(expected, create);

        if (thrown is ArgumentException argument)
        {
            Assert.Equal("description", argument.ParamName);
        }

        if (thrown is StaleHandleException stale)
        {
            // The exception names the handle that was rejected.
            Handle rejected = row.StartsWith("PipelineLayout", StringComparison.Ordinal) ? dead.GroupLayout.Value
                : row.Contains("layout", StringComparison.Ordinal) ? dead.PipelineLayout.Value
                : dead.Module.Value;
            Assert.Equal(rejected, stale.Handle);
        }

        Assert.Equal(callsBefore, _fixture.BackendDevice.Calls.Count);
        live.Destroy(device);
    }

    public static TheoryData<string, int, string, string?> LiveRules() => new()
    {
        // Row, the number the row varies (a group, byte or target count; 0 for the others), the expected outcome ("ok", an
        // exception type or an ErrorKind), and a part of the message. Limits at their usual values (4 groups, 128
        // push-constant bytes, 8 color targets), at the floor (1) and above; format support and sample counts against
        // the script.
        { "MaxBindGroups 4", 0, "ok", null },
        { "MaxBindGroups 4", 4, "ok", null },
        { "MaxBindGroups 4", 5, nameof(ArgumentOutOfRangeException), "BindGroupLayouts is 5, above the device's MaxBindGroups (4)" },
        { "MaxBindGroups 1", 1, "ok", null },
        { "MaxBindGroups 1", 2, nameof(ArgumentOutOfRangeException), "MaxBindGroups (1)" },
        { "MaxBindGroups 8", 8, "ok", null },
        { "MaxPushConstantBytes 128", 0, "ok", null },
        { "MaxPushConstantBytes 128", 128, "ok", null },
        { "MaxPushConstantBytes 128", 132, nameof(ArgumentOutOfRangeException), "PushConstants.Size is 132, above the device's MaxPushConstantBytes (128)" },
        { "MaxPushConstantBytes 256", 256, "ok", null },
        { "MaxPushConstantBytes 256", 260, nameof(ArgumentOutOfRangeException), "MaxPushConstantBytes (256)" },
        { "MaxColorTargets 8", 8, "ok", null },
        { "MaxColorTargets 8", 9, nameof(ArgumentOutOfRangeException), "ColorTargets is 9, above the device's MaxColorTargets (8)" },
        { "MaxColorTargets 1", 1, "ok", null },
        { "MaxColorTargets 1", 2, nameof(ArgumentOutOfRangeException), "MaxColorTargets (1)" },
        { "Second color target lacks ColorTarget", 0, nameof(ErrorKind.Unsupported), "ColorTargets[1] format Rgba16Float lacks ColorTarget support" },
        { "Blending target lacks Blendable", 0, nameof(ErrorKind.Unsupported), "ColorTargets[1] format Rgba16Float lacks Blendable support" },
        { "Opaque target lacks Blendable", 0, "ok", null },
        { "Depth format lacks DepthStencilTarget", 0, nameof(ErrorKind.Unsupported), "Depth format Depth32Float lacks DepthStencilTarget support" },
        { "Depth only, no color targets", 0, "ok", null },
        { "4 samples, Multisample and in ColorSampleCounts", 0, "ok", null },
        { "4 samples, color format lacks Multisample", 0, nameof(ErrorKind.Unsupported), "ColorTargets[0] format Rgba8Unorm lacks Multisample support" },
        { "4 samples, depth format lacks Multisample", 0, nameof(ErrorKind.Unsupported), "Depth format Depth32Float lacks Multisample support" },
        { "8 samples, not in ColorSampleCounts", 0, nameof(ErrorKind.Unsupported), "8 samples aren't supported for color targets" },
        { "2 samples, depth only", 0, "ok", null },
        { "2 samples, depth format lacks Multisample", 0, nameof(ErrorKind.Unsupported), "Depth format Depth32Float lacks Multisample support on this device." },
        // Buffer offsets against the offset alignments: the usual 256, a real GPU's 64 (uniform) and 16 (storage), each
        // rule with the other limit left at 256, so a check against the wrong limit fails a row.
        { "MinUniformBufferOffsetAlignment 256", 0, "ok", null },
        { "MinUniformBufferOffsetAlignment 256", 256, "ok", null },
        { "MinUniformBufferOffsetAlignment 256", 272, nameof(ArgumentException), "offset 272 isn't a multiple of the device's MinUniformBufferOffsetAlignment (256)" },
        { "MinUniformBufferOffsetAlignment 64", 64, "ok", null },
        { "MinUniformBufferOffsetAlignment 64", 80, nameof(ArgumentException), "offset 80 isn't a multiple of the device's MinUniformBufferOffsetAlignment (64)" },
        { "MinStorageBufferOffsetAlignment 16", 16, "ok", null },
        { "MinStorageBufferOffsetAlignment 16", 272, "ok", null },
        { "MinStorageBufferOffsetAlignment 16", 24, nameof(ArgumentException), "offset 24 isn't a multiple of the device's MinStorageBufferOffsetAlignment (16)" },
        { "MinStorageBufferOffsetAlignment 256", 272, nameof(ArgumentException), "MinStorageBufferOffsetAlignment (256)" },
        { "MinStorageBufferOffsetAlignment 16 read-only", 48, "ok", null },
        { "MinStorageBufferOffsetAlignment 16 read-only", 40, nameof(ArgumentException), "offset 40 isn't a multiple of the device's MinStorageBufferOffsetAlignment (16)" },
    };

    [Theory]
    [MemberData(nameof(LiveRules))]
    public void LiveRules_Table(string row, int value, string expected, string? message)
    {
        string[] words = row.Split(' ');
        int limit = words[0].StartsWith('M') ? int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        GraphicsLimits limits = FakeBackendScript.DefaultCapabilities.Limits;
        _fixture.Script.Capabilities = FakeBackendScript.DefaultCapabilities with
        {
            Limits = words[0] switch
            {
                "MaxBindGroups" => limits with { MaxBindGroups = limit },
                "MaxPushConstantBytes" => limits with { MaxPushConstantBytes = limit },
                "MaxColorTargets" => limits with { MaxColorTargets = limit },
                "MinUniformBufferOffsetAlignment" => limits with { MinUniformBufferOffsetAlignment = limit },
                "MinStorageBufferOffsetAlignment" => limits with { MinStorageBufferOffsetAlignment = limit },
                _ => limits,
            },
        };
        _fixture.Script.FormatSupport = row switch
        {
            "Second color target lacks ColorTarget" => Lacking(TextureFormat.Rgba16Float, FormatSupport.ColorTarget),
            "Blending target lacks Blendable" or "Opaque target lacks Blendable" => Lacking(TextureFormat.Rgba16Float, FormatSupport.Blendable),
            "Depth format lacks DepthStencilTarget" => Lacking(TextureFormat.Depth32Float, FormatSupport.DepthStencilTarget),
            "4 samples, color format lacks Multisample" => Lacking(TextureFormat.Rgba8Unorm, FormatSupport.Multisample),
            "4 samples, depth format lacks Multisample" or "2 samples, depth format lacks Multisample" => Lacking(TextureFormat.Depth32Float, FormatSupport.Multisample),
            _ => static _ => AllSupport,
        };
        GraphicsDevice device = _fixture.Create();
        Prerequisites prerequisites = CreatePrerequisites(device);
        var opaque = new ColorTargetState(TextureFormat.Rgba16Float, null);
        var depth = new DepthState(TextureFormat.Depth32Float, Write: true);
        GraphicsPipelineDescription pipeline = Pipeline(prerequisites) with { DebugName = "Rows" };
        // The alignment rows bind a 4096-byte uniform and storage buffer to a binding of the row's type.
        BufferHandle buffer = device.CreateBuffer(new BufferDescription { Size = 4096, Usage = BufferUsage.Uniform | BufferUsage.Storage }).Value;
        BindingType bufferType = words[0] == "MinUniformBufferOffsetAlignment" ? BindingType.UniformBuffer
            : row.EndsWith("read-only", StringComparison.Ordinal) ? BindingType.ReadOnlyStorageBuffer : BindingType.StorageBuffer;
        BindGroupLayoutHandle bufferLayout = device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(0, ShaderStages.Compute, bufferType))).Value;
        ColorTargetState first = pipeline.ColorTargets.Span[0];
        Func<Result> create = words[0] switch
        {
            "MaxBindGroups" => () => Untyped(device.CreatePipelineLayout(PipelineLayout([.. Enumerable.Repeat(prerequisites.GroupLayout, value)], debugName: "Rows"))),
            "MaxPushConstantBytes" => () => Untyped(device.CreatePipelineLayout(PipelineLayout([], new PushConstantRange(ShaderStages.Vertex, value), "Rows"))),
            "MaxColorTargets" => () => Untyped(device.CreateGraphicsPipeline(pipeline with { ColorTargets = Enumerable.Repeat(opaque, value).ToArray() })),
            "MinUniformBufferOffsetAlignment" or "MinStorageBufferOffsetAlignment" => () => Untyped(device.CreateBindGroup(new BindGroupDescription
            {
                Layout = bufferLayout,
                Entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(buffer, value, 16))],
                DebugName = "Rows",
            })),
            _ => () => Untyped(device.CreateGraphicsPipeline(row switch
            {
                "Second color target lacks ColorTarget" or "Opaque target lacks Blendable" => pipeline with { ColorTargets = new[] { first, opaque } },
                "Blending target lacks Blendable" => pipeline with { ColorTargets = new[] { first, opaque with { Blend = BlendState.Additive } } },
                "Depth format lacks DepthStencilTarget" => pipeline with { Depth = depth },
                "Depth only, no color targets" => pipeline with { Depth = depth, ColorTargets = Array.Empty<ColorTargetState>(), Fragment = null },
                "4 samples, Multisample and in ColorSampleCounts" or "4 samples, color format lacks Multisample" => pipeline with { SampleCount = 4 },
                "4 samples, depth format lacks Multisample" => pipeline with { SampleCount = 4, Depth = depth },
                "8 samples, not in ColorSampleCounts" => pipeline with { SampleCount = 8 },
                // Depth only, so the color sample counts (no X2 in the script) play no part.
                _ => pipeline with { SampleCount = 2, Depth = depth, ColorTargets = Array.Empty<ColorTargetState>(), Fragment = null },
            })),
        };
        int liveBefore = _fixture.BackendDevice.LiveObjectCount;
        int callsBefore = CallsButFormatQueries();

        if (expected == "ok")
        {
            Assert.True(create().IsSuccess);
            Assert.Equal(liveBefore + 1, _fixture.BackendDevice.LiveObjectCount);
            return;
        }

        if (expected is nameof(ArgumentOutOfRangeException) or nameof(ArgumentException))
        {
            ArgumentException thrown = expected == nameof(ArgumentException)
                ? Assert.Throws<ArgumentException>(() => create())
                : Assert.Throws<ArgumentOutOfRangeException>(() => create());
            Assert.Equal("description", thrown.ParamName);
            Assert.Contains(message!, thrown.Message, StringComparison.Ordinal);
            Assert.Contains("'Rows'", thrown.Message, StringComparison.Ordinal);
        }
        else
        {
            EngineError error = create().Error;
            Assert.Equal(ErrorKind.Unsupported, error.Kind);
            Assert.StartsWith("CreateGraphicsPipeline 'Rows': ", error.Message, StringComparison.Ordinal);
            Assert.Contains(message!, error.Message, StringComparison.Ordinal);
        }

        // Refused before the backend: nothing created, no backend call but format queries.
        Assert.Equal(liveBefore, _fixture.BackendDevice.LiveObjectCount);
        Assert.Equal(callsBefore, CallsButFormatQueries());

        int CallsButFormatQueries() => _fixture.BackendDevice.Calls.Count(call => call.Operation is not FakeBackendOperation.GetFormatSupport);

        static Func<TextureFormat, FormatSupport> Lacking(TextureFormat lacking, FormatSupport missing) =>
            format => format == lacking ? AllSupport & ~missing : AllSupport;
    }

    [Fact]
    public void CreateGraphicsPipeline_OnLostDevice_DoesNotQueryFormatSupport()
    {
        GraphicsDevice device = _fixture.Create();
        Prerequisites prerequisites = CreatePrerequisites(device);
        _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
        _ = device.CreateSampler(new SamplerDescription());
        int callsAfterLoss = _fixture.BackendDevice.Calls.Count;

        Result<GraphicsPipelineHandle> created = device.CreateGraphicsPipeline(Pipeline(prerequisites));

        Assert.Equal(ErrorKind.Unavailable, created.Error.Kind);
        Assert.Equal(callsAfterLoss, _fixture.BackendDevice.Calls.Count);
    }

    private static FakeBackendOperation CreateOperation(BackendObjectKind kind) => kind switch
    {
        BackendObjectKind.ShaderModule => FakeBackendOperation.CreateShaderModule,
        BackendObjectKind.BindGroupLayout => FakeBackendOperation.CreateBindGroupLayout,
        BackendObjectKind.PipelineLayout => FakeBackendOperation.CreatePipelineLayout,
        BackendObjectKind.GraphicsPipeline => FakeBackendOperation.CreateGraphicsPipeline,
        BackendObjectKind.BindGroup => FakeBackendOperation.CreateBindGroup,
        _ => FakeBackendOperation.CreateComputePipeline,
    };

    private static ShaderModuleDescription Module(byte[] code, string? debugName = null) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = debugName };

    private static BindGroupLayoutDescription Layout(params BindGroupLayoutEntry[] entries) => new() { Entries = entries };

    private static PipelineLayoutDescription PipelineLayout(BindGroupLayoutHandle[] layouts, PushConstantRange pushConstants = default, string? debugName = null) =>
        new() { BindGroupLayouts = layouts, PushConstants = pushConstants, DebugName = debugName };

    // A valid pipeline: the prerequisites' layout and module for both stages, one blended color target.
    private static GraphicsPipelineDescription Pipeline(Prerequisites prerequisites) => new()
    {
        Layout = prerequisites.PipelineLayout,
        Vertex = new(prerequisites.Module, "vertexMain"),
        Fragment = new ShaderStage(prerequisites.Module, "fragmentMain"),
        ColorTargets = new[] { new ColorTargetState(TextureFormat.Rgba8Unorm, BlendState.AlphaBlending) },
    };

    private static Prerequisites CreatePrerequisites(GraphicsDevice device)
    {
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.Sampler))).Value;
        ShaderModuleHandle module = device.CreateShaderModule(Module(_spirV)).Value;
        PipelineLayoutHandle pipelineLayout = device.CreatePipelineLayout(PipelineLayout([groupLayout])).Value;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        return new Prerequisites(groupLayout, module, pipelineLayout, sampler);
    }

    private static ComputePipelineDescription Compute(Prerequisites prerequisites, string? debugName) =>
        new() { Layout = prerequisites.PipelineLayout, Compute = new(prerequisites.Module, "main"), DebugName = debugName };

    private static Result CreateOnly(GraphicsDevice device, BackendObjectKind kind, Prerequisites prerequisites, string? debugName) => kind switch
    {
        BackendObjectKind.ShaderModule => Untyped(device.CreateShaderModule(Module(_spirV, debugName))),
        BackendObjectKind.BindGroupLayout => Untyped(device.CreateBindGroupLayout(Layout() with { DebugName = debugName })),
        BackendObjectKind.PipelineLayout => Untyped(device.CreatePipelineLayout(PipelineLayout([prerequisites.GroupLayout], new PushConstantRange(ShaderStages.Vertex, 16), debugName))),
        BackendObjectKind.GraphicsPipeline => Untyped(device.CreateGraphicsPipeline(Pipeline(prerequisites) with { DebugName = debugName })),
        BackendObjectKind.BindGroup => Untyped(device.CreateBindGroup(BindGroup(prerequisites, debugName))),
        _ => Untyped(device.CreateComputePipeline(Compute(prerequisites, debugName))),
    };

    private static BindGroupDescription BindGroup(Prerequisites prerequisites, string? debugName) => new()
    {
        Layout = prerequisites.GroupLayout,
        Entries = new[] { BindGroupEntry.FromSampler(0, prerequisites.Sampler) },
        DebugName = debugName,
    };

    private static Result Untyped<T>(Result<T> result) => result.TryGetError(out EngineError error) ? error : Result.Success;

    private static Made Make(GraphicsDevice device, BackendObjectKind kind, Prerequisites prerequisites, string? debugName)
    {
        switch (kind)
        {
            case BackendObjectKind.ShaderModule:
                ShaderModuleHandle module = device.CreateShaderModule(Module(_spirV, debugName)).Value;
                return new Made(objects => objects.GetId(module), () => device.Destroy(module));
            case BackendObjectKind.BindGroupLayout:
                BindGroupLayoutHandle layout = device.CreateBindGroupLayout(Layout(new BindGroupLayoutEntry(1, ShaderStages.Vertex, BindingType.UniformBuffer)) with { DebugName = debugName }).Value;
                return new Made(objects => objects.GetId(layout), () => device.Destroy(layout));
            case BackendObjectKind.PipelineLayout:
                PipelineLayoutHandle pipelineLayout = device.CreatePipelineLayout(PipelineLayout([prerequisites.GroupLayout], debugName: debugName)).Value;
                return new Made(objects => objects.GetId(pipelineLayout), () => device.Destroy(pipelineLayout));
            case BackendObjectKind.GraphicsPipeline:
                GraphicsPipelineHandle graphics = device.CreateGraphicsPipeline(Pipeline(prerequisites) with { DebugName = debugName }).Value;
                return new Made(objects => objects.GetId(graphics), () => device.Destroy(graphics));
            case BackendObjectKind.BindGroup:
                BindGroupHandle group = device.CreateBindGroup(BindGroup(prerequisites, debugName)).Value;
                return new Made(objects => objects.GetId(group), () => device.Destroy(group));
            default:
                ComputePipelineHandle compute = device.CreateComputePipeline(Compute(prerequisites, debugName)).Value;
                return new Made(objects => objects.GetId(compute), () => device.Destroy(compute));
        }
    }

    /// <summary>The objects the other kinds' creations need, made first.</summary>
    private sealed record Prerequisites(BindGroupLayoutHandle GroupLayout, ShaderModuleHandle Module, PipelineLayoutHandle PipelineLayout, SamplerHandle Sampler)
    {
        public const int Count = 4;

        public void Destroy(GraphicsDevice device)
        {
            device.Destroy(Sampler);
            device.Destroy(PipelineLayout);
            device.Destroy(Module);
            device.Destroy(GroupLayout);
        }
    }

    /// <summary>A created object: its table lookup and its destruction.</summary>
    private sealed record Made(Func<BackendObjectTable, ulong> TableId, Action Destroy);
}
