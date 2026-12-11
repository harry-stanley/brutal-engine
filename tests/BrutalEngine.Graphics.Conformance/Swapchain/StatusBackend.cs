using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Conformance.Swapchain;

/// <summary>Where <see cref="StatusBackendDevice.Force"/> replaces a status.</summary>
internal enum ForcedAt
{
    /// <summary>The next <see cref="IBackendDevice.AcquireImage"/>.</summary>
    Acquire,

    /// <summary>The next <see cref="IBackendDevice.Present"/>.</summary>
    Present,
}

/// <summary>
/// Wraps the suite's backend so the device it creates is a <see cref="StatusBackendDevice"/>, which can replace the next
/// acquire's or present's status: the conformance suite's way to force out-of-date, suboptimal and surface lost
/// (docs/design/graphics.md section 15, the Swapchain row), which the front end's fault seam can't (it forces only device
/// loss). Everything else goes through unchanged, so the backend under test still does the work.
/// </summary>
internal sealed class StatusBackend(IGraphicsBackend inner) : IGraphicsBackend
{
    /// <summary>Gets the wrapper of the device the backend created last, or <see langword="null"/> before the first.</summary>
    public StatusBackendDevice? Device { get; private set; }

    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <inheritdoc/>
    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    /// <inheritdoc/>
    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
    {
        Result<IBackendDevice> created = inner.CreateDevice(request, adapterIndex, objects);
        if (!created.TryGetValue(out IBackendDevice? device))
        {
            return created;
        }

        Device = new StatusBackendDevice(device);
        return new Result<IBackendDevice>(Device);
    }
}

/// <summary>
/// Forwards every call to the backend's device, except that one forced status replaces the next acquire's or present's:
/// a forced suboptimal acquire keeps the image the backend really acquired; a forced out-of-date or surface-lost acquire
/// returns without acquiring, so no acquire semaphore is left signalled; a forced present status replaces the status of a
/// present the backend really made. It counts the acquires and swapchain creations the front end asked for.
/// </summary>
internal sealed class StatusBackendDevice(IBackendDevice inner) : IBackendDevice
{
    // The native codes the Vulkan backend reports with each status (VkResult): VK_SUBOPTIMAL_KHR,
    // VK_ERROR_OUT_OF_DATE_KHR and VK_ERROR_SURFACE_LOST_KHR.
    private const int Suboptimal = 1000001003;
    private const int OutOfDate = -1000001004;
    private const int SurfaceLost = -1000000000;

    private SwapchainStatus _forced;
    private ForcedAt _at;

    /// <summary>Gets the number of acquires the front end asked for, forced ones included.</summary>
    public int AcquireCalls { get; private set; }

    /// <summary>Gets the number of swapchain creations the front end asked for, recreations included.</summary>
    public int SwapchainCreations { get; private set; }

    /// <summary>Gets whether a forced status is still waiting for its call.</summary>
    public bool IsArmed => _forced != SwapchainStatus.Success;

    public GraphicsAdapterInfo Adapter => inner.Adapter;

    public GraphicsCapabilities Capabilities => inner.Capabilities;

    public long ValidationErrors => inner.ValidationErrors;

    public long ValidationWarnings => inner.ValidationWarnings;

    /// <summary>Makes the next call of <paramref name="at"/> report <paramref name="status"/>.</summary>
    /// <param name="status">Suboptimal, out of date or surface lost.</param>
    /// <param name="at">The call to replace.</param>
    public void Force(SwapchainStatus status, ForcedAt at)
    {
        if (status is not (SwapchainStatus.Suboptimal or SwapchainStatus.OutOfDate or SwapchainStatus.SurfaceLost))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "Only Suboptimal, OutOfDate and SurfaceLost are forced.");
        }

        (_forced, _at) = (status, at);
    }

    public BackendAcquire AcquireImage(ulong swapchain, int frameSlot)
    {
        AcquireCalls++;
        SwapchainStatus forced = Take(ForcedAt.Acquire);
        if (forced is SwapchainStatus.OutOfDate or SwapchainStatus.SurfaceLost)
        {
            return new BackendAcquire(forced, -1, NativeCode(forced));
        }

        BackendAcquire acquired = inner.AcquireImage(swapchain, frameSlot);
        return forced == SwapchainStatus.Suboptimal && acquired.Status == SwapchainStatus.Success
            ? acquired with { Status = SwapchainStatus.Suboptimal, NativeCode = Suboptimal }
            : acquired;
    }

    public BackendPresent Present(ulong swapchain, int imageIndex)
    {
        BackendPresent presented = inner.Present(swapchain, imageIndex);
        SwapchainStatus forced = Take(ForcedAt.Present);
        return forced != SwapchainStatus.Success && presented.Status == SwapchainStatus.Success
            ? new BackendPresent(forced, NativeCode(forced))
            : presented;
    }

    public Result<BackendSwapchain> CreateSwapchain(in BackendSwapchainRequest request)
    {
        SwapchainCreations++;
        return inner.CreateSwapchain(request);
    }

    public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);

    public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory) => inner.CreateBuffer(description, memory);

    public Result<ulong> CreateTexture(in TextureDescription description) => inner.CreateTexture(description);

    public Result<ulong> CreateTextureView(in TextureViewDescription description) => inner.CreateTextureView(description);

    public Result<ulong> CreateSampler(in SamplerDescription description) => inner.CreateSampler(description);

    public Result<ulong> CreateShaderModule(in ShaderModuleDescription description) => inner.CreateShaderModule(description);

    public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description) => inner.CreateBindGroupLayout(description);

    public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description) => inner.CreatePipelineLayout(description);

    public Result<ulong> CreateBindGroup(in BindGroupDescription description) => inner.CreateBindGroup(description);

    public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description) => inner.CreateGraphicsPipeline(description);

    public Result<ulong> CreateComputePipeline(ComputePipelineDescription description) => inner.CreateComputePipeline(description);

    public void SetDebugName(BackendObjectKind kind, ulong id, ReadOnlySpan<byte> utf8Name) => inner.SetDebugName(kind, id, utf8Name);

    public void Destroy(BackendObjectKind kind, ulong id) => inner.Destroy(kind, id);

    public Result<ulong> CreateSurface(WindowSurfaceSource source) => inner.CreateSurface(source);

    public void DestroySurface(ulong surface) => inner.DestroySurface(surface);

    public void DestroySwapchain(ulong swapchain) => inner.DestroySwapchain(swapchain);

    public void GetSwapchainImage(ulong swapchain, int imageIndex, out ulong texture, out ulong view) =>
        inner.GetSwapchainImage(swapchain, imageIndex, out texture, out view);

    public Result WaitForFrame(int frameSlot) => inner.WaitForFrame(frameSlot);

    public Result<bool> IsFrameComplete(int frameSlot) => inner.IsFrameComplete(frameSlot);

    public Result BeginFrame(int frameSlot) => inner.BeginFrame(frameSlot);

    public Result Execute(in FramePlan plan) => inner.Execute(plan);

    public bool TryReadTimestamps(int frameSlot, Span<ulong> ticks) => inner.TryReadTimestamps(frameSlot, ticks);

    public Result WaitIdle() => inner.WaitIdle();

    public void InjectValidationError() => inner.InjectValidationError();

    public void DisposeForRecovery() => inner.DisposeForRecovery();

    public void Dispose() => inner.Dispose();

    private static int NativeCode(SwapchainStatus status) => status switch
    {
        SwapchainStatus.Suboptimal => Suboptimal,
        SwapchainStatus.OutOfDate => OutOfDate,
        _ => SurfaceLost,
    };

    // The forced status when this call is the armed one (it is then disarmed), Success otherwise.
    private SwapchainStatus Take(ForcedAt at)
    {
        if (_forced == SwapchainStatus.Success || _at != at)
        {
            return SwapchainStatus.Success;
        }

        SwapchainStatus forced = _forced;
        _forced = SwapchainStatus.Success;
        return forced;
    }
}
