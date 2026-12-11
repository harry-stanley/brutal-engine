using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.DebugOverlay.Tests.Textures;

/// <summary>
/// Wraps the fake backend so every device it creates (those <see cref="GraphicsDevice.Recover"/> makes included) records
/// what the texture rows read and the fake doesn't keep: each texture's description and view, each bind group's
/// description, and the mapped memory of the live upload blocks, where the device stages written texels.
/// </summary>
internal sealed class TextureBackend(FakeGraphicsBackend inner) : IGraphicsBackend
{
    /// <summary>The fake device behind the newest device.</summary>
    public FakeBackendDevice LastFake => inner.LastDevice!;

    public string Name => inner.Name;

    /// <summary>Each texture created, with its backend id and the id of its default view, in order, across devices.</summary>
    public List<(ulong Id, TextureDescription Description, ulong View)> Textures { get; } = [];

    /// <summary>Each bind group created, in order, across devices.</summary>
    public List<(ulong Id, BindGroupLayoutHandle Layout, BindGroupEntry[] Entries, BindGroupLifetime Lifetime, string? DebugName)> BindGroups { get; } = [];

    /// <summary>Each copy into a texture the devices executed: the texture's backend id and the region, in order.</summary>
    public List<(ulong Texture, TextureRegion Region)> Copies { get; } = [];

    /// <summary>The live host-visible buffers of every live device: their ids, mapped memory and sizes.</summary>
    public List<(IBackendDevice Device, ulong Id, nint Mapped, long Size)> HostBuffers { get; } = [];

    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
    {
        Result<IBackendDevice> created = inner.CreateDevice(request, adapterIndex, objects);
        return created.TryGetValue(out IBackendDevice? device) ? new Device(device, this) : created;
    }

    /// <summary>
    /// Whether a live upload block holds the rectangle (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/>,
    /// <paramref name="height"/>) of <paramref name="pixels"/> (RGBA8, <paramref name="pitch"/> bytes per row) as the
    /// device stages a texture write: each row's texels, rows a multiple of 256 bytes apart.
    /// </summary>
    public bool Holds(byte[] pixels, int pitch, int x, int y, int width, int height)
    {
        int rowBytes = width * 4;
        int stride = (rowBytes + TextureBufferCopy.RowPitchAlignment - 1) & -TextureBufferCopy.RowPitchAlignment;
        ReadOnlySpan<byte> Row(int row) => pixels.AsSpan(((y + row) * pitch) + (x * 4), rowBytes);
        foreach ((_, _, nint mapped, long size) in HostBuffers)
        {
            byte[] memory = new byte[size];
            Marshal.Copy(mapped, memory, 0, memory.Length);
            for (int start = 0, found; (found = memory.AsSpan(start).IndexOf(Row(0))) >= 0; start += found + 1)
            {
                int at = start + found;
                bool all = at + ((long)stride * (height - 1)) + rowBytes <= memory.Length;
                for (int row = 1; all && row < height; row++)
                {
                    all = memory.AsSpan(at + (row * stride), rowBytes).SequenceEqual(Row(row));
                }

                if (all)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Forwards every call, recording on the way.
    private sealed class Device(IBackendDevice inner, TextureBackend records) : IBackendDevice
    {
        public GraphicsAdapterInfo Adapter => inner.Adapter;
        public GraphicsCapabilities Capabilities => inner.Capabilities;
        public long ValidationErrors => inner.ValidationErrors;
        public long ValidationWarnings => inner.ValidationWarnings;
        public FormatSupport GetFormatSupport(TextureFormat format) => inner.GetFormatSupport(format);

        public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory)
        {
            Result<BackendBuffer> created = inner.CreateBuffer(description, memory);
            if (created.TryGetValue(out BackendBuffer buffer) && buffer.MappedPointer != 0)
            {
                records.HostBuffers.Add((this, buffer.Id, buffer.MappedPointer, description.Size));
            }

            return created;
        }

        public Result<ulong> CreateTexture(in TextureDescription description)
        {
            Result<ulong> created = inner.CreateTexture(description);
            if (created.TryGetValue(out ulong id))
            {
                records.Textures.Add((id, description, 0));
            }

            return created;
        }

        public Result<ulong> CreateTextureView(in TextureViewDescription description)
        {
            Result<ulong> created = inner.CreateTextureView(description);
            int last = records.Textures.Count - 1;
            if (created.TryGetValue(out ulong view) && last >= 0 && records.Textures[last].View == 0)
            {
                records.Textures[last] = records.Textures[last] with { View = view };
            }

            return created;
        }

        public Result<ulong> CreateBindGroup(in BindGroupDescription description)
        {
            Result<ulong> created = inner.CreateBindGroup(description);
            if (created.TryGetValue(out ulong id))
            {
                records.BindGroups.Add((id, description.Layout, description.Entries.ToArray(), description.Lifetime, description.DebugName));
            }

            return created;
        }

        public void Destroy(BackendObjectKind kind, ulong id)
        {
            inner.Destroy(kind, id);
            _ = records.HostBuffers.RemoveAll(b => b.Device == this && b.Id == id && kind == BackendObjectKind.Buffer);
        }

        public void Dispose()
        {
            _ = records.HostBuffers.RemoveAll(b => b.Device == this);
            inner.Dispose();
        }

        public Result<ulong> CreateSampler(in SamplerDescription description) => inner.CreateSampler(description);
        public Result<ulong> CreateShaderModule(in ShaderModuleDescription description) => inner.CreateShaderModule(description);
        public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description) => inner.CreateBindGroupLayout(description);
        public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description) => inner.CreatePipelineLayout(description);
        public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description) => inner.CreateGraphicsPipeline(description);
        public Result<ulong> CreateComputePipeline(ComputePipelineDescription description) => inner.CreateComputePipeline(description);
        public void SetDebugName(BackendObjectKind kind, ulong id, ReadOnlySpan<byte> utf8Name) => inner.SetDebugName(kind, id, utf8Name);
        public Result<ulong> CreateSurface(WindowSurfaceSource source) => inner.CreateSurface(source);
        public void DestroySurface(ulong surface) => inner.DestroySurface(surface);
        public Result<BackendSwapchain> CreateSwapchain(in BackendSwapchainRequest request) => inner.CreateSwapchain(request);
        public void DestroySwapchain(ulong swapchain) => inner.DestroySwapchain(swapchain);
        public void GetSwapchainImage(ulong swapchain, int imageIndex, out ulong texture, out ulong view) => inner.GetSwapchainImage(swapchain, imageIndex, out texture, out view);
        public BackendAcquire AcquireImage(ulong swapchain, int frameSlot) => inner.AcquireImage(swapchain, frameSlot);
        public BackendPresent Present(ulong swapchain, int imageIndex) => inner.Present(swapchain, imageIndex);
        public Result WaitForFrame(int frameSlot) => inner.WaitForFrame(frameSlot);
        public Result<bool> IsFrameComplete(int frameSlot) => inner.IsFrameComplete(frameSlot);
        public Result BeginFrame(int frameSlot) => inner.BeginFrame(frameSlot);
        public Result Execute(in FramePlan plan)
        {
            for (var reader = new CommandReader(plan.Commands); reader.MoveNext();)
            {
                if (reader.Kind == CommandKind.CopyBufferToTexture)
                {
                    records.Copies.Add((reader.Payload<CopyBufferTextureCommand>().Texture, reader.Payload<CopyBufferTextureCommand>().Region));
                }
            }

            return inner.Execute(plan);
        }

        public bool TryReadTimestamps(int frameSlot, Span<ulong> ticks) => inner.TryReadTimestamps(frameSlot, ticks);
        public Result WaitIdle() => inner.WaitIdle();
        public void InjectValidationError() => inner.InjectValidationError();
    }
}
