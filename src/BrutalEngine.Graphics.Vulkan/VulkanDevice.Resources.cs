using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan;

/// <summary>The device's object creation, naming and destruction (docs/design/graphics-vulkan.md sections 6-9).</summary>
internal sealed partial class VulkanDevice
{
    /// <summary>The internal error for a view whose texture id isn't live: a front-end bug, reported without a driver call.</summary>
    internal const string StaleTexture = "texture view names no live texture of this device";

    /// <summary>The internal error for a swapchain whose surface id isn't live: a front-end bug, reported without a driver call.</summary>
    internal const string StaleSurface = "swapchain names no live surface of this device";

    /// <summary>The internal error for a bind group whose layout id isn't live: a front-end bug, reported without a driver call.</summary>
    internal const string StaleLayout = "bind group names no live bind group layout of this device";

    /// <summary>Creates a buffer through the buffer factory: mapped persistently in host memory, named after its description.</summary>
    /// <param name="description">The buffer's description, already validated.</param>
    /// <param name="memory">Where the buffer lives.</param>
    /// <returns>The buffer's id and mapped pointer, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <remarks>May allocate.</remarks>
    public Result<BackendBuffer> CreateBuffer(in BufferDescription description, BackendMemory memory) =>
        _gate.IsLost ? _gate.LostError : _buffers.Create(description, memory);

    /// <summary>Creates a texture through the texture factory.</summary>
    /// <param name="description">The texture's description, already validated.</param>
    /// <returns>The texture's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateTexture(in TextureDescription description) =>
        _gate.IsLost ? _gate.LostError : _textures.Create(description);

    /// <summary>
    /// Creates a view of a texture, whose handle resolves through the front end's table to a live texture; the view keeps
    /// that texture's id, so a render pass can use it after the front end has freed the handle.
    /// </summary>
    /// <param name="description">The view's description, already validated.</param>
    /// <returns>
    /// The view's id, the factory's failure, or the gate's loss without a driver call; a texture id that isn't live is the
    /// <see cref="ErrorKind.Native"/> error <see cref="StaleTexture"/>, with no driver call.
    /// </returns>
    /// <exception cref="StaleHandleException">The texture handle isn't in the front end's table (a front-end bug).</exception>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateTextureView(in TextureViewDescription description)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        ulong textureId = _objects.GetId(description.Texture);
        return _textures.Table.TryGet(textureId, out TextureFactory.Entry texture)
            ? _views.Create(description, texture, textureId)
            : new EngineError(ErrorKind.Native, StaleTexture);
    }

    /// <summary>Creates a sampler through the sampler factory.</summary>
    /// <param name="description">The sampler's description, already validated.</param>
    /// <returns>The sampler's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateSampler(in SamplerDescription description) =>
        _gate.IsLost ? _gate.LostError : _samplers.Create(description);

    /// <summary>Creates a shader module from the description's SPIR-V entry.</summary>
    /// <param name="description">The module's description, already validated.</param>
    /// <returns>The module's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateShaderModule(in ShaderModuleDescription description) =>
        _gate.IsLost ? _gate.LostError : _modules.Create(description);

    /// <summary>Creates a bind group layout (a descriptor set layout), keeping a copy of its entries for its bind groups.</summary>
    /// <param name="description">The layout's description, already validated.</param>
    /// <returns>The layout's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <remarks>Allocates (the copy).</remarks>
    public Result<ulong> CreateBindGroupLayout(in BindGroupLayoutDescription description)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        Result<ulong> created = _setLayouts.Create(description);
        if (created.TryGetValue(out ulong id))
        {
            _layoutEntries[id] = description.Entries.ToArray();
        }

        return created;
    }

    /// <summary>
    /// Creates a bind group: a descriptor set from the persistent pools, or for <see cref="BindGroupLifetime.Frame"/> from
    /// the open slot's frame pools, with every entry's handle resolved through the front end's table and written into it.
    /// </summary>
    /// <param name="description">The group's description, already validated against its layout.</param>
    /// <returns>
    /// The group's id; the pools' or the writer's failure, after which no group is left (a persistent set is freed, a
    /// frame set stays in its pool until the slot's next <c>BeginFrame</c>); <see cref="StaleLayout"/> without a driver
    /// call for a layout id that isn't live; or the gate's loss without a driver call.
    /// </returns>
    /// <exception cref="StaleHandleException">A handle isn't in the front end's table (a front-end bug).</exception>
    /// <remarks>
    /// The entries are resolved and written in slices of at most <see cref="BindGroupWriter.StackEntries"/> (32), one
    /// <c>vkUpdateDescriptorSets</c> call per slice, so the writer always builds its arrays on the stack: a group of any
    /// size writes without allocating. A failing slice stops the writes; the slices before it went into the set, which
    /// is never returned. A persistent group allocates (its table may grow); a frame group allocates no managed memory once
    /// the device's tables have grown to the most frame groups a frame has created.
    /// </remarks>
    public Result<ulong> CreateBindGroup(in BindGroupDescription description)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        ulong layoutId = _objects.GetId(description.Layout);
        if (!_setLayouts.Table.TryGet(layoutId, out SetLayoutFactory.Entry layout) || !_layoutEntries.TryGetValue(layoutId, out BindGroupLayoutEntry[]? bindings))
        {
            return new EngineError(ErrorKind.Native, StaleLayout);
        }

        bool frame = description.Lifetime == BindGroupLifetime.Frame;
        Result<PersistentPools.PooledSet> allocated = frame ? FrameSet(layout.Layout) : _persistentPools.Allocate(layout.Layout);
        if (!allocated.TryGetValue(out PersistentPools.PooledSet set))
        {
            return allocated.Error;
        }

        Result written = Write(set.Set, bindings, description.Entries);
        if (written.IsFailure)
        {
            // The write's error is the one reported; a frame set goes back with its pool's reset.
            if (!frame)
            {
                _ = _persistentPools.Free(set);
            }

            return written.Error;
        }

        ulong id = _bindGroups.Add(set);
        if (frame)
        {
            KeepFrameGroup(id);
        }

        return id;
    }

    /// <summary>Creates a pipeline layout from its groups' layouts, each handle resolved through the front end's table.</summary>
    /// <param name="description">The layout's description, already validated.</param>
    /// <returns>The layout's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <exception cref="StaleHandleException">A group's layout handle isn't in the front end's table (a front-end bug).</exception>
    /// <remarks>Resolves up to <see cref="PipelineLayoutFactory.StackSets"/> groups on the stack. May allocate.</remarks>
    public Result<ulong> CreatePipelineLayout(in PipelineLayoutDescription description)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        ReadOnlySpan<BindGroupLayoutHandle> groups = description.BindGroupLayouts.Span;
        Span<ulong> ids = groups.Length <= PipelineLayoutFactory.StackSets ? stackalloc ulong[PipelineLayoutFactory.StackSets] : new ulong[groups.Length];
        for (int i = 0; i < groups.Length; i++)
        {
            ids[i] = _objects.GetId(groups[i]);
        }

        return _pipelineLayouts.Create(description, ids[..groups.Length]);
    }

    /// <summary>Creates a graphics pipeline, its layout and modules resolved through the front end's table.</summary>
    /// <param name="description">The pipeline's description, already validated.</param>
    /// <returns>The pipeline's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <see langword="null"/> (a front-end bug).</exception>
    /// <exception cref="StaleHandleException">A handle isn't in the front end's table (a front-end bug).</exception>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateGraphicsPipeline(GraphicsPipelineDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        ulong fragment = description.Fragment is { } stage ? _objects.GetId(stage.Module) : 0;
        GraphicsPipelineFactory.Objects objects = new(_objects.GetId(description.Layout), _objects.GetId(description.Vertex.Module), fragment);
        return _graphicsPipelines.Create(description, objects);
    }

    /// <summary>Creates a compute pipeline, its layout and module resolved through the front end's table.</summary>
    /// <param name="description">The pipeline's description, already validated.</param>
    /// <returns>The pipeline's id, the factory's failure, or the gate's loss without a driver call.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <see langword="null"/> (a front-end bug).</exception>
    /// <exception cref="StaleHandleException">A handle isn't in the front end's table (a front-end bug).</exception>
    /// <remarks>May allocate.</remarks>
    public Result<ulong> CreateComputePipeline(ComputePipelineDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        return _computePipelines.Create(description, _objects.GetId(description.Layout), _objects.GetId(description.Compute.Module));
    }

    /// <summary>Names an object for debugging tools and validation messages, through <c>vkSetDebugUtilsObjectNameEXT</c>.</summary>
    /// <param name="kind">The object's kind.</param>
    /// <param name="id">The object's id; a stale id names nothing.</param>
    /// <param name="utf8Name">The name as UTF-8, without a NUL; cut at <see cref="DebugNames.BufferSize"/> bytes minus the NUL.</param>
    /// <remarks>
    /// Best effort: does nothing without <c>VK_EXT_debug_utils</c> or once the device is lost, and a failed call is logged
    /// once at <see cref="Core.Logging.LogLevel.Debug"/>. Never fails. Allocates nothing.
    /// </remarks>
    public void SetDebugName(BackendObjectKind kind, ulong id, ReadOnlySpan<byte> utf8Name)
    {
        if (!_gate.IsLost && TryGetNative(kind, id, out VkObjectType type, out ulong handle))
        {
            DebugNames.Set(_core, type, handle, utf8Name);
        }
    }

    /// <summary>Destroys an object at once, through its factory, and forgets its id.</summary>
    /// <param name="kind">The object's kind.</param>
    /// <param name="id">The object's id; a stale id destroys nothing.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> isn't a kind this device creates (a front-end bug).</exception>
    /// <remarks>
    /// Destroys after a reported loss too. After a timeout loss it only forgets the id, leaking the native object on
    /// purpose, because a hung GPU may still use it. Never fails. Allocates nothing.
    /// </remarks>
    public void Destroy(BackendObjectKind kind, ulong id)
    {
        bool forget = _gate.LostTimedOut;
        if (kind == BackendObjectKind.BindGroupLayout)
        {
            _ = _layoutEntries.Remove(id);
        }

        _ = kind switch
        {
            BackendObjectKind.Buffer => forget ? _buffers.Table.TryRemove(id, out _) : _buffers.Destroy(id),
            BackendObjectKind.Texture => forget ? _textures.Table.TryRemove(id, out _) : _textures.Destroy(id),
            BackendObjectKind.TextureView => forget ? _views.Table.TryRemove(id, out _) : _views.Destroy(id),
            BackendObjectKind.Sampler => forget ? _samplers.Table.TryRemove(id, out _) : _samplers.Destroy(id),
            BackendObjectKind.ShaderModule => forget ? _modules.Table.TryRemove(id, out _) : _modules.Destroy(id),
            BackendObjectKind.BindGroupLayout => forget ? _setLayouts.Table.TryRemove(id, out _) : _setLayouts.Destroy(id),
            BackendObjectKind.PipelineLayout => forget ? _pipelineLayouts.Table.TryRemove(id, out _) : _pipelineLayouts.Destroy(id),
            BackendObjectKind.GraphicsPipeline => forget ? _graphicsPipelines.Table.TryRemove(id, out _) : _graphicsPipelines.Destroy(id),
            BackendObjectKind.ComputePipeline => forget ? _computePipelines.Table.TryRemove(id, out _) : _computePipelines.Destroy(id),
            BackendObjectKind.BindGroup => _bindGroups.TryRemove(id, out PersistentPools.PooledSet set) && (forget || _persistentPools.Free(set).IsSuccess),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind this device creates."),
        };
    }

    // The native type and handle of a live object; false for a stale id. Internal for tests, which name the native objects
    // a timed-out loss leaves behind.
    internal bool TryGetNative(BackendObjectKind kind, ulong id, out VkObjectType type, out ulong handle)
    {
        (type, handle) = kind switch
        {
            BackendObjectKind.Buffer when _buffers.Table.TryGet(id, out BufferFactory.Entry e) => (VkObjectType.Buffer, (ulong)e.Buffer.VkHandle),
            BackendObjectKind.Texture when _textures.Table.TryGet(id, out TextureFactory.Entry e) => (VkObjectType.Image, (ulong)e.Image.VkHandle),
            BackendObjectKind.TextureView when _views.Table.TryGet(id, out ViewFactory.Entry e) => (VkObjectType.ImageView, (ulong)e.View.VkHandle),
            BackendObjectKind.Sampler when _samplers.Table.TryGet(id, out SamplerFactory.Entry e) => (VkObjectType.Sampler, (ulong)e.Sampler.VkHandle),
            BackendObjectKind.ShaderModule when _modules.Table.TryGet(id, out ShaderModuleFactory.Entry e) => (VkObjectType.ShaderModule, (ulong)e.Module.VkHandle),
            BackendObjectKind.BindGroupLayout when _setLayouts.Table.TryGet(id, out SetLayoutFactory.Entry e) => (VkObjectType.DescriptorSetLayout, (ulong)e.Layout.VkHandle),
            BackendObjectKind.PipelineLayout when _pipelineLayouts.Table.TryGet(id, out PipelineLayoutFactory.Entry e) => (VkObjectType.PipelineLayout, (ulong)e.Layout.VkHandle),
            BackendObjectKind.GraphicsPipeline when _graphicsPipelines.Table.TryGet(id, out PipelineCache.Entry e) => (VkObjectType.Pipeline, (ulong)e.Pipeline.VkHandle),
            BackendObjectKind.ComputePipeline when _computePipelines.Table.TryGet(id, out PipelineCache.Entry e) => (VkObjectType.Pipeline, (ulong)e.Pipeline.VkHandle),
            BackendObjectKind.BindGroup when _bindGroups.TryGet(id, out PersistentPools.PooledSet e) => (VkObjectType.DescriptorSet, (ulong)e.Set.VkHandle),
            _ => (default(VkObjectType), 0UL),
        };
        return handle != 0;
    }

    // A set from the open slot's frame pools, as a pooled set with no pool: frame groups are never freed singly.
    private Result<PersistentPools.PooledSet> FrameSet(VkDescriptorSetLayout layout)
    {
        Result<VkDescriptorSet> set = _framePools.Allocate(_openSlot, layout);
        return set.TryGetValue(out VkDescriptorSet value) ? new PersistentPools.PooledSet(default, value) : set.Error;
    }

    // Resolves and writes the entries in slices the writer keeps on the stack.
    private Result Write(VkDescriptorSet set, ReadOnlySpan<BindGroupLayoutEntry> bindings, ReadOnlySpan<BindGroupEntry> entries)
    {
        Span<BindGroupWriter.Resource> slice = stackalloc BindGroupWriter.Resource[BindGroupWriter.StackEntries];
        BindGroupWriter.Tables tables = new(_buffers.Table, _views.Table, _samplers.Table);
        for (int start = 0; start < entries.Length; start += BindGroupWriter.StackEntries)
        {
            int count = Math.Min(BindGroupWriter.StackEntries, entries.Length - start);
            for (int i = 0; i < count; i++)
            {
                slice[i] = Resolve(entries[start + i]);
            }

            Result written = _writer.Write(set, bindings, slice[..count], tables);
            if (written.IsFailure)
            {
                return written;
            }
        }

        return Result.Success;
    }

    // An entry with its resource's handle resolved to the backend id.
    private BindGroupWriter.Resource Resolve(in BindGroupEntry entry) => entry.Kind switch
    {
        BindGroupEntryKind.Buffer => new(entry.Kind, entry.Binding, entry.ArrayElement, _objects.GetId(entry.Buffer.Buffer), entry.Buffer.Offset, entry.Buffer.Size),
        BindGroupEntryKind.Texture => new(entry.Kind, entry.Binding, entry.ArrayElement, _objects.GetId(entry.View)),
        _ => new(entry.Kind, entry.Binding, entry.ArrayElement, _objects.GetId(entry.Sampler)),
    };

    // Records a frame group under the open slot, so the slot's next BeginFrame forgets it; the list only grows.
    private void KeepFrameGroup(ulong id)
    {
        ref ulong[] groups = ref _frameGroups[_openSlot];
        int count = _frameGroupCounts[_openSlot];
        if (count == groups.Length)
        {
            Array.Resize(ref groups, Math.Max(16, count * 2));
        }

        groups[count] = id;
        _frameGroupCounts[_openSlot] = count + 1;
    }
}
