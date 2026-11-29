using System;
using System.Text.Unicode;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Creates and destroys a device's descriptor set layouts, one per bind group layout (docs/design/graphics-vulkan.md
/// section 8, "Layouts"), and keeps them in the bind group layout kind's <see cref="ObjectTable{TEntry}"/>, as
/// <c>IBackendDevice.CreateBindGroupLayout</c> and <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> gives each entry one binding, in the description's order: its binding number and count as given,
/// its type through <see cref="BindingTypeMapping.Map"/>, its visibility through <see cref="BindingTypeMapping.MapStages"/>,
/// and no immutable samplers. It calls <c>vkCreateDescriptorSetLayout</c>
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:115</c>) through the device's gate: an injected fault replaces the
/// call, so nothing is created behind it. Out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost
/// device <see cref="ErrorKind.Unavailable"/> (and marked on the gate), anything else <see cref="ErrorKind.Native"/>,
/// each with the code. A failure leaves nothing to destroy.
/// </para>
/// <para>
/// A description's debug name is applied once, at creation, to the layout (<see cref="DebugNames"/>, best effort and only
/// with <c>VK_EXT_debug_utils</c>): as UTF-8 of at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at a
/// character boundary. A null or empty name names nothing. The table keeps the name for the leak report.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> may allocate (the table grows, a layout of
/// more than <see cref="StackBindings"/> entries builds its bindings in an array).
/// </para>
/// </remarks>
internal sealed class SetLayoutFactory
{
    /// <summary>The most entries whose bindings are built on the stack.</summary>
    internal const int StackBindings = 32;

    private readonly INative _native;
    private readonly DebugNames.Naming _naming;
    private readonly VulkanCallGate _gate;

    /// <summary>Creates the factory of a live device.</summary>
    /// <param name="core">The device; it outlives the factory.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public SetLayoutFactory(VulkanDeviceCore core, VulkanCallGate gate)
        : this(new NativeSetLayouts(Live(core).Device), core.Naming, gate, new ObjectTable<Entry>())
    {
    }

    /// <summary>Creates a factory over a given native seam and table, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="table">The table layouts are kept in.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal SetLayoutFactory(INative native, DebugNames.Naming naming, VulkanCallGate gate, ObjectTable<Entry> table)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        Table = table ?? throw new ArgumentNullException(nameof(table));
    }

    /// <summary>Gets the live descriptor set layouts, by id.</summary>
    public ObjectTable<Entry> Table { get; }

    /// <summary>Creates a descriptor set layout and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end; it may have no entries.</param>
    /// <returns>The layout's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An entry's binding number is negative, its count below 1, its type not a <see cref="BindingType"/> member, or its
    /// visibility has an undefined bit; checked before any native call.
    /// </exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new layout is destroyed again.</exception>
    public unsafe Result<ulong> Create(in BindGroupLayoutDescription description)
    {
        ReadOnlySpan<BindGroupLayoutEntry> entries = description.Entries.Span;
        Span<VkDescriptorSetLayoutBinding> bindings = entries.Length <= StackBindings
            ? stackalloc VkDescriptorSetLayoutBinding[StackBindings]
            : new VkDescriptorSetLayoutBinding[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            BindGroupLayoutEntry entry = entries[i];
            ArgumentOutOfRangeException.ThrowIfNegative(entry.Binding, nameof(description) + ".Entries.Binding");
            ArgumentOutOfRangeException.ThrowIfLessThan(entry.Count, 1, nameof(description) + ".Entries.Count");
            bindings[i] = new VkDescriptorSetLayoutBinding
            {
                Binding = entry.Binding,
                DescriptorType = BindingTypeMapping.Map(entry.Type),
                DescriptorCount = entry.Count,
                StageFlags = BindingTypeMapping.MapStages(entry.Visibility),
            };
        }

        VkDescriptorSetLayout layout = default;

        // Sound: the bindings are a stack local or an array fixed here, and the create info a local of this frame, all
        // valid for the whole call; the driver copies the description.
        fixed (VkDescriptorSetLayoutBinding* first = bindings)
        {
            VkDescriptorSetLayoutCreateInfo info = new() { BindingCount = entries.Length, Bindings = first };
            VkResult result = _gate.TryTakeFault(VulkanCall.CreateDescriptorSetLayout, out VkResult injected) ? injected : _native.CreateSetLayout(&info, &layout);
            if (_gate.Check(result, VulkanCall.CreateDescriptorSetLayout).TryGetError(out EngineError error))
            {
                return error;
            }
        }

        ulong id;
        try
        {
            id = Table.Add(new Entry(layout, description.DebugName));
        }
        catch
        {
            _native.DestroySetLayout(layout);
            throw;
        }

        Name(layout, description.DebugName);
        return id;
    }

    /// <summary>Destroys a descriptor set layout (<c>vkDestroyDescriptorSetLayout</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The layout's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id)
    {
        if (!Table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        _native.DestroySetLayout(entry.Layout);
        return true;
    }

    private static VulkanDeviceCore Live(VulkanDeviceCore core) => core ?? throw new ArgumentNullException(nameof(core));

    private unsafe void Name(VkDescriptorSetLayout layout, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(_native, _naming, VkObjectType.DescriptorSetLayout, (ulong)layout.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live descriptor set layout and its debug name.</summary>
    /// <param name="Layout">The layout.</param>
    /// <param name="Name">The description's debug name, for the leak report.</param>
    internal readonly record struct Entry(VkDescriptorSetLayout Layout, string? Name);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreateDescriptorSetLayout</c>.</summary>
        /// <param name="info">The layout's description, bindings included; valid during the call only.</param>
        /// <param name="layout">Receives the layout.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateSetLayout(VkDescriptorSetLayoutCreateInfo* info, VkDescriptorSetLayout* layout);

        /// <summary>Calls <c>vkDestroyDescriptorSetLayout</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:116</c>).</summary>
        /// <param name="layout">The layout.</param>
        public void DestroySetLayout(VkDescriptorSetLayout layout);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    internal sealed unsafe class NativeSetLayouts(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreateSetLayout(VkDescriptorSetLayoutCreateInfo* info, VkDescriptorSetLayout* layout) =>
            device.PInvoke.vkCreateDescriptorSetLayout.Invoke(device.Handle, info, null, layout);

        /// <inheritdoc/>
        public void DestroySetLayout(VkDescriptorSetLayout layout) => device.PInvoke.vkDestroyDescriptorSetLayout.Invoke(device.Handle, layout, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
