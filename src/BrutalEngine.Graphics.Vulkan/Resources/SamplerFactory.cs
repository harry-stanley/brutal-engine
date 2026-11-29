using System;
using System.Text.Unicode;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Resources;

/// <summary>
/// Creates and destroys a device's samplers (docs/design/graphics-vulkan.md section 17, G7) and keeps them in the
/// sampler kind's <see cref="ObjectTable{TEntry}"/>, as <c>IBackendDevice.CreateSampler</c> and <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> describes the sampler with <see cref="SamplerMapping.Describe"/>, the device's enabled features
/// and limits deciding the anisotropy. A description with a <see cref="SamplerDescription.Compare"/> is
/// <see cref="ErrorKind.Unsupported"/> (<see cref="ComparisonRestricted"/>) when the portability subset restricts
/// <c>mutableComparisonSamplers</c> (section 3), before any native call.
/// </para>
/// <para>
/// Then <c>vkCreateSampler</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:113</c>) goes through the device's
/// gate: out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device
/// <see cref="ErrorKind.Unavailable"/> (and marked on the gate), anything else <see cref="ErrorKind.Native"/>, each with
/// the code. An injected fault replaces the call, so nothing is created behind it. A failure leaves nothing to destroy.
/// </para>
/// <para>
/// A description's debug name is applied once, at creation, to the sampler (<see cref="DebugNames"/>, best effort and
/// only with <c>VK_EXT_debug_utils</c>), as UTF-8 of at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at
/// a character boundary. A null or empty name names nothing.
/// </para>
/// <para>Not thread-safe: the device's owner thread uses it. <see cref="Create"/> may allocate (the table grows).</para>
/// </remarks>
internal sealed class SamplerFactory
{
    /// <summary>The message of a comparison sampler the portability subset forbids.</summary>
    internal const string ComparisonRestricted =
        "The device's portability subset can't create a comparison sampler (mutableComparisonSamplers)";

    private readonly INative _native;
    private readonly DebugNames.Naming _naming;
    private readonly VulkanCallGate _gate;
    private readonly PortabilityRestrictions _portability;
    private readonly GraphicsCapabilities _capabilities;

    /// <summary>Creates the factory of a live device.</summary>
    /// <param name="core">The device; it outlives the factory. Its capabilities and portability restrictions apply.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public SamplerFactory(VulkanDeviceCore core, VulkanCallGate gate)
        : this(new NativeSamplers(Live(core).Device), core.Naming, gate, core.Portability, core.Capabilities, new ObjectTable<Entry>())
    {
    }

    /// <summary>Creates a factory over a given native seam, device state and table, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="portability">The device's portability restrictions.</param>
    /// <param name="capabilities">The device's enabled features and limits.</param>
    /// <param name="table">The table samplers are kept in.</param>
    /// <exception cref="ArgumentNullException">A reference argument is <see langword="null"/>.</exception>
    internal SamplerFactory(INative native, DebugNames.Naming naming, VulkanCallGate gate, PortabilityRestrictions portability, GraphicsCapabilities capabilities, ObjectTable<Entry> table)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _portability = portability;
        _capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities));
        Table = table ?? throw new ArgumentNullException(nameof(table));
    }

    /// <summary>Gets the live samplers, by id.</summary>
    public ObjectTable<Entry> Table { get; }

    /// <summary>Creates a sampler and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end.</param>
    /// <returns>The sampler's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A value isn't a member of its enum; checked before any native call.</exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new sampler is destroyed again.</exception>
    public unsafe Result<ulong> Create(in SamplerDescription description)
    {
        VkSamplerCreateInfo info = SamplerMapping.Describe(description, _capabilities);
        if (description.Compare.HasValue && !_portability.MutableComparisonSamplers)
        {
            return new EngineError(ErrorKind.Unsupported, ComparisonRestricted);
        }

        VkSampler sampler = default;

        // Sound: both pointers are to locals of this frame, valid for the whole call, which copies the description.
        VkResult result = _gate.TryTakeFault(VulkanCall.CreateSampler, out VkResult injected)
            ? injected
            : _native.CreateSampler(&info, &sampler);
        if (_gate.Check(result, VulkanCall.CreateSampler).TryGetError(out EngineError error))
        {
            return error;
        }

        ulong id;
        try
        {
            id = Table.Add(new Entry(sampler, description));
        }
        catch
        {
            _native.DestroySampler(sampler);
            throw;
        }

        Name(sampler, description.DebugName);
        return id;
    }

    /// <summary>Destroys a sampler (<c>vkDestroySampler</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The sampler's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id)
    {
        if (!Table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        _native.DestroySampler(entry.Sampler);
        return true;
    }

    private static VulkanDeviceCore Live(VulkanDeviceCore core) => core ?? throw new ArgumentNullException(nameof(core));

    private unsafe void Name(VkSampler sampler, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(_native, _naming, VkObjectType.Sampler, (ulong)sampler.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live sampler: its handle and the description it was created from, debug name included.</summary>
    /// <param name="Sampler">The sampler.</param>
    /// <param name="Description">Its description.</param>
    internal readonly record struct Entry(VkSampler Sampler, SamplerDescription Description);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreateSampler</c>.</summary>
        /// <param name="info">The sampler's description; valid during the call only.</param>
        /// <param name="sampler">Receives the sampler.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateSampler(VkSamplerCreateInfo* info, VkSampler* sampler);

        /// <summary>Calls <c>vkDestroySampler</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:114</c>).</summary>
        /// <param name="sampler">The sampler.</param>
        public void DestroySampler(VkSampler sampler);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    internal sealed unsafe class NativeSamplers(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreateSampler(VkSamplerCreateInfo* info, VkSampler* sampler) =>
            device.PInvoke.vkCreateSampler.Invoke(device.Handle, info, null, sampler);

        /// <inheritdoc/>
        public void DestroySampler(VkSampler sampler) => device.PInvoke.vkDestroySampler.Invoke(device.Handle, sampler, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
