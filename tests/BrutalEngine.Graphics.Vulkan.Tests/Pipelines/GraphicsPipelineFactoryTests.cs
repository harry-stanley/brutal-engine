using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The graphics pipeline factory: on every suitable real adapter through one shared validated instance
/// (<see cref="GpuResourceFixture"/>), a pipeline from the cooked triangle shaders with vertex input, blending, depth and
/// two color targets, created and destroyed under validation; and over a scripted seam (one call per pipeline on every
/// host), every field of the create info and the structures it points to, which a validation layer can't tell from a
/// wrong but valid one, against the specification's values.
/// </summary>
public sealed unsafe class GraphicsPipelineFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // VK_STRUCTURE_TYPE_*: graphics pipeline 28, shader stage 18, vertex input 19, input assembly 20, viewport 22,
    // rasterization 23, multisample 24, depth-stencil 25, color blend 26, dynamic state 27, pipeline rendering 1000044002.
    private const int GraphicsCreateInfoType = 28;
    private const int StageType = 18;
    private const int RenderingType = 1000044002;

    // VK_FORMAT_R8G8B8A8_UNORM 37, R16G16B16A16_SFLOAT 97, R32G32_SFLOAT 103, R32G32B32A32_SFLOAT 109, D16_UNORM 124,
    // D32_SFLOAT 126.
    private const int Rgba8 = 37;
    private const int Rgba16Float = 97;
    private const int Rg32Float = 103;
    private const int Rgba32Float = 109;
    private const int D16UNorm = 124;
    private const int D32SFloat = 126;

    // Sample counts and VK_SAMPLE_COUNT_*_BIT.
    public static TheoryData<int, uint> SampleCounts => new() { { 1, 0x1 }, { 2, 0x2 }, { 4, 0x4 }, { 8, 0x8 }, { 16, 0x10 } };

    // AC1: vertex input from two buffers (one per instance), the same alpha blending on two color targets, a depth test,
    // back-face culling, created and destroyed without a validation message.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_FullState_Succeeds()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            GraphicsPipelineFactory factory = real.GraphicsFactory();

            Result<ulong> result = factory.Create(FullState("full state"), real.GraphicsObjects);

            Assert.True(result.IsSuccess, $"{gpu.Name}: {result}");
            Assert.True(factory.Table.TryGet(result.Value, out PipelineCache.Entry entry));
            Assert.NotEqual(0, entry.Pipeline.VkHandle);
            Assert.True(real.Layouts.Table.TryGet(real.GraphicsLayout, out PipelineLayoutFactory.Entry layout));
            Assert.Equal(new PipelineCache.Entry(entry.Pipeline, layout.Layout, "full state"), entry);

            // A depth-only pipeline: no fragment stage and no color target.
            Result<ulong> depthOnly = factory.Create(DepthOnly(), real.GraphicsObjects with { Fragment = 0 });
            Assert.True(depthOnly.IsSuccess, $"{gpu.Name}: {depthOnly}");
            Assert.True(factory.Destroy(result.Value) && factory.Destroy(depthOnly.Value));
            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Four targets of three formats, all with the same state (no blending, red and green only): valid without
    // independentBlend on every adapter.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_IdenticalBlendAcrossTargets_IsValidationClean()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        ColorTargetState same = new(TextureFormat.Rgba8Unorm, null, ColorWriteMask.Red | ColorWriteMask.Green);
        ColorTargetState[] targets = [same, same with { Format = TextureFormat.Rgba16Float }, same, same with { Format = TextureFormat.Rg16Float }];
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            GraphicsPipelineFactory factory = real.GraphicsFactory();

            Result<ulong> result = factory.Create(FullState("four targets") with { ColorTargets = targets }, real.GraphicsObjects);

            Assert.True(result.IsSuccess, $"{gpu.Name}: {result}");
            Assert.True(factory.Destroy(result.Value));
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // AC4: after one warm-up round of the same calls, 100 creations allocate nothing. Gpu-traited, so no dynamic coverage
    // instrumentation reaches it; Create_AtTheStackLimits_AllocatesNothing measures the same path on every host.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_100_DoesNotAllocate()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            GraphicsPipelineFactory factory = real.GraphicsFactory();
            GraphicsPipelineDescription description = FullState("measured");
            GraphicsPipelineFactory.Objects objects = real.GraphicsObjects;
            ulong[] ids = new ulong[100];
            Assert.True(CreateAll(factory, description, objects, ids), gpu.Name);
            DestroyAll(factory, ids);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool created = CreateAll(factory, description, objects, ids);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            DestroyAll(factory, ids);
            Assert.True(created, gpu.Name);
            Assert.Equal(0, allocated);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Each pipeline on its own device: created, destroyed through the factory, the cache disposed, then the device
    // destroyed, whose leak report would raise a validation error for a pipeline or cache left alive.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Destroy_OwnDevice_LeavesNothingAlive()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false);
            try
            {
                RealPipelines real = new(core, new VulkanCallGate());
                GraphicsPipelineFactory factory = real.GraphicsFactory();
                Result<ulong> result = factory.Create(FullState("own device"), real.GraphicsObjects);
                Assert.True(result.IsSuccess, $"{adapter.Candidate.Name}: {result}");

                Assert.True(factory.Destroy(result.Value));
                real.Dispose();
            }
            finally
            {
                core.Dispose();
            }
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // AC3: a restricted stride or an attribute past its stride under the portability subset is Unsupported before any
    // native call; an armed fault stays pending, and the same layout without the restriction reaches the driver.
    [Theory]
    [InlineData(4, true, 6, 0, VertexMapping.StrideAlignmentRestricted)]
    [InlineData(4, false, 16, 4, VertexMapping.AttributePastStrideRestricted)]
    public void Create_PortabilityRestricted_IsUnsupportedWithoutDriver(int alignment, bool beyondStride, int stride, int offset, string message)
    {
        ScriptedPipelines scripted = new();
        PortabilityRestrictions restricted = PortabilityRestrictions.None with { MinVertexInputBindingStrideAlignment = alignment, VertexAttributeAccessBeyondStride = beyondStride };
        GraphicsPipelineFactory factory = scripted.GraphicsFactory(restricted);
        GraphicsPipelineDescription description = FullState(null) with
        {
            VertexBuffers = new VertexBufferLayout[] { new(stride, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x4, offset) }) },
        };
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        Result<ulong> result = factory.Create(description, scripted.GraphicsObjects);

        Assert.Equal(new EngineError(ErrorKind.Unsupported, message), result.Error);
        Assert.Equal((0, 0), (scripted.Native.GraphicsCalls, factory.Table.Count));
        Assert.Empty(scripted.Native.ObjectNames);
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateGraphicsPipelines, out _));
        Assert.True(scripted.GraphicsFactory().Create(description, scripted.GraphicsObjects).IsSuccess);
        Assert.Equal(1, scripted.Native.GraphicsCalls);
    }

    // Without independentBlend (never enabled yet) every target's blend state and write mask must be identical
    // (VUID-VkPipelineColorBlendStateCreateInfo-pAttachments-00605): a target that differs, first or last, is Unsupported
    // before any native call.
    [Theory]
    [InlineData(1, "blend off")]
    [InlineData(1, "other blend")]
    [InlineData(1, "write mask")]
    [InlineData(2, "blend off")]
    public void Create_TargetsBlendDifferently_IsUnsupportedWithoutDriver(int differing, string difference)
    {
        ScriptedPipelines scripted = new();
        ColorTargetState same = new(TextureFormat.Rgba8Unorm, BlendState.AlphaBlending);
        ColorTargetState[] targets = [same, same with { Format = TextureFormat.Rgba16Float }, same];
        targets[differing] = difference switch
        {
            "blend off" => same with { Blend = null },
            "other blend" => same with { Blend = BlendState.PremultipliedAlpha },
            _ => same with { WriteMask = ColorWriteMask.Red },
        };
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        Result<ulong> result = scripted.GraphicsFactory().Create(FullState("blends") with { ColorTargets = targets }, scripted.GraphicsObjects);

        Assert.Equal(new EngineError(ErrorKind.Unsupported, GraphicsPipelineFactory.IndependentBlendRequired), result.Error);
        Assert.Contains("independentBlend", GraphicsPipelineFactory.IndependentBlendRequired, StringComparison.Ordinal);
        AssertNothingCalled(scripted);
    }

    // Every field of the full state's create info and the structures it points to.
    [Fact]
    public void Create_FullState_PinsEveryField()
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();

        Assert.True(factory.Create(Pinned(), scripted.GraphicsObjects).IsSuccess);

        RecordingPipelines.GraphicsCall call = scripted.Native.LastGraphics!;
        VkGraphicsPipelineCreateInfo info = call.Info;
        Assert.Equal([scripted.Cache.Handle], scripted.Native.CachesGiven);
        Assert.Equal(GraphicsCreateInfoType, *(int*)&info);
        Assert.Equal(0u, call.Flags);
        Assert.Equal(ScriptedPipelines.LayoutHandle, info.Layout.VkHandle);
        Assert.Equal((0, 0, 0, 0), (info.RenderPass.VkHandle, info.Subpass, info.BasePipelineHandle.VkHandle, info.BasePipelineIndex));
        Assert.True(info.TessellationState == null);

        // Dynamic rendering: the rendering info on pNext, no chain behind it, the targets' formats, no view mask, the
        // depth format and never a stencil format.
        Dictionary<string, int> types = new()
        {
            ["rendering"] = RenderingType,
            ["vertexInput"] = 19,
            ["assembly"] = 20,
            ["viewport"] = 22,
            ["raster"] = 23,
            ["multisample"] = 24,
            ["depth"] = 25,
            ["blend"] = 26,
            ["dynamic"] = 27,
        };
        Assert.Equal(types, call.Types);
        Assert.All(call.StateFlags.Values, flags => Assert.Equal(0u, flags));
        Assert.True(call.Rendering.Next == null);
        Assert.Equal((0, 2), (call.Rendering.ViewMask, call.Rendering.ColorAttachmentCount));
        Assert.Equal([Rgba8, Rgba16Float], call.ColorFormats.Select(format => (int)format));
        Assert.Equal((D32SFloat, 0), ((int)call.Rendering.DepthAttachmentFormat, (int)call.Rendering.StencilAttachmentFormat));

        // The stages: VK_SHADER_STAGE_VERTEX_BIT 0x1 and FRAGMENT_BIT 0x10, each module and entry point, nothing else.
        Assert.Equal(2, info.StageCount);
        Assert.Equal(
            [(0x1u, ScriptedPipelines.VertexHandle, "main", 0u, (nint)0, (nint)0), (0x10u, ScriptedPipelines.FragmentHandle, "fragMain", 0u, (nint)0, (nint)0)],
            call.Stages.Select(stage => ((uint)stage.Stage, stage.Module.VkHandle, stage.Name, stage.Flags, stage.Next, stage.Specialization)));

        // Vertex buffer n is binding n (VK_VERTEX_INPUT_RATE_VERTEX 0, INSTANCE 1); attributes in buffer order.
        Assert.Equal([(0, 8u, 0), (1, 20u, 1)], call.Bindings.Select(binding => (binding.Binding, binding.Stride.Value, (int)binding.InputRate)));
        Assert.Equal(
            [(0, 0, Rg32Float, 0u), (1, 1, Rgba32Float, 4u), (2, 1, Rgba8, 16u)],
            call.Attributes.Select(attribute => (attribute.Location, attribute.Binding, (int)attribute.Format, attribute.Offset.Value)));

        // VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP 4, no restart; one dynamic viewport and scissor, so no arrays.
        Assert.Equal((4, false), ((int)call.Assembly.Topology, (bool)call.Assembly.PrimitiveRestartEnable));
        Assert.Equal((1, true, 1, true), (call.Viewport.ViewportCount, call.Viewport.Viewports == null, call.Viewport.ScissorCount, call.Viewport.Scissors == null));
        Assert.Equal([0, 1], call.DynamicStates.Select(state => (int)state));
        Assert.Equal(2, call.Dynamic.DynamicStateCount);

        // VK_POLYGON_MODE_FILL 0, VK_CULL_MODE_BACK_BIT 2, VK_FRONT_FACE_CLOCKWISE 1, a line width of 1, nothing else on.
        VkPipelineRasterizationStateCreateInfo raster = call.Raster;
        Assert.Equal((false, false, 0, 2u, 1), ((bool)raster.DepthClampEnable, (bool)raster.RasterizerDiscardEnable, (int)raster.PolygonMode, (uint)raster.CullMode, (int)raster.FrontFace));
        Assert.Equal((false, 0f, 0f, 0f, 1f), ((bool)raster.DepthBiasEnable, raster.DepthBiasConstantFactor, raster.DepthBiasClamp, raster.DepthBiasSlopeFactor, raster.LineWidth));

        // One sample, no sample shading, mask or alpha-to-coverage.
        VkPipelineMultisampleStateCreateInfo multisample = call.Multisample;
        Assert.Equal((0x1u, false, 0f, true, false, false), ((uint)multisample.RasterizationSamples, (bool)multisample.SampleShadingEnable, multisample.MinSampleShading, multisample.SampleMask == null, (bool)multisample.AlphaToCoverageEnable, (bool)multisample.AlphaToOneEnable));

        // The depth state is the mapping's (VK_COMPARE_OP_LESS 1, writes on).
        Assert.NotNull(call.Depth);
        VkPipelineDepthStencilStateCreateInfo depth = call.Depth.Value;
        Assert.Equal((true, true, 1), ((bool)depth.DepthTestEnable, (bool)depth.DepthWriteEnable, (int)depth.DepthCompareOp));

        // No logic op or constants; one blend attachment per target, as the blend mapping builds it.
        Assert.Equal((false, 0, 2), ((bool)call.Blend.LogicOpEnable, (int)call.Blend.LogicOp, call.Blend.AttachmentCount));
        Assert.Equal((0f, 0f, 0f, 0f), (call.Blend.BlendConstants.X, call.Blend.BlendConstants.Y, call.Blend.BlendConstants.Z, call.Blend.BlendConstants.W));
        ColorTargetState[] targets = Pinned().ColorTargets.ToArray();
        Assert.Equal(targets.Select(target => BlendMapping.ToVk(target)), call.BlendAttachments);
        Assert.Equal((true, 0x9u), ((bool)call.BlendAttachments[1].BlendEnable, (uint)call.BlendAttachments[1].ColorWriteMask));
    }

    // No depth state: no depth-stencil state and an undefined depth format. No fragment stage: the vertex stage only,
    // whatever the fragment id is.
    [Fact]
    public void Create_DepthOnlyAndColorOnly_LeaveOutWhatTheyDontHave()
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();

        Assert.True(factory.Create(FullState(null) with { Depth = null }, scripted.GraphicsObjects).IsSuccess);
        RecordingPipelines.GraphicsCall colorOnly = scripted.Native.LastGraphics!;
        Assert.True(factory.Create(DepthOnly(), scripted.GraphicsObjects with { Fragment = 0 }).IsSuccess);
        RecordingPipelines.GraphicsCall depthOnly = scripted.Native.LastGraphics!;

        Assert.Null(colorOnly.Depth);
        Assert.True(colorOnly.Info.DepthStencilState == null);
        Assert.Equal((2, 0), (colorOnly.Rendering.ColorAttachmentCount, (int)colorOnly.Rendering.DepthAttachmentFormat));
        Assert.Equal(1, depthOnly.Info.StageCount);
        Assert.Equal((0x1u, ScriptedPipelines.VertexHandle), ((uint)depthOnly.Stages[0].Stage, depthOnly.Stages[0].Module.VkHandle));
        Assert.Equal((0, D16UNorm, 0, 2), (depthOnly.Rendering.ColorAttachmentCount, (int)depthOnly.Rendering.DepthAttachmentFormat, depthOnly.Blend.AttachmentCount, depthOnly.Attributes.Length));
        Assert.Equal(25, depthOnly.Types["depth"]);
        Assert.Equal((false, 7), ((bool)depthOnly.Depth!.Value.DepthWriteEnable, (int)depthOnly.Depth.Value.DepthCompareOp));
    }

    [Theory]
    [MemberData(nameof(SampleCounts))]
    public void Create_SampleCount_IsTheRasterizationSamples(int count, uint bit)
    {
        ScriptedPipelines scripted = new();

        Assert.True(scripted.GraphicsFactory().Create(FullState(null) with { SampleCount = count }, scripted.GraphicsObjects).IsSuccess);

        Assert.Equal(bit, (uint)scripted.Native.LastGraphics!.Multisample.RasterizationSamples);
    }

    // Counts the front end lets through: neither a count nor a power of two up to 16.
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(32)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Create_InvalidSampleCount_ThrowsBeforeAnyCall(int count)
    {
        ScriptedPipelines scripted = new();
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => scripted.GraphicsFactory().Create(FullState(null) with { SampleCount = count }, scripted.GraphicsObjects));

        Assert.Equal("description", error.ParamName);
        Assert.Contains("SampleCount", error.Message, StringComparison.Ordinal);
        AssertNothingCalled(scripted);
    }

    // A value outside its enum in each mapped field throws from its mapping before any native call.
    [Theory]
    [InlineData("topology")]
    [InlineData("cull")]
    [InlineData("front")]
    [InlineData("depth")]
    [InlineData("blend")]
    [InlineData("target")]
    [InlineData("step")]
    [InlineData("vertex format")]
    public void Create_UndefinedValue_ThrowsBeforeAnyCall(string field)
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineDescription full = FullState(null);
        GraphicsPipelineDescription description = field switch
        {
            "topology" => full with { Topology = (PrimitiveTopology)(-1) },
            "cull" => full with { Raster = full.Raster with { CullMode = (CullMode)7 } },
            "front" => full with { Raster = full.Raster with { FrontFace = (FrontFace)(-1) } },
            "depth" => full with { Depth = full.Depth!.Value with { Compare = (CompareFunction)8 } },
            "blend" => full with { ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, new BlendState(new((BlendFactor)99, BlendFactor.One), default)) } },
            "target" => full with { ColorTargets = new ColorTargetState[] { new((TextureFormat)(-1), null) } },
            "step" => full with { VertexBuffers = new VertexBufferLayout[] { new(8, (VertexStepMode)2, ReadOnlyMemory<VertexAttribute>.Empty) } },
            _ => full with { VertexBuffers = new VertexBufferLayout[] { new(8, VertexStepMode.Vertex, new VertexAttribute[] { new(0, (VertexFormat)(-1), 0) }) } },
        };
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Throws<ArgumentOutOfRangeException>(() => scripted.GraphicsFactory().Create(description, scripted.GraphicsObjects));

        AssertNothingCalled(scripted);
    }

    // At the stack buffers' sizes and one past each: every binding, attribute, format and blend state reaches the driver
    // in order, whether it was built on the stack or in an array.
    [Theory]
    [InlineData(GraphicsPipelineFactory.StackBuffers, GraphicsPipelineFactory.StackTargets)]
    [InlineData(GraphicsPipelineFactory.StackBuffers + 1, GraphicsPipelineFactory.StackTargets + 1)]
    [InlineData(1, 0)]
    public void Create_ManyBuffersAndTargets_AllReachTheDriver(int buffers, int targets)
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineDescription description = Wide(buffers, targets);

        Assert.True(scripted.GraphicsFactory().Create(description, scripted.GraphicsObjects).IsSuccess);

        RecordingPipelines.GraphicsCall call = scripted.Native.LastGraphics!;
        Assert.Equal(Enumerable.Range(0, buffers).Select(b => (b, (uint)(16 + b))), call.Bindings.Select(binding => (binding.Binding, binding.Stride.Value)));
        Assert.Equal(Enumerable.Range(0, buffers).Select(b => (b, b, 4u)), call.Attributes.Select(attribute => (attribute.Location, attribute.Binding, attribute.Offset.Value)));
        Assert.Equal(Enumerable.Repeat(Rgba8, targets), call.ColorFormats.Select(format => (int)format));
        Assert.Equal(description.ColorTargets.ToArray().Select(target => BlendMapping.ToVk(target)), call.BlendAttachments);
        Assert.Equal((targets, targets), (call.Rendering.ColorAttachmentCount, call.Blend.AttachmentCount));
    }

    // Both stages' names, of different lengths around the stack buffer's 255 bytes, reach the driver whole.
    [Theory]
    [InlineData(255, 4)]
    [InlineData(4, 256)]
    [InlineData(254, 300)]
    public void Create_EntryPoints_ReachTheDriverWhole(int vertexBytes, int fragmentBytes)
    {
        string vertex = new string('v', vertexBytes - 3) + "\u20AC";
        string fragment = new('f', fragmentBytes);
        ScriptedPipelines scripted = new();
        GraphicsPipelineDescription description = FullState(null) with { Vertex = new ShaderStage(default, vertex), Fragment = new ShaderStage(default, fragment) };

        Assert.True(scripted.GraphicsFactory().Create(description, scripted.GraphicsObjects).IsSuccess);

        Assert.Equal([vertex, fragment], scripted.Native.LastGraphics!.Stages.Select(stage => stage.Name));
        Assert.Equal(vertexBytes, Encoding.UTF8.GetByteCount(vertex));
    }

    // Every array and both names at their stack limits, after one warm-up creation: nothing allocates. The seam only
    // counts.
    [Fact]
    public void Create_AtTheStackLimits_AllocatesNothing()
    {
        ScriptedPipelines scripted = new(copies: false);
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();
        string name = new('n', PipelineCache.StackNameBytes - 1);
        GraphicsPipelineDescription description = Wide(GraphicsPipelineFactory.StackBuffers, GraphicsPipelineFactory.StackTargets) with
        {
            Vertex = new ShaderStage(default, name),
            Fragment = new ShaderStage(default, name),
            Depth = new DepthState(TextureFormat.Depth32Float, true),
            DebugName = "measured",
        };
        Assert.True(factory.Destroy(factory.Create(description, scripted.GraphicsObjects).Value));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<ulong> result = factory.Create(description, scripted.GraphicsObjects);
        bool destroyed = factory.Destroy(result.Value);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess && destroyed);
        Assert.Equal(0, allocated);
        Assert.Equal(2, scripted.Native.GraphicsCalls);
    }

    // The layout and each module, a zero, never-issued or destroyed id: nothing reaches the driver. The fragment id is
    // checked only when there is a fragment stage.
    [Theory]
    [InlineData("objects.Layout", 0UL)]
    [InlineData("objects.Layout", ulong.MaxValue)]
    [InlineData("objects.Vertex", 0UL)]
    [InlineData("objects.Vertex", 77UL)]
    [InlineData("objects.Fragment", 0UL)]
    [InlineData("objects.Fragment", ulong.MaxValue)]
    public void Create_NotALiveObject_ThrowsBeforeAnyCall(string which, ulong id)
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory.Objects valid = scripted.GraphicsObjects;
        GraphicsPipelineFactory.Objects objects = which switch
        {
            "objects.Layout" => valid with { Layout = id == ulong.MaxValue ? scripted.StaleLayout : id },
            "objects.Vertex" => valid with { Vertex = id },
            _ => valid with { Fragment = id == ulong.MaxValue ? scripted.StaleModule : id },
        };
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        ArgumentException error = Assert.Throws<ArgumentException>(() => scripted.GraphicsFactory().Create(FullState(null), objects));

        Assert.Equal(which, error.ParamName);
        Assert.Contains(which == "objects.Layout" ? "isn't a live pipeline layout of this device" : "isn't a live shader module of this device", error.Message, StringComparison.Ordinal);
        AssertNothingCalled(scripted);
    }

    // A null entry point in either stage is rejected under its own name before any native call.
    [Theory]
    [InlineData("description.Vertex.EntryPoint")]
    [InlineData("description.Fragment.EntryPoint")]
    public void Create_NullEntryPoint_ThrowsBeforeAnyCall(string parameter)
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineDescription description = parameter.Contains("Vertex", StringComparison.Ordinal) ? FullState(null) with { Vertex = default } : FullState(null) with { Fragment = default(ShaderStage) };
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Throws<ArgumentNullException>(parameter, () => scripted.GraphicsFactory().Create(description, scripted.GraphicsObjects));

        AssertNothingCalled(scripted);
    }

    [Fact]
    public void Create_NullDescription_Throws()
    {
        ScriptedPipelines scripted = new();

        Assert.Throws<ArgumentNullException>("description", () => scripted.GraphicsFactory().Create(null!, scripted.GraphicsObjects));
        Assert.Equal(0, scripted.Native.GraphicsCalls);
    }

    [Fact]
    public void Create_DisposedCache_ThrowsBeforeAnyCall()
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();
        scripted.Cache.Dispose();
        scripted.Faults.FailNth(VulkanCall.CreateGraphicsPipelines, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Throws<ObjectDisposedException>(() => factory.Create(FullState(null), scripted.GraphicsObjects));

        Assert.Equal((0, 0), (scripted.Native.GraphicsCalls, factory.Table.Count));
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateGraphicsPipelines, out _));
    }

    [Theory]
    [InlineData("sprites \u00E9", true, 1)]
    [InlineData(null, true, 0)]
    [InlineData("", true, 0)]
    [InlineData("unnamed", false, 0)]
    public void Create_Name_AppliedOnceWhenGivenAndEnabled(string? name, bool naming, int names)
    {
        ScriptedPipelines scripted = new(naming);
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();

        ulong id = factory.Create(FullState(name), scripted.GraphicsObjects).Value;

        Assert.Equal(names, scripted.Native.ObjectNames.Count);
        if (names == 1)
        {
            Assert.Equal((VkObjectType.Pipeline, (ulong)scripted.Native.LastCreated.VkHandle, name), scripted.Native.ObjectNames[0]);
        }

        Assert.True(factory.Table.TryGet(id, out PipelineCache.Entry entry));
        Assert.Equal(new PipelineCache.Entry(scripted.Native.LastCreated, new VkPipelineLayout(ScriptedPipelines.LayoutHandle), name), entry);
        Assert.True(factory.Destroy(id));
        Assert.Equal(names, scripted.Native.ObjectNames.Count);
    }

    [Fact]
    public void Create_TableExhausted_DestroysTheNewPipelineAndThrows()
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory factory = scripted.GraphicsFactory(table: new ObjectTable<PipelineCache.Entry>(maxSlots: 1));
        Assert.True(factory.Create(FullState(null), scripted.GraphicsObjects).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create(FullState("second"), scripted.GraphicsObjects));

        Assert.Equal(2, scripted.Native.GraphicsCalls);
        Assert.Equal([scripted.Native.LastCreated], scripted.Native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
        Assert.Empty(scripted.Native.ObjectNames);
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(5UL, false)]
    [InlineData((1UL << 32) | 9, false)]
    [InlineData(0UL, true)]
    public void Destroy_DestroysALivePipelineOnce(ulong neverIssued, bool live)
    {
        ScriptedPipelines scripted = new();
        GraphicsPipelineFactory factory = scripted.GraphicsFactory();
        ulong first = factory.Create(FullState(null), scripted.GraphicsObjects).Value;
        VkPipeline created = scripted.Native.LastCreated;
        ulong second = factory.Create(FullState(null), scripted.GraphicsObjects).Value;
        ulong id = live ? first : neverIssued;

        Assert.Equal(live, factory.Destroy(id));
        Assert.False(factory.Destroy(id));

        Assert.Equal(live ? [created] : [], scripted.Native.Destroyed);
        Assert.Equal(!live, factory.Table.TryGet(first, out _));
        Assert.True(factory.Table.TryGet(second, out _));
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        ScriptedPipelines scripted = new();
        PortabilityRestrictions none = PortabilityRestrictions.None;

        Assert.Throws<ArgumentNullException>("cache", () => new GraphicsPipelineFactory(null!, scripted.Modules, scripted.Layouts, none));
        Assert.Throws<ArgumentNullException>("modules", () => new GraphicsPipelineFactory(scripted.Cache, null!, scripted.Layouts, none));
        Assert.Throws<ArgumentNullException>("layouts", () => new GraphicsPipelineFactory(scripted.Cache, scripted.Modules, null!, none));
    }

    // The triangle shaders' inputs (a float2 position at location 0, a float4 color at 1) from two buffers, one per
    // instance, two color targets with alpha blending, a depth test, back faces culled. Both targets blend alike: the
    // device doesn't enable independentBlend, without which every attachment's blend state must be identical
    // (VUID-VkPipelineColorBlendStateCreateInfo-pAttachments-00605). Slang names every entry point it emits "main".
    internal static GraphicsPipelineDescription FullState(string? name) => new()
    {
        Layout = default,
        Vertex = new ShaderStage(default, "main"),
        Fragment = new ShaderStage(default, "main"),
        VertexBuffers = new VertexBufferLayout[]
        {
            new(8, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0) }),
            new(20, VertexStepMode.Instance, new VertexAttribute[] { new(1, VertexFormat.Float32x4, 4) }),
        },
        Topology = PrimitiveTopology.TriangleStrip,
        Raster = new RasterState(CullMode.Back, FrontFace.Clockwise),
        Depth = new DepthState(TextureFormat.Depth32Float, true, CompareFunction.Less),
        ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, BlendState.AlphaBlending), new(TextureFormat.Rgba16Float, BlendState.AlphaBlending) },
        DebugName = name,
    };

    // The full state with a second attribute in the second buffer, so attribute order shows, a fragment entry point
    // named apart from the vertex one, so swapped stages show, and both targets writing red and alpha only.
    private static GraphicsPipelineDescription Pinned() => FullState("pinned") with
    {
        Fragment = new ShaderStage(default, "fragMain"),
        ColorTargets = new ColorTargetState[]
        {
            new(TextureFormat.Rgba8Unorm, BlendState.AlphaBlending, ColorWriteMask.Red | ColorWriteMask.Alpha),
            new(TextureFormat.Rgba16Float, BlendState.AlphaBlending, ColorWriteMask.Red | ColorWriteMask.Alpha),
        },
        VertexBuffers = new VertexBufferLayout[]
        {
            new(8, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0) }),
            new(20, VertexStepMode.Instance, new VertexAttribute[] { new(1, VertexFormat.Float32x4, 4), new(2, VertexFormat.Unorm8x4, 16) }),
        },
    };

    // Both inputs from one buffer, no fragment stage, no color target, a read-only depth test.
    internal static GraphicsPipelineDescription DepthOnly() => new()
    {
        Layout = default,
        Vertex = new ShaderStage(default, "main"),
        VertexBuffers = new VertexBufferLayout[] { new(24, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x4, 8) }) },
        Depth = new DepthState(TextureFormat.Depth16Unorm, false, CompareFunction.Always),
        ColorTargets = ReadOnlyMemory<ColorTargetState>.Empty,
        DebugName = "depth only",
    };

    // Buffer b has stride 16 + b and one attribute at location b, offset 4; every target blends additively, writing red
    // and blue.
    private static GraphicsPipelineDescription Wide(int buffers, int targets)
    {
        var layouts = new VertexBufferLayout[buffers];
        for (int b = 0; b < buffers; b++)
        {
            layouts[b] = new VertexBufferLayout(16 + b, VertexStepMode.Vertex, new VertexAttribute[] { new(b, VertexFormat.Float32x2, 4) });
        }

        var colors = new ColorTargetState[targets];
        for (int t = 0; t < targets; t++)
        {
            colors[t] = new ColorTargetState(TextureFormat.Rgba8Unorm, BlendState.Additive, ColorWriteMask.Red | ColorWriteMask.Blue);
        }

        return FullState(null) with { VertexBuffers = layouts, ColorTargets = colors, Depth = null };
    }

    // No graphics call ran, nothing was kept, and the armed fault is still pending.
    private static void AssertNothingCalled(ScriptedPipelines scripted)
    {
        Assert.Equal(0, scripted.Native.GraphicsCalls);
        Assert.Empty(scripted.Native.ObjectNames);
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateGraphicsPipelines, out _));
    }

    private static bool CreateAll(GraphicsPipelineFactory factory, GraphicsPipelineDescription description, in GraphicsPipelineFactory.Objects objects, ulong[] ids)
    {
        bool ok = true;
        for (int i = 0; i < ids.Length; i++)
        {
            Result<ulong> result = factory.Create(description, objects);
            ok &= result.IsSuccess;
            ids[i] = result.IsSuccess ? result.Value : 0;
        }

        return ok;
    }

    private static void DestroyAll(GraphicsPipelineFactory factory, ulong[] ids)
    {
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.True(factory.Destroy(ids[i]));
        }
    }
}
