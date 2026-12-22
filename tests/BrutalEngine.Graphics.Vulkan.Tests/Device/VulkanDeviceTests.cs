using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using BrutalEngine.Graphics.Vulkan.Tests.Swapchains;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// The backend device (docs/design/graphics-vulkan.md section 17, G9e) on every adapter that can present to the
/// collection's raw surface, made through its internal factory with validation on: each row makes its own device, and
/// the validation layer must report no error or warning while it runs, through the device's disposal (which reports any
/// object left behind), and the device's allocator must hold nothing after it. In the swapchain collection, because some
/// rows present to the shared surface (<see cref="SharedRawSurface"/>).
/// </summary>
[Trait("Category", "Gpu")]
[Collection(nameof(SharedRawSurface))]
public sealed partial class VulkanDeviceTests(VulkanSwapchainTests.SurfaceFixture fixture)
{
    private static readonly BindGroupLayoutEntry[] _bindingsSet0 =
    [
        new(0, ShaderStages.Compute, BindingType.StorageBuffer),
        new(1, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
        new(2, ShaderStages.Compute, BindingType.SampledTexture, 2),
        new(3, ShaderStages.Compute, BindingType.Sampler),
        new(4, ShaderStages.Compute, BindingType.StorageTexture),
    ];

    private static readonly BindGroupLayoutEntry[] _bindingsSet1 = [new(0, ShaderStages.Compute, BindingType.UniformBuffer)];

    private static TextureDescription Target => new() { Format = TextureFormat.Rgba8Unorm, Width = 64, Height = 64, Usage = TextureUsage.ColorTarget | TextureUsage.Sampled | TextureUsage.CopySource };

    [Fact]
    public void Buffers_RealDevice_CreateMappedWhereHostAndDestroy()
    {
        OnEveryAdapter(d =>
        {
            BackendBuffer upload = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Vertex }, BackendMemory.HostUpload));
            BackendBuffer readback = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination }, BackendMemory.HostReadback));
            BackendBuffer local = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Storage }, BackendMemory.DeviceLocal));

            Assert.Equal(3, new HashSet<ulong> { upload.Id, readback.Id, local.Id, 0 }.Count - 1);
            Assert.True(upload.MappedPointer != 0 && readback.MappedPointer != 0, d.Name);
            Assert.Equal(0, local.MappedPointer);
            unsafe
            {
                // Sound: a live HostUpload buffer of 256 bytes, mapped persistently until it is destroyed below.
                new Span<byte>((void*)upload.MappedPointer, 256).Fill(0x5A);
            }

            Assert.True(d.Device.Context.Buffers.TryGet(local.Id, out BufferFactory.Entry entry) && entry.Memory == BackendMemory.DeviceLocal);
            d.Device.Destroy(BackendObjectKind.Buffer, upload.Id);
            d.Device.Destroy(BackendObjectKind.Buffer, readback.Id);
            d.Device.Destroy(BackendObjectKind.Buffer, local.Id);
            Assert.Equal(0, d.Device.Context.Buffers.Count);
        });
    }

    [Fact]
    public void Textures_RealDevice_CreateAndDestroy()
    {
        OnEveryAdapter(d =>
        {
            ulong id = d.Created(d.Device.CreateTexture(Target));

            Assert.True(d.Device.Context.Textures.TryGet(id, out TextureFactory.Entry entry) && !entry.Image.IsNull(), d.Name);
            Assert.Equal(Target, entry.Description);
            d.Device.Destroy(BackendObjectKind.Texture, id);
            Assert.False(d.Device.Context.Textures.TryGet(id, out _));
        });
    }

    [Fact]
    public void Views_RealDevice_ViewTheTextureTheHandleNames()
    {
        OnEveryAdapter(d =>
        {
            // Two textures, so a view of the wrong one shows in its description.
            ulong other = d.Created(d.Device.CreateTexture(Target with { Width = 32 }));
            ulong texture = d.Created(d.Device.CreateTexture(Target));
            _ = d.Handles.Texture(other);
            TextureViewDescription description = new() { Texture = d.Handles.Texture(texture), DebugName = "view" };

            ulong view = d.Created(d.Device.CreateTextureView(description));

            Assert.True(d.Device.Context.Views.TryGet(view, out ViewFactory.Entry entry) && !entry.View.IsNull(), d.Name);
            Assert.Equal(description, entry.Description);
            Assert.Equal(texture, d.Handles.Table.GetId(entry.Description.Texture));
            d.Device.Destroy(BackendObjectKind.TextureView, view);
            d.Device.Destroy(BackendObjectKind.Texture, texture);
            d.Device.Destroy(BackendObjectKind.Texture, other);
            Assert.Equal((0, 0), (d.Device.Context.Views.Count, d.Device.Context.Textures.Count));
        });
    }

    // A texture the backend destroyed while the front end still holds its handle: the internal error, and no view.
    [Fact]
    public void Views_DestroyedTexture_ReturnsStaleTextureWithoutView()
    {
        OnEveryAdapter(d =>
        {
            ulong texture = d.Created(d.Device.CreateTexture(Target));
            TextureHandle handle = d.Handles.Texture(texture);
            d.Device.Destroy(BackendObjectKind.Texture, texture);

            Result<ulong> view = d.Device.CreateTextureView(new TextureViewDescription { Texture = handle });

            Assert.Equal((ErrorKind.Native, VulkanDevice.StaleTexture), (view.Error.Kind, view.Error.Message));
            Assert.Equal(0, d.Device.Context.Views.Count);
        });
    }

    [Fact]
    public void Samplers_RealDevice_CreateAndDestroy()
    {
        OnEveryAdapter(d =>
        {
            ulong first = d.Created(d.Device.CreateSampler(new SamplerDescription()));
            ulong second = d.Created(d.Device.CreateSampler(new SamplerDescription { MinFilter = Filter.Linear }));

            Assert.NotEqual(first, second);
            d.Device.Destroy(BackendObjectKind.Sampler, first);
            d.Device.Destroy(BackendObjectKind.Sampler, second);
        });
    }

    [Fact]
    public void Shaders_RealDevice_CreateFromSpirVOnly()
    {
        OnEveryAdapter(d =>
        {
            ulong module = d.Created(d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Vertex)));
            Result<ulong> none = d.Device.CreateShaderModule(new ShaderModuleDescription { Code = Array.Empty<ShaderCode>() });

            Assert.NotEqual(0UL, module);
            Assert.Equal(ErrorKind.Unsupported, none.Error.Kind);
            d.Device.Destroy(BackendObjectKind.ShaderModule, module);
        });
    }

    // The bindings shader's two groups in their order: a pipeline layout that swapped or repeated them wouldn't match the
    // shader, which the compute pipeline's creation reports.
    [Fact]
    public void Layouts_RealDevice_GroupsResolveInOrder()
    {
        OnEveryAdapter(d =>
        {
            Layouts layouts = CreateBindingsLayout(d);

            ulong pipeline = d.Created(d.Device.CreateComputePipeline(new ComputePipelineDescription { Layout = layouts.Handle, Compute = new ShaderStage(layouts.Module, "main") }));

            Assert.NotEqual(0UL, pipeline);
            d.Device.Destroy(BackendObjectKind.ComputePipeline, pipeline);
            Destroy(d, layouts);
        });
    }

    [Fact]
    public void Layouts_RealDevice_NoGroups()
    {
        OnEveryAdapter(d =>
        {
            ulong layout = d.Created(d.Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty }));

            Assert.NotEqual(0UL, layout);
            d.Device.Destroy(BackendObjectKind.PipelineLayout, layout);
        });
    }

    // The groups' layouts reach vkCreatePipelineLayout in the description's order, seen through the pipeline layout seam
    // of a device of the row's own: Vulkan can't report a layout's set order, and a pipeline made from a reordered layout
    // crashes the driver rather than failing validation, so no pipeline is made from the recorded layout.
    [Fact]
    public void Layouts_PipelineLayout_PassesGroupsInOrder()
    {
        OnEveryAdapter(d =>
        {
            RecordingLayouts recording = new();
            VulkanCallGate gate = new();
            VulkanDeviceCore core = d.Created(GpuDevices.Create(fixture.Raw.Instance, Adapter(d), gate, null));
            Result<VulkanDevice> created = VulkanDevice.Create(d.Parts(fixture.Raw.Instance) with { Core = core, Gate = gate, PipelineLayouts = recording }, d.Request, d.Handles.Table);
            if (created.IsFailure)
            {
                core.Dispose();
            }

            using VulkanDevice device = d.Created(created);
            ulong set0 = d.Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _bindingsSet0 }));
            ulong set1 = d.Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _bindingsSet1 }));

            ulong layout = d.Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { d.Handles.GroupLayout(set0), d.Handles.GroupLayout(set1) } }));

            Assert.True(device.TryGetNative(BackendObjectKind.BindGroupLayout, set0, out _, out ulong first), d.Name);
            Assert.True(device.TryGetNative(BackendObjectKind.BindGroupLayout, set1, out _, out ulong second), d.Name);
            Assert.Equal([first, second], recording.LastSets.Select(set => (ulong)set.VkHandle));
            device.Destroy(BackendObjectKind.PipelineLayout, layout);
            device.Destroy(BackendObjectKind.BindGroupLayout, set1);
            device.Destroy(BackendObjectKind.BindGroupLayout, set0);
        });
    }

    [Fact]
    public void Pipelines_RealDevice_GraphicsWithAndWithoutFragment()
    {
        OnEveryAdapter(d =>
        {
            Triangle triangle = CreateTriangle(d);
            GraphicsPipelineDescription description = TriangleDescription(triangle);

            ulong full = d.Created(d.Device.CreateGraphicsPipeline(description));
            ulong vertexOnly = d.Created(d.Device.CreateGraphicsPipeline(description with { Fragment = null, ColorTargets = ReadOnlyMemory<ColorTargetState>.Empty }));

            Assert.True(d.Device.Context.GraphicsPipelines.TryGet(full, out PipelineCache.Entry entry) && !entry.Pipeline.IsNull(), d.Name);
            Assert.NotEqual(full, vertexOnly);
            d.Device.Destroy(BackendObjectKind.GraphicsPipeline, full);
            d.Device.Destroy(BackendObjectKind.GraphicsPipeline, vertexOnly);
            Destroy(d, triangle);
        });
    }

    [Fact]
    public void Pipelines_RealDevice_ComputeInItsOwnTable()
    {
        OnEveryAdapter(d =>
        {
            Layouts layouts = CreateBindingsLayout(d);

            ulong pipeline = d.Created(d.Device.CreateComputePipeline(new ComputePipelineDescription { Layout = layouts.Handle, Compute = new ShaderStage(layouts.Module, "main") }));

            Assert.True(d.Device.Context.ComputePipelines.TryGet(pipeline, out _), d.Name);
            Assert.False(d.Device.Context.GraphicsPipelines.TryGet(pipeline, out _));
            d.Device.Destroy(BackendObjectKind.ComputePipeline, pipeline);
            Assert.Equal(0, d.Device.Context.ComputePipelines.Count);
            Destroy(d, layouts);
        });
    }

    // Each kind once: a real name (the layer checks the handle against the type), then a name whose call is replaced by
    // an injected fault, which proves the call was made; a stale id makes no call.
    [Fact]
    public void Names_RealDevice_EveryKindNamesItsObject()
    {
        OnEveryAdapter(d =>
        {
            List<(BackendObjectKind Kind, ulong Id)> objects = CreateOneOfEach(d);
            VulkanFaultInjector faults = new();
            d.Gate.Faults = faults;
            foreach ((BackendObjectKind kind, ulong id) in objects)
            {
                d.Device.SetDebugName(kind, id, "named"u8);
                faults.FailNth(VulkanCall.SetDebugUtilsObjectName, 1, VkResult.ErrorOutOfHostMemory);
                d.Device.SetDebugName(kind, id, "named"u8);
                Assert.False(StillArmed(faults, VulkanCall.SetDebugUtilsObjectName), $"{d.Name}: naming a {kind} made no call");
                d.Device.SetDebugName(kind, 0, "stale"u8);
                Assert.True(StillArmed(faults, VulkanCall.SetDebugUtilsObjectName), $"{d.Name}: a {kind} with a stale id made a call");
                d.Gate.Faults = faults = new VulkanFaultInjector();
            }

            d.Gate.Faults = null;
            DestroyAll(d, objects);
        });
    }

    [Fact]
    public void Destroy_StaleOrUndefined_DestroysNothing()
    {
        OnEveryAdapter(d =>
        {
            ulong buffer = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }, BackendMemory.DeviceLocal)).Id;
            d.Device.Destroy(BackendObjectKind.Buffer, buffer);

            d.Device.Destroy(BackendObjectKind.Buffer, buffer);
            ArgumentOutOfRangeException undefined = Assert.Throws<ArgumentOutOfRangeException>(() => d.Device.Destroy((BackendObjectKind)(-1), buffer));

            Assert.Equal("kind", undefined.ParamName);
        });
    }

    // Every kind left alive is destroyed by Dispose: the layer reports any child object still alive when the device goes.
    [Fact]
    public void Dispose_LiveObjects_DestroysEveryObjectOnce()
    {
        OnEveryAdapter(d =>
        {
            _ = CreateOneOfEach(d);

            d.Device.Dispose();
            d.Device.Dispose();

            Assert.True(d.Core.IsDisposed, d.Name);
            Assert.DoesNotContain(d.Log.Entries, e => e.Message.Contains("abandoned", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Properties_RealDevice_ReportTheCoreAndAdapter()
    {
        OnEveryAdapter(d =>
        {
            Assert.Same(d.Info, d.Device.Adapter);
            Assert.Equal(d.Core.Capabilities, d.Device.Capabilities);
            foreach (TextureFormat format in Enum.GetValues<TextureFormat>().Where(f => f != TextureFormat.Undefined))
            {
                Assert.Equal(d.Core.GetFormatSupport(format), d.Device.GetFormatSupport(format));
            }
        });
    }

    [Theory]
    [InlineData((int)VulkanCall.CreateVmaAllocator)]
    [InlineData((int)VulkanCall.CreatePipelineCache)]
    [InlineData((int)VulkanCall.CreateCommandPool)]
    [InlineData((int)VulkanCall.CreateFence)]
    public void Create_InjectedFailure_ReturnsItAndLeavesTheCore(int call)
    {
        OnEveryAdapter(d =>
        {
            VulkanFaultInjector faults = new();
            faults.FailNth((VulkanCall)call, 1, VkResult.ErrorOutOfDeviceMemory);
            using VulkanDeviceCore core = d.Created(GpuDevices.Create(fixture.Raw.Instance, Adapter(d), d.Gate, null));
            d.Gate.Faults = faults;

            Result<VulkanDevice> created = VulkanDevice.Create(d.Parts(fixture.Raw.Instance) with { Core = core }, d.Request, d.Handles.Table);

            d.Gate.Faults = null;
            Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfDeviceMemory), (created.Error.Kind, created.Error.NativeCode));
            Assert.False(core.IsDisposed);
        });
    }

    [Theory]
    [InlineData((int)VulkanCall.CreatePipelineCache, 1)]
    [InlineData((int)VulkanCall.CreateFence, 1)]
    [InlineData((int)VulkanCall.CreateFence, TestDevice.FramesInFlight)]
    [InlineData((int)VulkanCall.CreateQueryPool, 1)]
    public void Create_StepThrows_DestroysEverythingButTheCore(int call, int occurrence)
    {
        List<string> ran = [];
        OnEveryAdapter(d =>
        {
            if ((VulkanCall)call == VulkanCall.CreateQueryPool && !d.Core.Features.Has(GraphicsFeatures.TimestampQueries))
            {
                return;
            }

            ran.Add(d.Name);
            InsufficientMemoryException injected = new("injected in the device's creation");
            VulkanFaultInjector faults = new();
            faults.ThrowNth((VulkanCall)call, occurrence, injected);
            VulkanCallGate gate = new() { Faults = faults };
            VulkanDeviceCore core = d.Created(GpuDevices.Create(fixture.Raw.Instance, Adapter(d), gate, null));

            Assert.Same(injected, CreateThrows<InsufficientMemoryException>(d, core, gate));
        });

        Assert.NotEmpty(ran);
    }

    [Fact]
    public void Create_ConstructorThrows_DestroysEverythingButTheCore()
    {
        OnEveryAdapter(d =>
        {
            VulkanCallGate gate = new();
            VulkanDeviceCore core = d.Created(GpuDevices.Create(fixture.Raw.Instance, Adapter(d), gate, null));

            // No request makes the constructor throw, so the core loses what the sampler factory insists on, after every
            // other step has succeeded.
            CapabilitiesOf(core) = null;

            Assert.Equal("capabilities", CreateThrows<ArgumentNullException>(d, core, gate).ParamName);
        });
    }

    [Fact]
    public void Create_NullArguments_Throw()
    {
        using TestDevice d = new(fixture.Raw.Instance, fixture.Raw.Presenting()[0]);
        VulkanDevice.Parts parts = d.Parts(fixture.Raw.Instance);

        Assert.Equal("parts.Instance", Assert.Throws<ArgumentNullException>(() => VulkanDevice.Create(parts with { Instance = null! }, d.Request, d.Handles.Table)).ParamName);
        Assert.Equal("parts.Core", Assert.Throws<ArgumentNullException>(() => VulkanDevice.Create(parts with { Core = null! }, d.Request, d.Handles.Table)).ParamName);
        Assert.Equal("parts.Gate", Assert.Throws<ArgumentNullException>(() => VulkanDevice.Create(parts with { Gate = null! }, d.Request, d.Handles.Table)).ParamName);
        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() => VulkanDevice.Create(parts, null!, d.Handles.Table)).ParamName);
        Assert.Equal("objects", Assert.Throws<ArgumentNullException>(() => VulkanDevice.Create(parts, d.Request, null!)).ParamName);
    }

    // FailNth refuses to arm a call whose armed fault hasn't fired, so a throw proves the call wasn't made.
    internal static bool StillArmed(VulkanFaultInjector faults, VulkanCall call)
    {
        try
        {
            faults.FailNth(call, 1, VkResult.ErrorUnknown);
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static (long Errors, long Warnings) Counts(VulkanInstance instance) => (instance.ValidationErrors, instance.ValidationWarnings);

    // The core's capabilities, reached with UnsafeAccessorAttribute: it binds by name when first called, so a renamed
    // property fails the test with MissingFieldException.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "<Capabilities>k__BackingField")]
    private static extern ref GraphicsCapabilities? CapabilitiesOf(VulkanDeviceCore core);

    // Makes a device over the core, which must throw and leave the core alive, then destroys the core: the layer reports
    // every object left on it, all but VMA's allocator, which it can't see.
    private TException CreateThrows<TException>(TestDevice d, VulkanDeviceCore core, VulkanCallGate gate)
        where TException : Exception
    {
        VulkanInstance instance = fixture.Raw.Instance;
        int start = fixture.Sink.Entries.Count;
        (long Errors, long Warnings) before = Counts(instance);
        TException thrown;
        using (core)
        {
            thrown = Assert.Throws<TException>(() => VulkanDevice.Create(d.Parts(instance) with { Core = core, Gate = gate }, d.Request, d.Handles.Table));
            Assert.False(core.IsDisposed);
        }

        Assert.True(Counts(instance) == before, $"{d.Name}: {string.Join('\n', fixture.Sink.Entries.Skip(start).Select(e => e.Message))}");
        return thrown;
    }

    // The adapter a test device was made on, found again by name among the presenting ones.
    private GpuDevices.Adapter Adapter(TestDevice d) => fixture.Raw.Presenting().First(a => a.Candidate.Name == d.Name);

    // Runs the body once per presenting adapter on a device of its own at the given frames in flight, then checks that
    // validation reported no error or warning during it, the device's disposal included, and that the device's allocator
    // holds nothing.
    private void OnEveryAdapter(Action<TestDevice> body, int framesInFlight = TestDevice.FramesInFlight)
    {
        VulkanInstance instance = fixture.Raw.Instance;
        int start = fixture.Sink.Entries.Count;
        (long Errors, long Warnings) before = Counts(instance);
        List<string> ran = [];
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using (TestDevice device = new(instance, adapter, framesInFlight))
            {
                body(device);
            }

            ran.Add(adapter.Candidate.Name);
        }

        Assert.NotEmpty(ran);
        TestContext.Current.TestOutputHelper?.WriteLine("adapters: " + string.Join("; ", ran));
        string[] messages = [.. fixture.Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True(Counts(instance) == before && messages.Length == 0, string.Join('\n', messages));
    }

    private static Layouts CreateBindingsLayout(TestDevice d)
    {
        ulong set0 = d.Created(d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _bindingsSet0 }));
        ulong set1 = d.Created(d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _bindingsSet1 }));
        PipelineLayoutDescription description = new() { BindGroupLayouts = new[] { d.Handles.GroupLayout(set0), d.Handles.GroupLayout(set1) }, PushConstants = new(ShaderStages.Compute, 8) };
        ulong layout = d.Created(d.Device.CreatePipelineLayout(description));
        ulong module = d.Created(d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Compute)));
        return new Layouts(set0, set1, layout, d.Handles.PipelineLayout(layout), module, d.Handles.Module(module));
    }

    private static void Destroy(TestDevice d, in Layouts layouts)
    {
        d.Device.Destroy(BackendObjectKind.ShaderModule, layouts.ModuleId);
        d.Device.Destroy(BackendObjectKind.PipelineLayout, layouts.Layout);
        d.Device.Destroy(BackendObjectKind.BindGroupLayout, layouts.Set1);
        d.Device.Destroy(BackendObjectKind.BindGroupLayout, layouts.Set0);
    }

    private static Triangle CreateTriangle(TestDevice d)
    {
        ulong layout = d.Created(d.Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty }));
        ulong vertex = d.Created(d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Vertex)));
        ulong fragment = d.Created(d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Fragment)));
        return new Triangle(layout, vertex, fragment, d.Handles.PipelineLayout(layout), d.Handles.Module(vertex), d.Handles.Module(fragment));
    }

    private static void Destroy(TestDevice d, in Triangle triangle)
    {
        d.Device.Destroy(BackendObjectKind.ShaderModule, triangle.VertexId);
        d.Device.Destroy(BackendObjectKind.ShaderModule, triangle.FragmentId);
        d.Device.Destroy(BackendObjectKind.PipelineLayout, triangle.LayoutId);
    }

    // The cooked triangle shaders: one vertex buffer of a float2 position and a float4 color, one Rgba8Unorm target.
    private static GraphicsPipelineDescription TriangleDescription(in Triangle triangle) => new()
    {
        Layout = triangle.Layout,
        Vertex = new ShaderStage(triangle.Vertex, "main"),
        Fragment = new ShaderStage(triangle.Fragment, "main"),
        VertexBuffers = new VertexBufferLayout[] { new(24, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x4, 8) }) },
        Topology = PrimitiveTopology.TriangleList,
        ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, null) },
    };

    // One live object of every kind the device creates, unnamed, oldest first; the bind group is persistent.
    internal static List<(BackendObjectKind Kind, ulong Id)> CreateOneOfEach(TestDevice d)
    {
        ulong buffer = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform }, BackendMemory.HostUpload)).Id;
        ulong texture = d.Created(d.Device.CreateTexture(Target));
        ulong view = d.Created(d.Device.CreateTextureView(new TextureViewDescription { Texture = d.Handles.Texture(texture) }));
        ulong sampler = d.Created(d.Device.CreateSampler(new SamplerDescription()));
        Layouts layouts = CreateBindingsLayout(d);
        ulong compute = d.Created(d.Device.CreateComputePipeline(new ComputePipelineDescription { Layout = layouts.Handle, Compute = new ShaderStage(layouts.Module, "main") }));
        Triangle triangle = CreateTriangle(d);
        ulong graphics = d.Created(d.Device.CreateGraphicsPipeline(TriangleDescription(triangle)));
        BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(d.Handles.Buffer(buffer)))];
        ulong group = d.Created(d.Device.CreateBindGroup(new BindGroupDescription { Layout = d.Handles.GroupLayout(layouts.Set1), Entries = entries }));
        return
        [
            (BackendObjectKind.Buffer, buffer), (BackendObjectKind.Texture, texture), (BackendObjectKind.TextureView, view),
            (BackendObjectKind.Sampler, sampler), (BackendObjectKind.BindGroupLayout, layouts.Set0), (BackendObjectKind.BindGroupLayout, layouts.Set1),
            (BackendObjectKind.PipelineLayout, layouts.Layout), (BackendObjectKind.ShaderModule, layouts.ModuleId), (BackendObjectKind.ComputePipeline, compute),
            (BackendObjectKind.PipelineLayout, triangle.LayoutId), (BackendObjectKind.ShaderModule, triangle.VertexId),
            (BackendObjectKind.ShaderModule, triangle.FragmentId), (BackendObjectKind.GraphicsPipeline, graphics), (BackendObjectKind.BindGroup, group),
        ];
    }

    // Newest first, so every view goes before its texture.
    private static void DestroyAll(TestDevice d, List<(BackendObjectKind Kind, ulong Id)> objects)
    {
        for (int i = objects.Count - 1; i >= 0; i--)
        {
            d.Device.Destroy(objects[i].Kind, objects[i].Id);
        }
    }

    private readonly record struct Layouts(ulong Set0, ulong Set1, ulong Layout, PipelineLayoutHandle Handle, ulong ModuleId, ShaderModuleHandle Module);

    private readonly record struct Triangle(ulong LayoutId, ulong VertexId, ulong FragmentId, PipelineLayoutHandle Layout, ShaderModuleHandle Vertex, ShaderModuleHandle Fragment);
}
