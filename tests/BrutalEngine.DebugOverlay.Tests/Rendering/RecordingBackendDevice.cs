using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>
/// Forwards every call to a fake device, recording the creation descriptions into its <see cref="RecordingBackend"/> and
/// taking the backend's scripted creation failure before the fake sees the call.
/// </summary>
internal sealed class RecordingBackendDevice(IBackendDevice inner, RecordingBackend records) : IBackendDevice
{
    public GraphicsAdapterInfo Adapter => inner.Adapter;
    public GraphicsCapabilities Capabilities => inner.Capabilities;
    public long ValidationErrors => inner.ValidationErrors;
    public long ValidationWarnings => inner.ValidationWarnings;
    public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);
    public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory) => inner.CreateBuffer(description, memory);
    public Result<ulong> CreateTexture(in TextureDescription description) => inner.CreateTexture(description);
    public Result<ulong> CreateTextureView(in TextureViewDescription description) => inner.CreateTextureView(description);

    public Result<ulong> CreateSampler(in SamplerDescription description)
    {
        records.Samplers.Add(description);
        return records.TakeFailure(FakeBackendOperation.CreateSampler, out EngineError error) ? error : inner.CreateSampler(description);
    }

    public Result<ulong> CreateShaderModule(in ShaderModuleDescription description)
    {
        ShaderCode first = description.Code.Span[0];
        records.ShaderModules.Add((first.Bytes.ToArray(), first.Format, description.Code.Length, description.DebugName));
        return records.TakeFailure(FakeBackendOperation.CreateShaderModule, out EngineError error) ? error : inner.CreateShaderModule(description);
    }

    public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description)
    {
        records.BindGroupLayouts.Add(description);
        return records.TakeFailure(FakeBackendOperation.CreateBindGroupLayout, out EngineError error) ? error : inner.CreateBindGroupLayout(description);
    }

    public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description)
    {
        records.PipelineLayouts.Add(description);
        return records.TakeFailure(FakeBackendOperation.CreatePipelineLayout, out EngineError error) ? error : inner.CreatePipelineLayout(description);
    }

    public Result<ulong> CreateBindGroup(in BindGroupDescription description) => inner.CreateBindGroup(description);

    public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description)
    {
        records.GraphicsPipelines.Add(description);
        return records.TakeFailure(FakeBackendOperation.CreateGraphicsPipeline, out EngineError error) ? error : inner.CreateGraphicsPipeline(description);
    }

    public Result<ulong> CreateComputePipeline(ComputePipelineDescription description) => inner.CreateComputePipeline(description);
    public void SetDebugName(BackendObjectKind kind, ulong id, ReadOnlySpan<byte> utf8Name) => inner.SetDebugName(kind, id, utf8Name);
    public void Destroy(BackendObjectKind kind, ulong id) => inner.Destroy(kind, id);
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
}
