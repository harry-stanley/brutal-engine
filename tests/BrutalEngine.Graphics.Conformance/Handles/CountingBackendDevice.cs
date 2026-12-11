using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Conformance.Lifetimes;

/// <summary>
/// Forwards every call to the backend's device unchanged and keeps the backend's object count: each object a creation
/// returned until <see cref="Destroy"/> destroys it (surfaces and swapchains aren't counted). It also counts creation
/// calls before forwarding them, so a test sees whether a refused description ever reached the backend.
/// </summary>
internal sealed class CountingBackendDevice(IBackendDevice inner, BackendObjectTable objects) : IBackendDevice
{
    private readonly HashSet<(BackendObjectKind Kind, ulong Id)> _live = [];

    /// <summary>Gets the front end's table of backend ids, which maps a live handle to its backend object.</summary>
    public BackendObjectTable Objects => objects;

    /// <summary>Gets the number of creation calls the front end made, failed ones included.</summary>
    public int CreateCalls { get; private set; }

    /// <summary>Gets the number of backend objects created and not yet destroyed.</summary>
    public int LiveCount => _live.Count;

    /// <summary>Gets the memory of the last buffer the front end asked for.</summary>
    public BackendMemory? LastBufferMemory { get; private set; }

    public GraphicsAdapterInfo Adapter => inner.Adapter;

    public GraphicsCapabilities Capabilities => inner.Capabilities;

    public long ValidationErrors => inner.ValidationErrors;

    public long ValidationWarnings => inner.ValidationWarnings;

    /// <summary>Returns whether the backend object is alive: created and not destroyed yet.</summary>
    public bool IsLive(BackendObjectKind kind, ulong id) => _live.Contains((kind, id));

    public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);

    public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory)
    {
        CreateCalls++;
        LastBufferMemory = memory;
        Result<BackendBuffer> created = inner.CreateBuffer(description, memory);
        if (created.TryGetValue(out BackendBuffer buffer))
        {
            _ = _live.Add((BackendObjectKind.Buffer, buffer.Id));
        }

        return created;
    }

    public Result<ulong> CreateTexture(in TextureDescription description) => Track(BackendObjectKind.Texture, inner.CreateTexture(description));

    public Result<ulong> CreateTextureView(in TextureViewDescription description) => Track(BackendObjectKind.TextureView, inner.CreateTextureView(description));

    public Result<ulong> CreateSampler(in SamplerDescription description) => Track(BackendObjectKind.Sampler, inner.CreateSampler(description));

    public Result<ulong> CreateShaderModule(in ShaderModuleDescription description) =>
        Track(BackendObjectKind.ShaderModule, inner.CreateShaderModule(description));

    public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description) =>
        Track(BackendObjectKind.BindGroupLayout, inner.CreateBindGroupLayout(description));

    public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description) =>
        Track(BackendObjectKind.PipelineLayout, inner.CreatePipelineLayout(description));

    public Result<ulong> CreateBindGroup(in BindGroupDescription description) => Track(BackendObjectKind.BindGroup, inner.CreateBindGroup(description));

    public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description) =>
        Track(BackendObjectKind.GraphicsPipeline, inner.CreateGraphicsPipeline(description));

    public Result<ulong> CreateComputePipeline(ComputePipelineDescription description) =>
        Track(BackendObjectKind.ComputePipeline, inner.CreateComputePipeline(description));

    public void SetDebugName(BackendObjectKind kind, ulong id, ReadOnlySpan<byte> utf8Name) => inner.SetDebugName(kind, id, utf8Name);

    public void Destroy(BackendObjectKind kind, ulong id)
    {
        _ = _live.Remove((kind, id));
        inner.Destroy(kind, id);
    }

    public Result<ulong> CreateSurface(WindowSurfaceSource source) => inner.CreateSurface(source);

    public void DestroySurface(ulong surface) => inner.DestroySurface(surface);

    public Result<BackendSwapchain> CreateSwapchain(in BackendSwapchainRequest request) => inner.CreateSwapchain(request);

    public void DestroySwapchain(ulong swapchain) => inner.DestroySwapchain(swapchain);

    public void GetSwapchainImage(ulong swapchain, int imageIndex, out ulong texture, out ulong view) =>
        inner.GetSwapchainImage(swapchain, imageIndex, out texture, out view);

    public BackendAcquire AcquireImage(ulong swapchain, int frameSlot) => inner.AcquireImage(swapchain, frameSlot);

    public BackendPresent Present(ulong swapchain, int imageIndex) => inner.Present(swapchain, imageIndex);

    public Result WaitForFrame(int frameSlot) => inner.WaitForFrame(frameSlot);

    public Result<bool> IsFrameComplete(int frameSlot) => inner.IsFrameComplete(frameSlot);

    public Result BeginFrame(int frameSlot) => inner.BeginFrame(frameSlot);

    public Result Execute(in FramePlan plan) => inner.Execute(plan);

    public bool TryReadTimestamps(int frameSlot, Span<ulong> ticks) => inner.TryReadTimestamps(frameSlot, ticks);

    public Result WaitIdle() => inner.WaitIdle();

    public void InjectValidationError() => inner.InjectValidationError();

    public void Dispose() => inner.Dispose();

    private Result<ulong> Track(BackendObjectKind kind, Result<ulong> created)
    {
        CreateCalls++;
        if (created.TryGetValue(out ulong id))
        {
            _ = _live.Add((kind, id));
        }

        return created;
    }
}
