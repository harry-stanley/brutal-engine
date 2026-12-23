using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>One write that reached a texture: where it went, and its texels without the padding between the rows.</summary>
internal sealed record TextureUpload(ulong Texture, int MipLevel, int ArrayLayer, TextureRegion Region, byte[] Texels);

/// <summary>
/// The fake backend, with what it doesn't keep: the description of each texture its devices make, and the texels that a
/// submitted frame copies into textures. The devices that a recovery makes record into the same lists.
/// </summary>
internal sealed class UploadBackend(FakeGraphicsBackend inner) : IGraphicsBackend
{
    /// <summary>Each texture made, with its backend id, in order.</summary>
    public List<(ulong Id, TextureDescription Description)> Textures { get; } = [];

    /// <summary>Each copy into a texture that a submitted frame had, in order.</summary>
    public List<TextureUpload> Uploads { get; } = [];

    /// <summary>What the next creation of a buffer throws, once: the device makes one when it takes the first texels.</summary>
    public Exception? NextBufferThrows { get; set; }

    public string Name => inner.Name;

    // The memory of each buffer that the CPU writes, by its backend id.
    private Dictionary<ulong, nint> Mapped { get; } = [];

    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
    {
        Result<IBackendDevice> created = inner.CreateDevice(request, adapterIndex, objects);
        return created.TryGetValue(out IBackendDevice? device) ? new Device(device, this) : created;
    }

    // Copies the rows out of the buffer they were staged in, which is only sure to hold them now.
    private void Record(in CopyBufferTextureCommand copy, int rowBytes)
    {
        byte[] texels = new byte[rowBytes * copy.Region.Height];
        for (int row = 0; row < copy.Region.Height; row++)
        {
            nint start = Mapped[copy.Buffer] + (nint)(copy.BufferOffset + ((long)row * copy.BytesPerRow));
            Marshal.Copy(start, texels, row * rowBytes, rowBytes);
        }

        Uploads.Add(new TextureUpload(copy.Texture, copy.MipLevel, copy.ArrayLayer, copy.Region, texels));
    }

    // Forwards every call, recording on the way.
    private sealed class Device(IBackendDevice inner, UploadBackend records) : IBackendDevice
    {
        public GraphicsAdapterInfo Adapter => inner.Adapter;
        public GraphicsCapabilities Capabilities => inner.Capabilities;
        public long ValidationErrors => inner.ValidationErrors;
        public long ValidationWarnings => inner.ValidationWarnings;
        public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);

        public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory)
        {
            if (records.NextBufferThrows is Exception exception)
            {
                records.NextBufferThrows = null;
                throw exception;
            }

            Result<BackendBuffer> created = inner.CreateBuffer(description, memory);
            if (created.TryGetValue(out BackendBuffer buffer))
            {
                records.Mapped[buffer.Id] = buffer.MappedPointer;
            }

            return created;
        }

        public Result<ulong> CreateTexture(in TextureDescription description)
        {
            Result<ulong> created = inner.CreateTexture(description);
            if (created.TryGetValue(out ulong id))
            {
                records.Textures.Add((id, description));
            }

            return created;
        }

        public Result Execute(in FramePlan plan)
        {
            for (var reader = new CommandReader(plan.Commands); reader.MoveNext();)
            {
                if (reader.Kind == CommandKind.CopyBufferToTexture)
                {
                    CopyBufferTextureCommand copy = reader.Payload<CopyBufferTextureCommand>();
                    TextureFormat format = records.Textures.Find(texture => texture.Id == copy.Texture).Description.Format;
                    records.Record(copy, copy.Region.Width * (format == TextureFormat.R8Unorm ? 1 : 4));
                }
            }

            return inner.Execute(plan);
        }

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
        public Result<BackendSwapchain> CreateSwapchain(in BackendSwapchainRequest request) => inner.CreateSwapchain(request);
        public void DestroySwapchain(ulong swapchain) => inner.DestroySwapchain(swapchain);

        public void GetSwapchainImage(ulong swapchain, int imageIndex, out ulong texture, out ulong view) =>
            inner.GetSwapchainImage(swapchain, imageIndex, out texture, out view);

        public BackendAcquire AcquireImage(ulong swapchain, int frameSlot) => inner.AcquireImage(swapchain, frameSlot);
        public BackendPresent Present(ulong swapchain, int imageIndex) => inner.Present(swapchain, imageIndex);
        public Result WaitForFrame(int frameSlot) => inner.WaitForFrame(frameSlot);
        public Result<bool> IsFrameComplete(int frameSlot) => inner.IsFrameComplete(frameSlot);
        public Result BeginFrame(int frameSlot) => inner.BeginFrame(frameSlot);
        public bool TryReadTimestamps(int frameSlot, Span<ulong> ticks) => inner.TryReadTimestamps(frameSlot, ticks);
        public Result WaitIdle() => inner.WaitIdle();
        public void InjectValidationError() => inner.InjectValidationError();
        public void Dispose() => inner.Dispose();
        public void DisposeForRecovery() => inner.DisposeForRecovery();
    }
}
