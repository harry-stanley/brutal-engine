using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>
/// The fake backend, with what it doesn't keep: the description of every object its devices are asked to make, in call
/// order, and a chosen creation that fails. The devices that a recovery makes record into the same list.
/// </summary>
internal sealed class RecordingBackend(FakeGraphicsBackend inner) : IGraphicsBackend
{
    /// <summary>
    /// The description of each creation asked for, the failed one included. A shader module's code is only valid during
    /// the call, so <see cref="ShaderCodes"/> holds copies.
    /// </summary>
    public List<object> Created { get; } = [];

    /// <summary>A copy of the code of each shader module in <see cref="Created"/>.</summary>
    public List<byte[]> ShaderCodes { get; } = [];

    /// <summary>
    /// The description of each sampler and graphics pipeline, by its backend id: what a recorded command means by it.
    /// </summary>
    public Dictionary<ulong, object> Made { get; } = [];

    /// <summary>
    /// The texture and the sampler of each bind group, by its backend id, in creation order. Not kept while the script
    /// records no calls, because it allocates.
    /// </summary>
    public List<(ulong Id, TextureViewHandle Texture, SamplerDescription Sampler)> BindGroups { get; } = [];

    /// <summary>The memory of each host-visible buffer, by its backend id.</summary>
    public Dictionary<ulong, nint> Mapped { get; } = [];

    /// <summary>
    /// What the frames that were decoded have copied into each buffer that has no memory in <see cref="Mapped"/>, by its
    /// backend id; 0xCD in every byte before.
    /// </summary>
    public Dictionary<ulong, byte[]> Contents { get; } = [];

    /// <summary>The creation that fails, by its index in <see cref="Created"/>; -1 (the default) for none.</summary>
    public int FailAt { get; set; } = -1;

    /// <summary>What the failing creation returns.</summary>
    public EngineError Error { get; set; } = new(ErrorKind.OutOfMemory, "Scripted by the test.", 7);

    /// <summary>What the failing creation throws instead, if set.</summary>
    public Exception? Exception { get; set; }

    public string Name => inner.Name;

    /// <summary>The descriptions of one type in <see cref="Created"/>.</summary>
    public T[] All<T>() => [.. Created.OfType<T>()];

    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects) =>
        inner.CreateDevice(request, adapterIndex, objects).TryGetValue(out IBackendDevice? device)
            ? new Device(device, this, objects)
            : throw new InvalidOperationException("The fake backend made no device.");

    private bool KeepsCalls => inner.Script.RecordCalls;

    // Records a creation; true with the error when it is the one that fails.
    private bool Fails(object description, out EngineError error)
    {
        Created.Add(description);
        error = Error;
        return Created.Count - 1 == FailAt && (Exception is null ? true : throw Exception);
    }

    private sealed class Device(IBackendDevice inner, RecordingBackend records, BackendObjectTable objects) : IBackendDevice
    {
        public GraphicsAdapterInfo Adapter => inner.Adapter;
        public GraphicsCapabilities Capabilities => inner.Capabilities;
        public long ValidationErrors => inner.ValidationErrors;
        public long ValidationWarnings => inner.ValidationWarnings;
        public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);

        public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory)
        {
            Result<BackendBuffer> made = records.Fails(description, out EngineError error) ? error : inner.CreateBuffer(description, memory);
            if (made.TryGetValue(out BackendBuffer buffer))
            {
                records.Mapped[buffer.Id] = buffer.MappedPointer;
                if (buffer.MappedPointer == 0 && records.KeepsCalls)
                {
                    byte[] contents = new byte[description.Size];
                    Array.Fill(contents, (byte)0xCD);
                    records.Contents[buffer.Id] = contents;
                }
            }

            return made;
        }

        public Result<ulong> CreateTexture(in TextureDescription description) =>
            records.Fails(description, out EngineError error) ? error : inner.CreateTexture(description);

        public Result<ulong> CreateTextureView(in TextureViewDescription description) =>
            records.Fails(description, out EngineError error) ? error : inner.CreateTextureView(description);

        public Result<ulong> CreateSampler(in SamplerDescription description) =>
            Keep(records.Fails(description, out EngineError error) ? error : inner.CreateSampler(description), description);

        public Result<ulong> CreateShaderModule(in ShaderModuleDescription description)
        {
            records.ShaderCodes.Add(description.Code.Span[0].Bytes.ToArray());
            return records.Fails(description, out EngineError error) ? error : inner.CreateShaderModule(description);
        }

        public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description) =>
            records.Fails(description, out EngineError error) ? error : inner.CreateBindGroupLayout(description);

        public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description) =>
            records.Fails(description, out EngineError error) ? error : inner.CreatePipelineLayout(description);

        public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description) =>
            Keep(records.Fails(description, out EngineError error) ? error : inner.CreateGraphicsPipeline(description), description);

        public Result<ulong> CreateBindGroup(in BindGroupDescription description)
        {
            Result<ulong> made = inner.CreateBindGroup(description);
            if (records.KeepsCalls && made.TryGetValue(out ulong id))
            {
                var sampler = (SamplerDescription)records.Made[objects.GetId(description.Entries[1].Sampler)];
                records.BindGroups.Add((id, description.Entries[0].View, sampler));
            }

            return made;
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
        public void DisposeForRecovery() => inner.DisposeForRecovery();

        private Result<ulong> Keep(Result<ulong> made, object description)
        {
            if (made.TryGetValue(out ulong id))
            {
                records.Made[id] = description;
            }

            return made;
        }
    }
}
