using System;
using System.Globalization;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Validation;

namespace BrutalEngine.Graphics;

/// <content>Resource creation and destruction (docs/design/graphics.md sections 1 and 5).</content>
public sealed partial class GraphicsDevice
{
    private const string DestroyApi = nameof(GraphicsDevice) + "." + nameof(Destroy);
    private const string CreateBufferApi = nameof(GraphicsDevice) + "." + nameof(CreateBuffer);
    private const string CreateTextureApi = nameof(GraphicsDevice) + "." + nameof(CreateTexture);
    private const string CreateTextureViewApi = nameof(GraphicsDevice) + "." + nameof(CreateTextureView);
    private const string CreateSamplerApi = nameof(GraphicsDevice) + "." + nameof(CreateSampler);

    // The usages a view can be made for; a texture with none of them (copy-only) has no views at all, which Vulkan
    // requires (VUID-VkImageViewCreateInfo-image-04441).
    private const TextureUsage ViewUsages = TextureUsage.Sampled | TextureUsage.Storage | TextureUsage.ColorTarget | TextureUsage.DepthStencilTarget;

    // Which layouts each live pipeline layout, pipeline and persistent bind group was made from, and the destroyed layouts
    // they keep alive (docs/design/graphics.md section 1, "Dependent objects").
    private readonly LayoutReferences _layoutReferences = new();

    /// <summary>Creates a buffer.</summary>
    /// <param name="description">The buffer's size, usage, memory intent and debug name.</param>
    /// <returns>
    /// The buffer's handle; the device owns the buffer until <see cref="Destroy(BufferHandle)"/> or <see cref="Dispose"/>.
    /// A backend failure is returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/>
    /// after device loss. Every creation reports loss so: on a lost device without calling the backend, and a backend
    /// <see cref="ErrorKind.Timeout"/> (a hung GPU) as <see cref="ErrorKind.Unavailable"/> too; either backend loss marks
    /// the device lost and raises <see cref="DeviceLost"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The description breaks a structural rule (docs/design/graphics.md section 5).</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value in the description is outside its range or enum.</exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend buffer is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every buffer handle slot is live or retired (the kind's handle allocator is exhausted); the new backend buffer is
    /// destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The description is checked before the backend sees it. The memory intent picks the backend memory:
    /// <see cref="MemoryIntent.GpuOnly"/> is <see cref="BackendMemory.DeviceLocal"/>, <see cref="MemoryIntent.Upload"/>
    /// <see cref="BackendMemory.DeviceLocalHostVisiblePreferred"/> and <see cref="MemoryIntent.Readback"/>
    /// <see cref="BackendMemory.HostReadback"/>. A non-empty debug name names the backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<BufferHandle> CreateBuffer(in BufferDescription description)
    {
        ThrowIfUnusable(nameof(GraphicsDevice) + "." + nameof(CreateBuffer));
        ResourceValidator.Validate(description);
        BackendMemory memory = description.Memory switch
        {
            MemoryIntent.Upload => BackendMemory.DeviceLocalHostVisiblePreferred,
            MemoryIntent.Readback => BackendMemory.HostReadback,
            _ => BackendMemory.DeviceLocal,
        };

        if (TryRefuse(FaultSeam.Operation.CreateBuffer, CreateBufferApi, out EngineError refused))
        {
            return refused;
        }

        _planner.States.Reserve(isTexture: false);
        Result<BackendBuffer> created = _backend.CreateBuffer(description, memory);
        if (!created.TryGetValue(out BackendBuffer buffer))
        {
            return CreationFailed(CreateBufferApi, created.Error);
        }

        Handle handle = Register(BackendObjectKind.Buffer, buffer.Id, description.DebugName, link: default);
        _handles.SetBuffer(handle, description, buffer.MappedPointer);
        _planner.States.AddBuffer(buffer.Id);
        return new BufferHandle(handle);
    }

    /// <summary>Creates a texture and, unless it is copy-only, its default view.</summary>
    /// <param name="description">The texture's format, size, layers, mip levels, sample count, usage and debug name.</param>
    /// <returns>
    /// The texture's handle; the device owns the texture and any default view until <see cref="Destroy(TextureHandle)"/> or
    /// <see cref="Dispose"/>. Fails with <see cref="ErrorKind.Unsupported"/> when <see cref="GetFormatSupport"/> lacks a use
    /// the usage needs, or <see cref="FormatSupport.Multisample"/> for a sample count above 1 (the message names the
    /// format and what is missing), or when a color format's sample count above 1 isn't in
    /// <see cref="GraphicsLimits.ColorSampleCounts"/> (the message names the count). A backend failure is returned
    /// unchanged: <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/> after device loss; a failed
    /// default view destroys the texture first.
    /// </returns>
    /// <exception cref="ArgumentException">The description breaks a structural rule (docs/design/graphics.md section 5).</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A value in the description is outside its range or enum, or a side or the layers exceed <see cref="Capabilities"/>'
    /// limits.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend objects are destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every texture or texture view handle slot is live or retired (that kind's handle allocator is exhausted); the new
    /// backend objects are destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// <para>
    /// The description is checked first, then the format's support: <see cref="TextureUsage.Sampled"/>,
    /// <see cref="TextureUsage.Storage"/>, <see cref="TextureUsage.ColorTarget"/>, <see cref="TextureUsage.DepthStencilTarget"/>,
    /// <see cref="TextureUsage.CopySource"/> and <see cref="TextureUsage.CopyDestination"/> each need the
    /// <see cref="FormatSupport"/> flag of the same name, and a sample count above 1 needs
    /// <see cref="FormatSupport.Multisample"/>. For a color format the count must also be in
    /// <see cref="GraphicsLimits.ColorSampleCounts"/>; depth formats need only the flag, because their sample counts
    /// aren't reported yet. Only then does the backend see it.
    /// </para>
    /// <para>
    /// The default view covers every mip level and layer: a <see cref="TextureViewDimension.Texture2D"/> view for one layer,
    /// <see cref="TextureViewDimension.Texture2DArray"/> for more; <see cref="GetDefaultView"/> returns it. Only a usage with
    /// <see cref="TextureUsage.Sampled"/>, <see cref="TextureUsage.Storage"/>, <see cref="TextureUsage.ColorTarget"/> or
    /// <see cref="TextureUsage.DepthStencilTarget"/> gets one. A copy-only texture (<see cref="TextureUsage.CopySource"/>
    /// and/or <see cref="TextureUsage.CopyDestination"/> alone) is a single backend object: the backend is asked for no
    /// view, and <see cref="GetDefaultView"/> and <see cref="CreateTextureView"/> refuse it. A non-empty debug name names
    /// every backend object made. Owner thread. Allocates.
    /// </para>
    /// </remarks>
    public Result<TextureHandle> CreateTexture(in TextureDescription description)
    {
        ThrowIfUnusable(nameof(GraphicsDevice) + "." + nameof(CreateTexture));
        ResourceValidator.Validate(description, Capabilities.Limits, Capabilities.Features);
        if (TryRefuse(FaultSeam.Operation.CreateTexture, CreateTextureApi, out EngineError refused))
        {
            return refused;
        }

        FormatSupport missing = RequiredSupport(description) & ~_backend.GetFormatSupport(description.Format);
        if (missing != FormatSupport.None)
        {
            return new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"CreateTexture '{description.DebugName}': format {description.Format} lacks {missing} support on this device (usage {description.Usage}, {description.SampleCount} samples)."));
        }

        SampleCounts colorCounts = Capabilities.Limits.ColorSampleCounts;
        if (description.SampleCount > 1 && !TextureFormatInfo.IsDepth(description.Format)
            && (colorCounts & (SampleCounts)description.SampleCount) == 0)
        {
            return new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"CreateTexture '{description.DebugName}': {description.SampleCount} samples aren't supported for color format {description.Format} on this device (supported counts: {colorCounts})."));
        }

        _planner.States.Reserve(isTexture: true);
        _planner.Uses.ReserveView();
        Result<ulong> created = _backend.CreateTexture(description);
        if (!created.TryGetValue(out ulong textureId))
        {
            return CreationFailed(CreateTextureApi, created.Error);
        }

        try
        {
            _planner.States.AddTexture(textureId, description.MipLevels, description.ArrayLayers, description.DebugName);
        }
        catch
        {
            _backend.Destroy(BackendObjectKind.Texture, textureId);
            throw;
        }

        Handle texture = Register(BackendObjectKind.Texture, textureId, description.DebugName, link: default);
        if ((description.Usage & ViewUsages) == 0)
        {
            _handles.SetTexture(texture, description, defaultView: default);
            return new TextureHandle(texture);
        }

        var viewDescription = new TextureViewDescription
        {
            Texture = new TextureHandle(texture),
            Dimension = description.ArrayLayers > 1 ? TextureViewDimension.Texture2DArray : TextureViewDimension.Texture2D,
            MipLevelCount = description.MipLevels,
            ArrayLayerCount = description.ArrayLayers,
            DebugName = description.DebugName,
        };
        Result<ulong> view = Faults.TryTake(FaultSeam.Operation.CreateTextureView, out EngineError fault) ? fault : _backend.CreateTextureView(viewDescription);
        Handle defaultView = default;
        try
        {
            if (view.TryGetValue(out ulong viewId))
            {
                defaultView = Register(BackendObjectKind.TextureView, viewId, description.DebugName, texture);
                _planner.Uses.AddView(viewId, textureId, new SubresourceRange(0, description.MipLevels, 0, description.ArrayLayers));
            }
        }
        finally
        {
            if (defaultView.IsNull)
            {
                _planner.States.Remove(isTexture: true, textureId);
                _backend.Destroy(BackendObjectKind.Texture, _handles.Remove(BackendObjectKind.Texture, texture, nameof(description)));
            }
        }

        if (defaultView.IsNull)
        {
            return CreationFailed(CreateTextureApi, view.Error);
        }

        _handles.SetTexture(texture, description, defaultView);
        return new TextureHandle(texture);
    }

    /// <summary>Returns the default view a texture was created with.</summary>
    /// <param name="texture">A live texture of this device with a view-compatible usage.</param>
    /// <returns>
    /// The view of every mip level and layer, live as long as the texture; the same handle on every call.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="texture"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="texture"/> isn't a live texture of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live texture
    /// here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="texture"/> is copy-only: its usage has none of <see cref="TextureUsage.Sampled"/>,
    /// <see cref="TextureUsage.Storage"/>, <see cref="TextureUsage.ColorTarget"/> and
    /// <see cref="TextureUsage.DepthStencilTarget"/>, so it has no default view. The message names the texture, its debug
    /// name and its usage. Thrown on a lost device too.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>Owner thread. Allocates nothing, except the exception.</remarks>
    public TextureViewHandle GetDefaultView(TextureHandle texture)
    {
        ThrowIfUnusable(nameof(GraphicsDevice) + "." + nameof(GetDefaultView));
        _handles.ThrowIfNotLive(BackendObjectKind.Texture, texture.Value, nameof(texture));
        ThrowIfViewless(texture.Value, nameof(GetDefaultView));
        return new TextureViewHandle(_handles.GetLink(BackendObjectKind.Texture, texture.Value));
    }

    /// <summary>Creates a view of part of a texture.</summary>
    /// <param name="description">The texture, the view's dimension, its mip and layer range, and its debug name.</param>
    /// <returns>
    /// The view's handle; the device owns the view until <see cref="Destroy(TextureViewHandle)"/>, the destruction of its
    /// texture, or <see cref="Dispose"/>. A backend failure is returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or
    /// <see cref="ErrorKind.Unavailable"/> after device loss.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The description's texture is the null handle, or a <see cref="TextureViewDimension.Texture2D"/> view has more than one
    /// layer.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// The description's texture isn't a live texture of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live texture
    /// here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The view's range lies outside its texture, or a value is outside its enum.</exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend view is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The texture is a swapchain image, whose only view is its own (<see cref="GetDefaultView"/>); nothing is created. Or
    /// the texture is copy-only (as for <see cref="GetDefaultView"/>, on a lost device too), so no view can be made of it;
    /// nothing is created. Or every texture view handle slot is live or retired (the kind's handle allocator is
    /// exhausted); the new backend view is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The texture is checked first (live, not a swapchain image, not copy-only), then the range, all before the backend
    /// sees the description. A non-empty debug name names the backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<TextureViewHandle> CreateTextureView(in TextureViewDescription description)
    {
        ThrowIfUnusable(nameof(GraphicsDevice) + "." + nameof(CreateTextureView));
        Handle texture = description.Texture.Value;
        _handles.ThrowIfNotLive(BackendObjectKind.Texture, texture, nameof(description));
        ThrowIfSwapchainImage(BackendObjectKind.Texture, texture, nameof(CreateTextureView));
        ThrowIfViewless(texture, nameof(CreateTextureView));
        ResourceValidator.Validate(description, _handles.GetTexture(texture));
        if (TryRefuse(FaultSeam.Operation.CreateTextureView, CreateTextureViewApi, out EngineError refused))
        {
            return refused;
        }

        _planner.Uses.ReserveView();
        Result<ulong> created = _backend.CreateTextureView(description);
        if (!created.TryGetValue(out ulong id))
        {
            return CreationFailed(CreateTextureViewApi, created.Error);
        }

        Handle view = Register(BackendObjectKind.TextureView, id, description.DebugName, texture);
        ulong textureId = _handles.GetId(BackendObjectKind.Texture, texture, nameof(description));
        _planner.Uses.AddView(id, textureId, new SubresourceRange(description.BaseMipLevel, description.MipLevelCount, description.BaseArrayLayer, description.ArrayLayerCount));
        return new TextureViewHandle(view);
    }

    /// <summary>Creates a sampler.</summary>
    /// <param name="description">The sampler's filters, address modes, border color, anisotropy, comparison and debug name.</param>
    /// <returns>
    /// The sampler's handle; the device owns the sampler until <see cref="Destroy(SamplerHandle)"/> or <see cref="Dispose"/>.
    /// A backend failure is returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/>
    /// after device loss.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A value is outside its enum, <see cref="SamplerDescription.MaxAnisotropy"/> isn't positive, or it exceeds
    /// <see cref="GraphicsLimits.MaxSamplerAnisotropy"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="SamplerDescription.MaxAnisotropy"/> is above 1 without <see cref="GraphicsFeatures.SamplerAnisotropy"/>
    /// in <see cref="Capabilities"/>, or every sampler handle slot is live or retired (the kind's handle allocator is
    /// exhausted), in which case the new backend sampler is destroyed.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend sampler is destroyed.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The description is checked against <see cref="Capabilities"/> before the backend sees it. A non-empty debug name
    /// names the backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<SamplerHandle> CreateSampler(in SamplerDescription description)
    {
        ThrowIfUnusable(nameof(GraphicsDevice) + "." + nameof(CreateSampler));
        ResourceValidator.Validate(description, Capabilities.Limits, Capabilities.Features);
        if (TryRefuse(FaultSeam.Operation.CreateSampler, CreateSamplerApi, out EngineError refused))
        {
            return refused;
        }

        Result<ulong> created = _backend.CreateSampler(description);
        return created.TryGetValue(out ulong id)
            ? new SamplerHandle(Register(BackendObjectKind.Sampler, id, description.DebugName, link: default))
            : CreationFailed(CreateSamplerApi, created.Error);
    }

    /// <summary>Destroys a buffer: its handle and every copy become stale at once.</summary>
    /// <param name="buffer">A live buffer of this device.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="buffer"/> is the null handle, or a transient allocation's buffer
    /// (<see cref="TransientAllocation.Buffer"/>), which the device owns; nothing changed.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="buffer"/> isn't a live buffer of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live buffer
    /// here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow; nothing was destroyed and the handle stays live.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The backend buffer is destroyed once the frame that may still use it has completed: the open frame, else the last
    /// submitted one. Before the first frame begins, it is destroyed at once. Owner thread. Allocates no managed memory,
    /// except the exception and, while a frame is open or writes are pending, the growth of the frame planner's list of
    /// destroyed objects past the most a frame has had.
    /// </remarks>
    public void Destroy(BufferHandle buffer)
    {
        ThrowIfUnusable(DestroyApi);
        _handles.ThrowIfNotLive(BackendObjectKind.Buffer, buffer.Value, nameof(buffer));
        if (_handles.IsAlias(buffer.Value))
        {
            throw new ArgumentException(
                "Destroy: the buffer is a transient allocation's, which the device owns; it goes stale when its frame is submitted.", nameof(buffer));
        }

        DestroyObject(BackendObjectKind.Buffer, buffer.Value, nameof(buffer));
    }

    /// <summary>Destroys a texture and every view of it: their handles and every copy become stale at once.</summary>
    /// <param name="texture">A live texture of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="texture"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="texture"/> isn't a live texture of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live texture
    /// here; one that matches can't be told apart from it, so that texture and its views are destroyed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="texture"/> is a swapchain image, which its swapchain owns; nothing is destroyed.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow. The views removed before it stay queued and stale;
    /// the texture and its other views stay live, so destroying the texture again finishes the job.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The default view and every view <see cref="CreateTextureView"/> made of the texture are destroyed first (a copy-only
    /// texture has none), then the texture. The backend objects are destroyed once the frame that may still use them has completed: the open frame,
    /// else the last submitted one. Before the first frame begins, they are destroyed at once. Owner thread. Allocates no
    /// managed memory, except the exception and, while a frame is open or writes are pending, the growth of the frame planner's list of
    /// destroyed objects past the most a frame has had.
    /// </remarks>
    public void Destroy(TextureHandle texture)
    {
        ThrowIfUnusable(DestroyApi);
        _handles.ThrowIfNotLive(BackendObjectKind.Texture, texture.Value, nameof(texture));
        ThrowIfSwapchainImage(BackendObjectKind.Texture, texture.Value, DestroyApi);
        int cursor = 0;
        DeletionQueue? queue = ReserveDeletion();
        while (_handles.TryRemoveViewOf(texture.Value, ref cursor, out ulong viewId))
        {
            Release(queue, BackendObjectKind.TextureView, viewId);
            queue = ReserveDeletion();
        }

        Release(queue, BackendObjectKind.Texture, _handles.Remove(BackendObjectKind.Texture, texture.Value, nameof(texture)));
    }

    /// <summary>Destroys a texture view made by <see cref="CreateTextureView"/>: its handle and every copy become stale at once.</summary>
    /// <param name="view">A live texture view of this device, not a default view.</param>
    /// <exception cref="ArgumentException"><paramref name="view"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="view"/> isn't a live texture view of this device: it was destroyed already (also by destroying its
    /// texture), or was never issued here. A handle from another device is detected only when its index or generation
    /// doesn't match a live texture view here; one that matches can't be told apart from it (and if that view is a
    /// default view, the call throws <see cref="InvalidOperationException"/> instead).
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="view"/> is a texture's default view (<see cref="GetDefaultView"/>), which lives as long as its
    /// texture, or a swapchain image's view, which its swapchain owns; nothing is destroyed. The message names the view
    /// and its debug name (the texture's).
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow; nothing was destroyed and the handle stays live.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The backend view is destroyed once the frame that may still use it has completed: the open frame, else the last
    /// submitted one. Before the first frame begins, it is destroyed at once. Owner thread. Allocates no managed memory,
    /// except the exception and, while a frame is open or writes are pending, the growth of the frame planner's list of
    /// destroyed objects past the most a frame has had.
    /// </remarks>
    public void Destroy(TextureViewHandle view)
    {
        ThrowIfUnusable(DestroyApi);
        Handle handle = view.Value;
        _handles.ThrowIfNotLive(BackendObjectKind.TextureView, handle, nameof(view));
        ThrowIfSwapchainImage(BackendObjectKind.TextureView, handle, DestroyApi);
        if (_handles.GetLink(BackendObjectKind.Texture, _handles.GetLink(BackendObjectKind.TextureView, handle)) == handle)
        {
            throw new InvalidOperationException(
                $"Destroy: {view} '{_handles.GetDebugName(BackendObjectKind.TextureView, handle)}' is its texture's default view, which is destroyed with the texture.");
        }

        DeletionQueue? queue = ReserveDeletion();
        Release(queue, BackendObjectKind.TextureView, _handles.Remove(BackendObjectKind.TextureView, handle, nameof(view)));
    }

    /// <summary>Destroys a sampler: its handle and every copy become stale at once.</summary>
    /// <param name="sampler">A live sampler of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="sampler"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="sampler"/> isn't a live sampler of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live sampler
    /// here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow; nothing was destroyed and the handle stays live.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The backend sampler is destroyed once the frame that may still use it has completed: the open frame, else the last
    /// submitted one. Before the first frame begins, it is destroyed at once. Owner thread. Allocates no managed memory,
    /// except the exception.
    /// </remarks>
    public void Destroy(SamplerHandle sampler) => DestroyObject(BackendObjectKind.Sampler, sampler.Value, nameof(sampler));

    /// <summary>Destroys a shader module: its handle and every copy become stale at once.</summary>
    /// <param name="shaderModule">A live shader module of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="shaderModule"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="shaderModule"/> isn't a live shader module of this device: it was destroyed already, or was
    /// never issued here. A handle from another device is detected only when its index or generation doesn't match a
    /// live shader module here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>Owner thread. Allocates nothing, except the exception.</remarks>
    public void Destroy(ShaderModuleHandle shaderModule) =>
        DestroyObject(BackendObjectKind.ShaderModule, shaderModule.Value, nameof(shaderModule));

    /// <summary>Destroys a bind group layout: its handle and every copy become stale at once.</summary>
    /// <param name="layout">A live bind group layout of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="layout"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="layout"/> isn't a live bind group layout of this device: it was destroyed already, or was never
    /// issued here. A handle from another device is detected only when its index or generation doesn't match a live
    /// bind group layout here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Pipeline layouts and persistent bind groups made from the layout stay usable: while any of them is alive, the
    /// backend object is kept, and it goes with the last of them (frame groups don't count: their frame holds it
    /// anyway). Otherwise it is destroyed once the frame that may still use it has completed: the open frame, else the
    /// last submitted one; before the first frame begins, at once. Owner thread. Allocates nothing, except the
    /// exception.
    /// </remarks>
    public void Destroy(BindGroupLayoutHandle layout) => DestroyLayout(BackendObjectKind.BindGroupLayout, layout.Value, nameof(layout));

    /// <summary>Destroys a pipeline layout: its handle and every copy become stale at once.</summary>
    /// <param name="layout">A live pipeline layout of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="layout"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="layout"/> isn't a live pipeline layout of this device: it was destroyed already, or was never
    /// issued here. A handle from another device is detected only when its index or generation doesn't match a live
    /// pipeline layout here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow. If the pipeline layout itself didn't fit,
    /// nothing was destroyed and the handle stays live. If it did, it is destroyed, but the layouts it was made from
    /// (and those of a pipeline layout it freed) whose references it hadn't dropped yet stay kept until
    /// <see cref="Dispose"/>, which destroys them: a destroyed one stays alive, and a live one is kept when it is
    /// destroyed later, even with no dependents left.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Pipelines made from the layout stay usable: while any of them is alive, the backend object is kept, and it goes
    /// with the last of them. Otherwise it is destroyed once the frame that may still use it has completed: the open
    /// frame, else the last submitted one; before the first frame begins, at once. Destroying the last object made from
    /// a destroyed layout destroys that layout's backend object with it, after it (docs/design/graphics.md section 1).
    /// Owner thread. Allocates nothing, except the exception.
    /// </remarks>
    public void Destroy(PipelineLayoutHandle layout) => DestroyLayout(BackendObjectKind.PipelineLayout, layout.Value, nameof(layout));

    /// <summary>Destroys a persistent bind group: its handle and every copy become stale at once.</summary>
    /// <param name="bindGroup">A live persistent bind group of this device.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="bindGroup"/> is the null handle, or a frame group, which is released with its frame (it goes stale
    /// when the frame is submitted); nothing changed.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="bindGroup"/> isn't a live bind group of this device: it was destroyed already, or was never
    /// issued here, or is a frame group of a submitted frame. A handle from another device is detected only when its index
    /// or generation doesn't match a live bind group here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow. If the bind group itself didn't fit, nothing
    /// was destroyed and the handle stays live. If it did, it is destroyed, but the layouts it was made from (and those
    /// of a pipeline layout it freed) whose references it hadn't dropped yet stay kept until <see cref="Dispose"/>,
    /// which destroys them: a destroyed one stays alive, and a live one is kept when it is destroyed later, even with
    /// no dependents left.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Destroying the last object made from a destroyed layout destroys that layout's backend object with it, after it
    /// (docs/design/graphics.md section 1). Owner thread. Allocates nothing, except the exception and, while a frame is
    /// open or writes are pending, the growth of the frame planner's list of destroyed objects past the most a frame
    /// has had.
    /// </remarks>
    public void Destroy(BindGroupHandle bindGroup)
    {
        ThrowIfUnusable(DestroyApi);
        _handles.ThrowIfNotLive(BackendObjectKind.BindGroup, bindGroup.Value, nameof(bindGroup));
        if (_handles.IsOwned(BackendObjectKind.BindGroup, bindGroup.Value))
        {
            throw new ArgumentException(
                "Destroy: the bind group is a frame group, which is released with its frame; it goes stale when its frame is submitted.", nameof(bindGroup));
        }

        DestroyDependent(BackendObjectKind.BindGroup, bindGroup.Value, nameof(bindGroup));
    }

    /// <summary>Destroys a graphics pipeline: its handle and every copy become stale at once.</summary>
    /// <param name="pipeline">A live graphics pipeline of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="pipeline"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="pipeline"/> isn't a live graphics pipeline of this device: it was destroyed already, or was
    /// never issued here. A handle from another device is detected only when its index or generation doesn't match a
    /// live graphics pipeline here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow. If the pipeline itself didn't fit, nothing was
    /// destroyed and the handle stays live. If it did, it is destroyed, but the layouts it was made from (and those of
    /// a pipeline layout it freed) whose references it hadn't dropped yet stay kept until <see cref="Dispose"/>, which
    /// destroys them: a destroyed one stays alive, and a live one is kept when it is destroyed later, even with no
    /// dependents left.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Destroying the last object made from a destroyed layout destroys that layout's backend object with it, after it
    /// (docs/design/graphics.md section 1). Owner thread. Allocates nothing, except the exception.
    /// </remarks>
    public void Destroy(GraphicsPipelineHandle pipeline) =>
        DestroyDependent(BackendObjectKind.GraphicsPipeline, pipeline.Value, nameof(pipeline));

    /// <summary>Destroys a compute pipeline: its handle and every copy become stale at once.</summary>
    /// <param name="pipeline">A live compute pipeline of this device.</param>
    /// <exception cref="ArgumentException"><paramref name="pipeline"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="pipeline"/> isn't a live compute pipeline of this device: it was destroyed already, or was never
    /// issued here. A handle from another device is detected only when its index or generation doesn't match a live
    /// compute pipeline here; one that matches can't be told apart from it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The open or last submitted frame's deletion queue couldn't grow. If the pipeline itself didn't fit, nothing was
    /// destroyed and the handle stays live. If it did, it is destroyed, but the layouts it was made from (and those of
    /// a pipeline layout it freed) whose references it hadn't dropped yet stay kept until <see cref="Dispose"/>, which
    /// destroys them: a destroyed one stays alive, and a live one is kept when it is destroyed later, even with no
    /// dependents left.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Destroying the last object made from a destroyed layout destroys that layout's backend object with it, after it
    /// (docs/design/graphics.md section 1). Owner thread. Allocates nothing, except the exception.
    /// </remarks>
    public void Destroy(ComputePipelineHandle pipeline) =>
        DestroyDependent(BackendObjectKind.ComputePipeline, pipeline.Value, nameof(pipeline));

    // Records a new backend object under a new handle and names it; if recording fails, the backend object is destroyed
    // so nothing leaks, and the exception propagates.
    private Handle Register(BackendObjectKind kind, ulong id, string? debugName, Handle link)
    {
        Handle handle;
        try
        {
            handle = _handles.Add(kind, id, debugName, link);
        }
        catch
        {
            _backend.Destroy(kind, id);
            throw;
        }

        if (!string.IsNullOrEmpty(debugName))
        {
            _backend.SetDebugName(kind, id, Encoding.UTF8.GetBytes(debugName));
        }

        return handle;
    }

    // The format support each usage needs, plus multisampling for more than one sample.
    private static FormatSupport RequiredSupport(in TextureDescription description)
    {
        TextureUsage usage = description.Usage;
        FormatSupport needed = FormatSupport.None;
        needed |= (usage & TextureUsage.Sampled) != 0 ? FormatSupport.Sampled : FormatSupport.None;
        needed |= (usage & TextureUsage.Storage) != 0 ? FormatSupport.Storage : FormatSupport.None;
        needed |= (usage & TextureUsage.ColorTarget) != 0 ? FormatSupport.ColorTarget : FormatSupport.None;
        needed |= (usage & TextureUsage.DepthStencilTarget) != 0 ? FormatSupport.DepthStencilTarget : FormatSupport.None;
        needed |= (usage & TextureUsage.CopySource) != 0 ? FormatSupport.CopySource : FormatSupport.None;
        needed |= (usage & TextureUsage.CopyDestination) != 0 ? FormatSupport.CopyDestination : FormatSupport.None;
        needed |= description.SampleCount > 1 ? FormatSupport.Multisample : FormatSupport.None;
        return needed;
    }

    // Swapchain images (a texture and its view) belong to their swapchain: the caller never destroys them or adds views.
    private void ThrowIfSwapchainImage(BackendObjectKind kind, Handle handle, string api)
    {
        if (_handles.IsOwned(kind, handle))
        {
            throw new InvalidOperationException(
                $"{api}: {kind} '{_handles.GetDebugName(kind, handle)}' is a swapchain image, which its swapchain owns and destroys.");
        }
    }

    private void ThrowIfViewless(Handle texture, string api)
    {
        TextureUsage usage = _handles.GetTexture(texture).Usage;
        if ((usage & ViewUsages) == 0)
        {
            throw new InvalidOperationException(
                $"{api}: {new TextureHandle(texture)} '{_handles.GetDebugName(BackendObjectKind.Texture, texture)}' has usage {usage}, so it has no views: a texture has views only with Sampled, Storage, ColorTarget or DepthStencilTarget usage.");
        }
    }

    private void DestroyObject(BackendObjectKind kind, Handle handle, string parameterName)
    {
        ThrowIfUnusable(DestroyApi);
        _handles.ThrowIfNotLive(kind, handle, parameterName);
        DeletionQueue? queue = ReserveDeletion();
        Release(queue, kind, _handles.Remove(kind, handle, parameterName));
    }

    // A layout's handle goes stale at once; its backend object stays while dependents made from it live (they release it),
    // else it is destroyed as any object, a pipeline layout then releasing its bind group layouts.
    private void DestroyLayout(BackendObjectKind kind, Handle handle, string parameterName)
    {
        ThrowIfUnusable(DestroyApi);
        _handles.ThrowIfNotLive(kind, handle, parameterName);
        if (_layoutReferences.TryKeep(kind, _handles.GetId(kind, handle, parameterName)))
        {
            _ = _handles.Remove(kind, handle, parameterName);
            return;
        }

        DestroyDependent(kind, handle, parameterName);
    }

    // Destroys a pipeline layout, pipeline or persistent bind group, then releases the layouts it was made from.
    private void DestroyDependent(BackendObjectKind kind, Handle handle, string parameterName)
    {
        ThrowIfUnusable(DestroyApi);
        ulong id = _handles.GetId(kind, handle, parameterName);
        DestroyObject(kind, handle, parameterName);
        ReleaseLayouts(kind, id);
    }

    // Drops a destroyed dependent's references. A kept layout whose last dependent it was is queued right after it, in
    // the same deletion queue, and a pipeline layout freed so releases its own bind group layouts. If a queue can't grow,
    // the layouts not freed yet stay kept until Dispose destroys them (DestroyKeptLayouts).
    private void ReleaseLayouts(BackendObjectKind kind, ulong id)
    {
        if (!_layoutReferences.TryTakeParents(kind, id, out ulong[] layouts))
        {
            return;
        }

        BackendObjectKind layoutKind = LayoutReferences.ParentKind(kind);
        foreach (ulong layout in layouts)
        {
            if (!_layoutReferences.IsLastReference(layoutKind, layout))
            {
                _layoutReferences.Release(layoutKind, layout);
                continue;
            }

            DeletionQueue? queue = ReserveDeletion();
            _layoutReferences.Release(layoutKind, layout);
            Release(queue, layoutKind, layout);
            ReleaseLayouts(layoutKind, layout);
        }
    }

    // Dispose's last destruction: the layouts still kept, for dependents it destroyed as leaks or that a full deletion
    // queue left kept, pipeline layouts first.
    private void DestroyKeptLayouts()
    {
        foreach ((BackendObjectKind kind, ulong id) in _layoutReferences.TakeKept())
        {
            _backend.Destroy(kind, id);
        }
    }

    // Recovery's teardown: the old backend device's ids mean nothing to the new one, which may issue them again.
    private void ForgetKeptLayouts() => _layoutReferences.Clear();

    // Hands a destroyed object to its deletion queue, whose room ReserveDeletion made before the handle was freed, or
    // straight to the backend when no frame was ever submitted or opened: then nothing can still use it.
    private void Release(DeletionQueue? queue, BackendObjectKind kind, ulong id)
    {
        if (queue is null)
        {
            _backend.Destroy(kind, id);
        }
        else
        {
            queue.Add(kind, id);
        }

        ForgetObject(kind, id);
    }

    // Drops a destroyed object's planner entry: after the next plan while the open frame or the next frame's pending
    // copies may still use it, else at once, so no entry outlives its object (backend ids aren't reused, so a kept entry
    // would only leak).
    private void ForgetObject(BackendObjectKind kind, ulong id) =>
        _planner.Forget(kind, id, afterNextPlan: _frameOpen || !CurrentUploads.Written.IsEmpty);
}
