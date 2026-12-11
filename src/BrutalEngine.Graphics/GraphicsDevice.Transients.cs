using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Validation;

namespace BrutalEngine.Graphics;

/// <content>Transient allocations from the upload ring and their alias handles (docs/design/graphics.md section 6).</content>
public sealed partial class GraphicsDevice
{
    private const string AllocateTransientApi = nameof(CommandList) + "." + nameof(CommandList.AllocateTransient);
    private const string CreateTransientTextureApi = nameof(CommandList) + "." + nameof(CommandList.CreateTransientTexture);

    // The open frame's blocks that have an alias, so the submit can make each one stale. Grows only past the most aliases
    // an earlier frame had.
    private readonly List<UploadRing> _aliased = [];

    // The transient render targets: created on first need, reused across frames, destroyed by Dispose.
    private readonly TransientTexturePool _transientTextures = new();

    /// <summary>The device side of <see cref="CommandList.AllocateTransient"/>; the list's documentation is the contract.</summary>
    internal Result AllocateTransient(CommandList commands, long byteCount, TransientUsage usage, out TransientAllocation allocation)
    {
        allocation = default;
        ThrowIfUnusable(AllocateTransientApi);
        ThrowIfNotOpenFrame(commands, AllocateTransientApi);
        CopyValidator.ValidateTransientAllocation(byteCount, usage);
        if (byteCount > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(byteCount),
                string.Create(CultureInfo.InvariantCulture, $"{AllocateTransientApi}: byteCount must be at most {int.MaxValue} (Data is a span), but is {byteCount}."));
        }

        if (!TryStage(byteCount, TransientAlignment(usage), AllocateTransientApi, out UploadRing? block, out long offset, out bool overflow, out EngineError error))
        {
            return error;
        }

        if (block.Alias.IsNull)
        {
            // Listed first, so a failed AddAlias leaves nothing live that the submit doesn't know about. The alias reports
            // the block's own usages: every transient usage and copy source, never copy destination.
            _aliased.Add(block);
            block.Alias = _handles.AddAlias(block.Id, new BufferDescription { Size = block.Capacity, Usage = StagingUsage, Memory = MemoryIntent.Upload });
        }

        if (overflow)
        {
            CountOverflow(byteCount, AllocateTransientApi);
        }

        allocation = new TransientAllocation(new BufferHandle(block.Alias), offset, block.Bytes(offset, (int)byteCount));
        return Result.Success;
    }

    /// <summary>The device side of <see cref="CommandList.CreateTransientTexture"/>; the list's documentation is the contract.</summary>
    internal Result<TextureHandle> CreateTransientTexture(CommandList commands, in TextureDescription description)
    {
        ThrowIfUnusable(CreateTransientTextureApi);
        ThrowIfNotOpenFrame(commands, CreateTransientTextureApi);
        ResourceValidator.Validate(description, Capabilities.Limits, Capabilities.Features);
        if ((description.Usage & ViewUsages) == 0)
        {
            throw new ArgumentException(
                $"{CreateTransientTextureApi}: TextureDescription.Usage {description.Usage} (debug name '{description.DebugName}') has no usage a view can be made for, and a transient texture is used through its default view: include Sampled, Storage, ColorTarget or DepthStencilTarget.",
                nameof(description));
        }

        if (IsLostCore)
        {
            return LostError(CreateTransientTextureApi);
        }

        // Only a texture whose last frame has completed: a frame still in flight may be writing it on the GPU.
        int index = _transientTextures.FindFree(description, _completedFrameNumber);
        if (index < 0)
        {
            _transientTextures.ReserveOne();

            // CreateTexture makes the texture and its default view with every check and failure path a texture has, and
            // registers both with the planner by backend id. The pool then takes the backend objects out of the handle
            // tables: they are the device's, and get a new pair of handles in each frame that uses them.
            Result<TextureHandle> created = CreateTexture(description);
            if (!created.TryGetValue(out TextureHandle texture))
            {
                return created;
            }

            ulong viewId = _handles.Remove(BackendObjectKind.TextureView, _handles.GetLink(BackendObjectKind.Texture, texture.Value), nameof(description));
            index = _transientTextures.Add(description, _handles.Remove(BackendObjectKind.Texture, texture.Value, nameof(description)), viewId);
        }

        ref TransientTexturePool.Entry entry = ref _transientTextures.Entries[index];
        entry.LastFrame = _frameNumber;

        // Listed before the handles exist: if issuing them throws, the planner only discards a texture nothing uses.
        _planner.States.AddTransientTexture(entry.TextureId);

        // Owned handles, like a swapchain image's: never counted, reported as leaks, destroyed or given other views.
        (entry.Texture, entry.View) = _handles.AddSwapchainImage(entry.TextureId, entry.ViewId, entry.Description);
        return new TextureHandle(entry.Texture);
    }

    // Uniform and storage offsets follow the device's limits, every other usage gets the ring's 16 bytes, and none gets
    // less. The limits are powers of two (Vulkan guarantees it), so the largest of them is a multiple of every other.
    private long TransientAlignment(TransientUsage usage)
    {
        GraphicsLimits limits = Capabilities.Limits;
        long alignment = UploadRing.Alignment;
        if ((usage & TransientUsage.Uniform) != 0)
        {
            alignment = Math.Max(alignment, limits.MinUniformBufferOffsetAlignment);
        }

        if ((usage & TransientUsage.Storage) != 0)
        {
            alignment = Math.Max(alignment, limits.MinStorageBufferOffsetAlignment);
        }

        return alignment;
    }

    // At SubmitFrame: the frame's aliases go stale. Their blocks stay: the slot's ring, or an overflow block its deletion
    // queue destroys.
    private void EndTransients()
    {
        foreach (UploadRing block in _aliased)
        {
            if (!block.Alias.IsNull)
            {
                _handles.RemoveAlias(block.Alias);
                block.Alias = default;
            }
        }

        _aliased.Clear();
    }

    // Dispose's part: each pooled texture's default view, then the texture. A frame's handles of them are owned entries,
    // which the handle tables never destroy.
    private void DestroyTransientTextures()
    {
        foreach (ref TransientTexturePool.Entry entry in _transientTextures.Entries)
        {
            _backend.Destroy(BackendObjectKind.TextureView, entry.ViewId);
            _backend.Destroy(BackendObjectKind.Texture, entry.TextureId);
        }

        _transientTextures.Clear();
    }

    // At SubmitFrame, on a lost device too: the frame's transient textures go stale and their pooled textures are free.
    private void EndTransientTextures()
    {
        foreach (ref TransientTexturePool.Entry entry in _transientTextures.Entries)
        {
            if (!entry.Texture.IsNull)
            {
                _ = _handles.Remove(BackendObjectKind.TextureView, entry.View, nameof(entry));
                _ = _handles.Remove(BackendObjectKind.Texture, entry.Texture, nameof(entry));
                (entry.Texture, entry.View) = (default, default);
            }
        }
    }
}
