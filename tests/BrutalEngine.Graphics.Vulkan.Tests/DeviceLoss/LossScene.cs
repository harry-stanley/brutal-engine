using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;

/// <summary>
/// The objects a loss row needs before its injected call, made on one test device, and released after it, newest first:
/// destroying stays valid after a reported loss, so a row's release goes through the device as on a live one.
/// </summary>
internal sealed class LossScene(TestDevice d, VkSurfaceKHR surface)
{
    private static readonly BindGroupLayoutEntry[] _computeSet0 =
    [
        new(0, ShaderStages.Compute, BindingType.StorageBuffer),
        new(1, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
        new(2, ShaderStages.Compute, BindingType.SampledTexture, 2),
        new(3, ShaderStages.Compute, BindingType.Sampler),
        new(4, ShaderStages.Compute, BindingType.StorageTexture),
    ];

    private static readonly BindGroupLayoutEntry[] _uniformSet = [new(0, ShaderStages.Compute, BindingType.UniformBuffer)];

    private readonly List<(BackendObjectKind Kind, ulong Id)> _objects = [];
    private ulong _surface;
    private ulong _swapchain;

    public static TextureDescription Target => new() { Format = TextureFormat.Rgba8Unorm, Width = 64, Height = 64, Usage = TextureUsage.ColorTarget | TextureUsage.Sampled };

    public TestDevice D { get; } = d;

    public VulkanDevice Backend => D.Device;

    public static BufferDescription UniformBuffer => new() { Size = 64, Usage = BufferUsage.Uniform };

    public ulong Track(BackendObjectKind kind, ulong id)
    {
        _objects.Add((kind, id));
        return id;
    }

    /// <summary>What a creation answered: its error, or true once the object it made is tracked for release.</summary>
    public LossInjectionTests.Answer Made(BackendObjectKind kind, Result<ulong> created) =>
        created.TryGetValue(out ulong id) ? new(Value: Track(kind, id) != 0) : new(created.Error);

    public LossInjectionTests.Answer Made(Result<BackendBuffer> created) =>
        created.TryGetValue(out BackendBuffer buffer) ? new(Value: Track(BackendObjectKind.Buffer, buffer.Id) != 0) : new(created.Error);

    public ulong Buffer() => Track(BackendObjectKind.Buffer, D.Created(Backend.CreateBuffer(UniformBuffer, BackendMemory.HostUpload)).Id);

    public ulong Texture() => Track(BackendObjectKind.Texture, D.Created(Backend.CreateTexture(Target)));

    public ulong UniformLayout() => Track(BackendObjectKind.BindGroupLayout, D.Created(Backend.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _uniformSet })));

    /// <summary>A uniform layout and a buffer for a bind group of it; a description holds spans, so callers build it where they use it.</summary>
    public (BindGroupLayoutHandle Layout, BindGroupEntry[] Entries) UniformGroup() =>
        (D.Handles.GroupLayout(UniformLayout()), [BindGroupEntry.FromBuffer(0, new BufferBinding(D.Handles.Buffer(Buffer())))]);

    public ShaderModuleHandle Module(string name) => D.Handles.Module(Track(BackendObjectKind.ShaderModule, D.Created(Backend.CreateShaderModule(TestShaders.Module(name)))));

    // The cooked triangle shaders: one vertex buffer of a float2 position and a float4 color, one Rgba8Unorm target.
    public GraphicsPipelineDescription Triangle() => new()
    {
        Layout = PipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty }),
        Vertex = new ShaderStage(Module(TestShaders.Vertex), "main"),
        Fragment = new ShaderStage(Module(TestShaders.Fragment), "main"),
        VertexBuffers = new VertexBufferLayout[] { new(24, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x4, 8) }) },
        Topology = PrimitiveTopology.TriangleList,
        ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, null) },
    };

    // The cooked compute shader's two sets and its 8 bytes of push constants.
    public ComputePipelineDescription Compute()
    {
        ulong set0 = Track(BackendObjectKind.BindGroupLayout, D.Created(Backend.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _computeSet0 })));
        BindGroupLayoutHandle[] sets = [D.Handles.GroupLayout(set0), D.Handles.GroupLayout(UniformLayout())];
        PipelineLayoutHandle layout = PipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = sets, PushConstants = new(ShaderStages.Compute, 8) });
        return new ComputePipelineDescription { Layout = layout, Compute = new ShaderStage(Module(TestShaders.Compute), "main") };
    }

    /// <summary>Adopts the collection's surface (not owned), once, and makes a swapchain on it: a surface holds one at a time.</summary>
    public Result<BackendSwapchain> CreateSwapchain()
    {
        _surface = _surface != 0 ? _surface : Backend.AdoptSurface(surface, owned: false);
        // Mailbox where offered, so a hidden window's compositor never holds a present back; FIFO otherwise.
        Result<BackendSwapchain> created = Backend.CreateSwapchain(new BackendSwapchainRequest(_surface, PixelSizeWindow.Source(), new SwapchainOptions { PresentMode = PresentMode.Mailbox }, 0));
        _swapchain = created.TryGetValue(out BackendSwapchain swapchain) ? swapchain.Id : 0;
        return created;
    }

    /// <summary>The scene's swapchain, made on first use.</summary>
    public ulong Swapchain()
    {
        _ = _swapchain != 0 ? default : D.Created(CreateSwapchain());
        return _swapchain;
    }

    /// <summary>Gets the swapchain component behind the scene's swapchain, for rows that read its kept handles.</summary>
    public VulkanSwapchain SwapchainComponent() => StateSwapchain(LiveSwapchain(Backend, _swapchain));

    /// <summary>Waits for and opens slot 0, then acquires an image of the scene's swapchain with it.</summary>
    public BackendAcquire OpenAndAcquire()
    {
        ulong swapchain = Swapchain();
        Assert.True(Backend.WaitForFrame(0).IsSuccess && Backend.BeginFrame(0).IsSuccess, D.Name);
        return Backend.AcquireImage(swapchain, 0);
    }

    /// <summary>Acquires, then executes slot 0's frame, which clears the image and moves it to Present; the image's index.</summary>
    public int ExecuteClear()
    {
        BackendAcquire acquired = OpenAndAcquire();
        Assert.True(acquired.Status is SwapchainStatus.Success or SwapchainStatus.Suboptimal, $"{D.Name}: {acquired.Status}");
        Backend.GetSwapchainImage(_swapchain, acquired.ImageIndex, out ulong image, out _);
        ResourceTransition toClear = new() { Resource = image, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
        ResourceTransition toPresent = toClear with { Before = ResourceState.ColorTarget, After = ResourceState.Present };
        using PlanBuilder plan = new();
        plan.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toClear])
            .Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = 0 })
            .Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toPresent]);
        Assert.True(Backend.Execute(GraphicsInternals.NewFramePlan(0, 0, plan.Commands, [new SwapchainImageUse(_swapchain, acquired.ImageIndex)])).IsSuccess, D.Name);
        return acquired.ImageIndex;
    }

    /// <summary>A whole frame of slot 0 on the scene's swapchain, presented.</summary>
    public void PresentFrame()
    {
        int image = ExecuteClear();
        Assert.True(Backend.Present(_swapchain, image).Status is SwapchainStatus.Success or SwapchainStatus.Suboptimal, D.Name);
    }

    public BackendPresent Present() => Backend.Present(_swapchain, ExecuteClear());

    /// <summary>Opens slot 0 and submits a frame from it, which stays pending until it is waited for.</summary>
    public void SubmitFrame(ReadOnlySpan<byte> commands = default)
    {
        Assert.True(Backend.BeginFrame(0).IsSuccess, D.Name);
        Assert.True(Backend.Execute(GraphicsInternals.NewFramePlan(0, 0, commands, [])).IsSuccess, D.Name);
    }

    public Result Execute()
    {
        Assert.True(Backend.BeginFrame(0).IsSuccess, D.Name);
        return Backend.Execute(GraphicsInternals.NewFramePlan(0, 0, [], []));
    }

    /// <summary>Destroys what the scene made, newest first, after the device finished every submit (a raw wait, valid after a reported loss).</summary>
    public unsafe void Release()
    {
        Device native = D.Core.Device;

        // Sound: the device is alive (disposed only after this) and the command takes only its handle.
        _ = native.PInvoke.vkDeviceWaitIdle.Invoke(native.Handle);
        if (_swapchain != 0)
        {
            Backend.DestroySwapchain(_swapchain);
        }

        if (_surface != 0)
        {
            Backend.DestroySurface(_surface);
        }

        for (int i = _objects.Count - 1; i >= 0; i--)
        {
            Backend.Destroy(_objects[i].Kind, _objects[i].Id);
        }
    }

    /// <summary>The allocations the device's VMA allocator still holds.</summary>
    public uint VmaAllocations() => BackendLeakReport.VmaAllocationCount(Vma(Backend), default);

    private PipelineLayoutHandle PipelineLayout(in PipelineLayoutDescription description) =>
        D.Handles.PipelineLayout(Track(BackendObjectKind.PipelineLayout, D.Created(Backend.CreatePipelineLayout(description))));

    // The device's private allocator and swapchain table, reached with UnsafeAccessorAttribute: they bind by name when
    // first called, so a renamed member fails the rows that use them with a Missing*Exception, not the build.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_vma")]
    private static extern ref VmaHandle Vma(VulkanDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LiveSwapchain")]
    [return: UnsafeAccessorType("BrutalEngine.Graphics.Vulkan.VulkanDevice+SwapchainState, BrutalEngine.Graphics.Vulkan")]
    private static extern object LiveSwapchain(VulkanDevice device, ulong id);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Swapchain")]
    private static extern VulkanSwapchain StateSwapchain([UnsafeAccessorType("BrutalEngine.Graphics.Vulkan.VulkanDevice+SwapchainState, BrutalEngine.Graphics.Vulkan")] object state);
}
