using System;
using System.Text.Unicode;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Resources;

/// <summary>
/// Creates and destroys a device's texture views (docs/design/graphics-vulkan.md section 17, G7) and keeps them in the
/// view kind's <see cref="ObjectTable{TEntry}"/>, as <c>IBackendDevice.CreateTextureView</c> and <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> describes a view of the texture's image in the texture's own format (<see cref="FormatTable"/>),
/// with the identity swizzle: <see cref="TextureViewDimension.Texture2D"/> is <c>VK_IMAGE_VIEW_TYPE_2D</c> and
/// <see cref="TextureViewDimension.Texture2DArray"/> <c>VK_IMAGE_VIEW_TYPE_2D_ARRAY</c>; the aspect is <c>DEPTH</c> for
/// the depth formats and <c>COLOR</c> for the others. The mip and layer range is recorded as given: the backend requires
/// it inside the texture, and a <see cref="TextureViewDimension.Texture2D"/> view of one layer, as the front end checks.
/// </para>
/// <para>
/// <c>vkCreateImageView</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:73</c>) goes through the device's gate:
/// out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/>
/// (and marked on the gate), anything else <see cref="ErrorKind.Native"/>, each with the code. An injected fault replaces
/// the call, so nothing is created behind it. A failure leaves nothing to destroy.
/// </para>
/// <para>
/// A description's debug name is applied once, at creation, to the view (<see cref="DebugNames"/>, best effort and only
/// with <c>VK_EXT_debug_utils</c>), as UTF-8 of at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at a
/// character boundary. A null or empty name names nothing.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> may allocate (the table grows). Destroying a
/// texture's views with it is the caller's part: the factory keeps no link from a texture to its views.
/// </para>
/// </remarks>
internal sealed class ViewFactory
{
    private readonly INative _native;
    private readonly DebugNames.Naming _naming;
    private readonly VulkanCallGate _gate;

    /// <summary>Creates the factory of a live device.</summary>
    /// <param name="core">The device; it outlives the factory.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public ViewFactory(VulkanDeviceCore core, VulkanCallGate gate)
        : this(new NativeViews(Live(core).Device), core.Naming, gate, new ObjectTable<Entry>())
    {
    }

    /// <summary>Creates a factory over a given native seam and table, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="table">The table views are kept in.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal ViewFactory(INative native, DebugNames.Naming naming, VulkanCallGate gate, ObjectTable<Entry> table)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        Table = table ?? throw new ArgumentNullException(nameof(table));
    }

    /// <summary>Gets the live views, by id.</summary>
    public ObjectTable<Entry> Table { get; }

    /// <summary>Creates a view of a texture and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end against <paramref name="texture"/>.</param>
    /// <param name="texture">The viewed texture's entry, from the texture factory's table.</param>
    /// <param name="textureId">
    /// The viewed texture's id in the texture factory's table, kept in the entry (<see cref="Entry.Texture"/>) for the
    /// recorder. 0 only for a view no render pass records, which some factory tests create.
    /// </param>
    /// <returns>The view's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The dimension isn't a <see cref="TextureViewDimension"/> member, or the texture's format isn't one of the 16
    /// formats; checked before any native call.
    /// </exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new view is destroyed again.</exception>
    public unsafe Result<ulong> Create(in TextureViewDescription description, in TextureFactory.Entry texture, ulong textureId = 0)
    {
        VkImageViewCreateInfo info = Describe(description, texture);
        VkImageView view = default;

        // Sound: both pointers are to locals of this frame, valid for the whole call, which copies the description.
        VkResult result = _gate.TryTakeFault(VulkanCall.CreateImageView, out VkResult injected)
            ? injected
            : _native.CreateImageView(&info, &view);
        if (_gate.Check(result, VulkanCall.CreateImageView).TryGetError(out EngineError error))
        {
            return error;
        }

        ulong id;
        try
        {
            id = Table.Add(new Entry(view, description, textureId));
        }
        catch
        {
            _native.DestroyImageView(view);
            throw;
        }

        Name(view, description.DebugName);
        return id;
    }

    /// <summary>Destroys a view (<c>vkDestroyImageView</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The view's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id)
    {
        if (!Table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        _native.DestroyImageView(entry.View);
        return true;
    }

    /// <summary>Describes a view of a texture, as the remarks give it.</summary>
    /// <param name="description">The view's description.</param>
    /// <param name="texture">The viewed texture.</param>
    /// <returns>The create info.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The dimension or the texture's format is undefined.</exception>
    internal static VkImageViewCreateInfo Describe(in TextureViewDescription description, in TextureFactory.Entry texture)
    {
        VkImageViewType type = description.Dimension switch
        {
            TextureViewDimension.Texture2D => VkImageViewType._2D,
            TextureViewDimension.Texture2DArray => VkImageViewType._2DArray,
            _ => throw new ArgumentOutOfRangeException(nameof(description) + "." + nameof(TextureViewDescription.Dimension), description.Dimension, "Not a TextureViewDimension member."),
        };
        TextureFormat format = texture.Description.Format;
        VkFormat vkFormat = FormatTable.ToVk(format);
        bool depth = format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float;
        return new VkImageViewCreateInfo
        {
            Image = texture.Image,
            ViewType = type,
            Format = vkFormat,
            SubresourceRange = new VkImageSubresourceRange
            {
                AspectMask = depth ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit,
                BaseMipLevel = description.BaseMipLevel,
                LevelCount = description.MipLevelCount,
                BaseArrayLayer = description.BaseArrayLayer,
                LayerCount = description.ArrayLayerCount,
            },
        };
    }

    private static VulkanDeviceCore Live(VulkanDeviceCore core) => core ?? throw new ArgumentNullException(nameof(core));

    private unsafe void Name(VkImageView view, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(_native, _naming, VkObjectType.ImageView, (ulong)view.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live view: its handle, the description it was created from, debug name included, and its texture's id.</summary>
    /// <param name="View">The image view.</param>
    /// <param name="Description">Its description: texture, dimension, mip and layer range and debug name.</param>
    /// <param name="Texture">
    /// The backend id of the viewed texture's entry, resolved once when the view is created. The recorder reads it rather
    /// than the description's texture handle, which the front end may free while the view lives (the transient pool gives
    /// its textures new handles every frame), and a swapchain image's view has no texture handle at all (the front end
    /// gives swapchain images their handles after the backend registered them). 0 only in entries made without one, which
    /// no render pass records.
    /// </param>
    internal readonly record struct Entry(VkImageView View, TextureViewDescription Description, ulong Texture = 0);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreateImageView</c>.</summary>
        /// <param name="info">The view's description; valid during the call only.</param>
        /// <param name="view">Receives the view.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateImageView(VkImageViewCreateInfo* info, VkImageView* view);

        /// <summary>Calls <c>vkDestroyImageView</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:74</c>).</summary>
        /// <param name="view">The view.</param>
        public void DestroyImageView(VkImageView view);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    internal sealed unsafe class NativeViews(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreateImageView(VkImageViewCreateInfo* info, VkImageView* view) =>
            device.PInvoke.vkCreateImageView.Invoke(device.Handle, info, null, view);

        /// <inheritdoc/>
        public void DestroyImageView(VkImageView view) => device.PInvoke.vkDestroyImageView.Invoke(device.Handle, view, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
