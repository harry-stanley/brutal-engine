using System;
using System.Text.Unicode;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Creates and destroys a device's pipeline layouts (docs/design/graphics-vulkan.md section 9, "Layouts") and keeps them
/// in the pipeline layout kind's <see cref="ObjectTable{TEntry}"/>, as <c>IBackendDevice.CreatePipelineLayout</c> and
/// <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> takes the bind group layouts as the ids the caller resolved the description's handles to (through
/// the front end's <c>BackendObjectTable</c>), in group order, and looks each id up in the device's set layout table: set
/// <c>n</c> is the description's group <c>n</c>. The push-constant range becomes one <c>VkPushConstantRange</c> at offset 0 with its
/// stages through <see cref="BindingTypeMapping.MapStages"/>, or none when its size is 0. It calls
/// <c>vkCreatePipelineLayout</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:111</c>) through the device's gate:
/// an injected fault replaces the call, so nothing is created behind it. Out of host or device memory is
/// <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/> (and marked on the gate),
/// anything else <see cref="ErrorKind.Native"/>, each with the code. A failure leaves nothing to destroy.
/// </para>
/// <para>
/// The pipeline layout doesn't keep the set layouts alive: the caller keeps them while it creates pipelines from it, as
/// the front end's description requires. A description's
/// debug name is applied once, at creation, to the layout (<see cref="DebugNames"/>, best effort and only with
/// <c>VK_EXT_debug_utils</c>): as UTF-8 of at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at a character
/// boundary. A null or empty name names nothing. The table keeps the name for the leak report.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> may allocate (the table grows, more than
/// <see cref="StackSets"/> groups are gathered in an array).
/// </para>
/// </remarks>
internal sealed class PipelineLayoutFactory
{
    /// <summary>The most groups whose set layouts are gathered on the stack.</summary>
    internal const int StackSets = 32;

    private readonly INative _native;
    private readonly DebugNames.Naming _naming;
    private readonly VulkanCallGate _gate;
    private readonly ObjectTable<SetLayoutFactory.Entry> _setLayouts;

    /// <summary>Creates the factory of a live device.</summary>
    /// <param name="core">The device; it outlives the factory.</param>
    /// <param name="setLayouts">The device's set layout table (<see cref="SetLayoutFactory.Table"/>).</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public PipelineLayoutFactory(VulkanDeviceCore core, ObjectTable<SetLayoutFactory.Entry> setLayouts, VulkanCallGate gate)
        : this(new NativePipelineLayouts(Live(core).Device), core.Naming, gate, setLayouts, new ObjectTable<Entry>())
    {
    }

    /// <summary>Creates a factory over a given native seam and tables, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="setLayouts">The device's set layout table.</param>
    /// <param name="table">The table pipeline layouts are kept in.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal PipelineLayoutFactory(INative native, DebugNames.Naming naming, VulkanCallGate gate, ObjectTable<SetLayoutFactory.Entry> setLayouts, ObjectTable<Entry> table)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _setLayouts = setLayouts ?? throw new ArgumentNullException(nameof(setLayouts));
        Table = table ?? throw new ArgumentNullException(nameof(table));
    }

    /// <summary>Gets the live pipeline layouts, by id.</summary>
    public ObjectTable<Entry> Table { get; }

    /// <summary>Creates a pipeline layout and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">
    /// The description, already validated by the front end; it may have no groups. Its push constants and debug name are
    /// used; its groups come as <paramref name="setLayouts"/>.
    /// </param>
    /// <param name="setLayouts">The backend ids of the description's bind group layouts, in group order.</param>
    /// <returns>The layout's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The push-constant size is negative, or its stages have an undefined bit; checked before any native call.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="setLayouts"/> doesn't have one id per group, or an id isn't a live set layout of this device;
    /// checked before any native call.
    /// </exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new layout is destroyed again.</exception>
    public unsafe Result<ulong> Create(in PipelineLayoutDescription description, ReadOnlySpan<ulong> setLayouts)
    {
        if (setLayouts.Length != description.BindGroupLayouts.Length)
        {
            throw new ArgumentException("There must be one set layout id per bind group layout of the description.", nameof(setLayouts));
        }

        PushConstantRange push = description.PushConstants;
        ArgumentOutOfRangeException.ThrowIfNegative(push.Size, nameof(description) + ".PushConstants.Size");
        VkPushConstantRange range = new() { StageFlags = BindingTypeMapping.MapStages(push.Stages), Size = new ByteSize32((uint)push.Size) };
        Span<VkDescriptorSetLayout> sets = setLayouts.Length <= StackSets
            ? stackalloc VkDescriptorSetLayout[StackSets]
            : new VkDescriptorSetLayout[setLayouts.Length];
        for (int i = 0; i < setLayouts.Length; i++)
        {
            if (!_setLayouts.TryGet(setLayouts[i], out SetLayoutFactory.Entry set))
            {
                throw new ArgumentException($"setLayouts[{i}] isn't a live set layout of this device.", nameof(setLayouts));
            }

            sets[i] = set.Layout;
        }

        VkPipelineLayout layout = default;

        // Sound: the set layouts are a stack local or an array fixed here, and the range and create info locals of this
        // frame, all valid for the whole call; the driver copies the description.
        fixed (VkDescriptorSetLayout* first = sets)
        {
            VkPipelineLayoutCreateInfo info = new()
            {
                SetLayoutCount = setLayouts.Length,
                SetLayouts = first,
                PushConstantRangeCount = push.Size > 0 ? 1 : 0,
                PushConstantRanges = push.Size > 0 ? &range : null,
            };
            VkResult result = _gate.TryTakeFault(VulkanCall.CreatePipelineLayout, out VkResult injected) ? injected : _native.CreatePipelineLayout(&info, &layout);
            if (_gate.Check(result, VulkanCall.CreatePipelineLayout).TryGetError(out EngineError error))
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
            _native.DestroyPipelineLayout(layout);
            throw;
        }

        Name(layout, description.DebugName);
        return id;
    }

    /// <summary>Destroys a pipeline layout (<c>vkDestroyPipelineLayout</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The layout's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id)
    {
        if (!Table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        _native.DestroyPipelineLayout(entry.Layout);
        return true;
    }

    private static VulkanDeviceCore Live(VulkanDeviceCore core) => core ?? throw new ArgumentNullException(nameof(core));

    private unsafe void Name(VkPipelineLayout layout, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(_native, _naming, VkObjectType.PipelineLayout, (ulong)layout.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live pipeline layout and its debug name.</summary>
    /// <param name="Layout">The layout.</param>
    /// <param name="Name">The description's debug name, for the leak report.</param>
    internal readonly record struct Entry(VkPipelineLayout Layout, string? Name);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreatePipelineLayout</c>.</summary>
        /// <param name="info">The layout's description, set layouts and range included; valid during the call only.</param>
        /// <param name="layout">Receives the layout.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreatePipelineLayout(VkPipelineLayoutCreateInfo* info, VkPipelineLayout* layout);

        /// <summary>Calls <c>vkDestroyPipelineLayout</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:112</c>).</summary>
        /// <param name="layout">The layout.</param>
        public void DestroyPipelineLayout(VkPipelineLayout layout);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    internal sealed unsafe class NativePipelineLayouts(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreatePipelineLayout(VkPipelineLayoutCreateInfo* info, VkPipelineLayout* layout) =>
            device.PInvoke.vkCreatePipelineLayout.Invoke(device.Handle, info, null, layout);

        /// <inheritdoc/>
        public void DestroyPipelineLayout(VkPipelineLayout layout) => device.PInvoke.vkDestroyPipelineLayout.Invoke(device.Handle, layout, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
