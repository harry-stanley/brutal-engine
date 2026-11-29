using System;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Unicode;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Creates and destroys a device's shader modules (docs/design/graphics-vulkan.md section 9, "Shader modules") and keeps
/// them in the shader module kind's <see cref="ObjectTable{TEntry}"/>, as <c>IBackendDevice.CreateShaderModule</c> and
/// <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> takes the description's first <see cref="ShaderCodeFormat.SpirV"/> entry and passes its bytes to
/// <c>vkCreateShaderModule</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:103</c>) through the device's gate:
/// an injected fault replaces the call, so nothing is created behind it. Entries in any other format are skipped (a later
/// backend's), and a description with no SPIR-V entry is <see cref="ErrorKind.Unsupported"/> (<see cref="NoSpirV"/>)
/// before any native call. The front end has already checked the SPIR-V's structure; the bytes are passed as they are
/// when they start on a 4-byte boundary, and copied into a word array first when they don't, because Vulkan reads the
/// code as 32-bit words.
/// </para>
/// <para>
/// Out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/>
/// (and marked on the gate), and every other failure, the driver rejecting the code, <see cref="ErrorKind.InvalidData"/>
/// (<see cref="VkCheck.Error"/>'s override for this call), each with the code. A failure leaves nothing to destroy.
/// </para>
/// <para>
/// A description's debug name is applied once, at creation, to the module (<see cref="DebugNames"/>, best effort and only
/// with <c>VK_EXT_debug_utils</c>): as UTF-8 of at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at a
/// character boundary. A null or empty name names nothing. The table keeps the name for the leak report.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> may allocate (the table grows, misaligned code
/// is copied).
/// </para>
/// </remarks>
internal sealed class ShaderModuleFactory
{
    /// <summary>The message of a module with no SPIR-V code.</summary>
    internal const string NoSpirV = "The shader module has no SPIR-V code, the only format the Vulkan backend consumes";

    private readonly INative _native;
    private readonly DebugNames.Naming _naming;
    private readonly VulkanCallGate _gate;

    /// <summary>Creates the factory of a live device.</summary>
    /// <param name="core">The device; it outlives the factory.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public ShaderModuleFactory(VulkanDeviceCore core, VulkanCallGate gate)
        : this(new NativeModules(Live(core).Device), core.Naming, gate, new ObjectTable<Entry>())
    {
    }

    /// <summary>Creates a factory over a given native seam and table, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="table">The table modules are kept in.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal ShaderModuleFactory(INative native, DebugNames.Naming naming, VulkanCallGate gate, ObjectTable<Entry> table)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _naming = naming ?? throw new ArgumentNullException(nameof(naming));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        Table = table ?? throw new ArgumentNullException(nameof(table));
    }

    /// <summary>Gets the live shader modules, by id.</summary>
    public ObjectTable<Entry> Table { get; }

    /// <summary>Creates a shader module from the description's SPIR-V and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end.</param>
    /// <returns>The module's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentException">
    /// The SPIR-V entry is empty or isn't a whole number of 4-byte words; checked before any native call.
    /// </exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new module is destroyed again.</exception>
    public unsafe Result<ulong> Create(in ShaderModuleDescription description)
    {
        if (!TryFindSpirV(description.Code.Span, out ReadOnlyMemory<byte> code))
        {
            return new EngineError(ErrorKind.Unsupported, NoSpirV);
        }

        if (code.IsEmpty || code.Length % sizeof(uint) != 0)
        {
            throw new ArgumentException("The SPIR-V code must be a whole, positive number of 4-byte words.", nameof(description));
        }

        using MemoryHandle pin = code.Pin();
        uint[]? copy = null;
        if (((nint)pin.Pointer & (sizeof(uint) - 1)) != 0)
        {
            copy = new uint[code.Length / sizeof(uint)];
            code.Span.CopyTo(MemoryMarshal.AsBytes(copy.AsSpan()));
        }

        VkShaderModule module = default;

        // Sound: the code is pinned (or copied into an array fixed here) for the whole call, and every other pointer is
        // to a local of this frame; the driver doesn't keep the code.
        fixed (uint* words = copy)
        {
            VkShaderModuleCreateInfo info = new() { CodeSize = new ByteSize64((ulong)code.Length), Code = (int*)(copy is null ? pin.Pointer : words) };
            VkResult result = _gate.TryTakeFault(VulkanCall.CreateShaderModule, out VkResult injected) ? injected : _native.CreateShaderModule(&info, &module);
            if (_gate.Check(result, VulkanCall.CreateShaderModule).TryGetError(out EngineError error))
            {
                return error;
            }
        }

        ulong id;
        try
        {
            id = Table.Add(new Entry(module, description.DebugName));
        }
        catch
        {
            _native.DestroyShaderModule(module);
            throw;
        }

        Name(module, description.DebugName);
        return id;
    }

    /// <summary>Destroys a shader module (<c>vkDestroyShaderModule</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The module's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id)
    {
        if (!Table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        _native.DestroyShaderModule(entry.Module);
        return true;
    }

    private static VulkanDeviceCore Live(VulkanDeviceCore core) => core ?? throw new ArgumentNullException(nameof(core));

    private static bool TryFindSpirV(ReadOnlySpan<ShaderCode> entries, out ReadOnlyMemory<byte> code)
    {
        foreach (ShaderCode entry in entries)
        {
            if (entry.Format == ShaderCodeFormat.SpirV)
            {
                code = entry.Bytes;
                return true;
            }
        }

        code = default;
        return false;
    }

    private unsafe void Name(VkShaderModule module, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(_native, _naming, VkObjectType.ShaderModule, (ulong)module.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live shader module and its debug name.</summary>
    /// <param name="Module">The module.</param>
    /// <param name="Name">The description's debug name, for the leak report.</param>
    internal readonly record struct Entry(VkShaderModule Module, string? Name);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreateShaderModule</c>.</summary>
        /// <param name="info">The module's description, code included; valid during the call only.</param>
        /// <param name="module">Receives the module.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateShaderModule(VkShaderModuleCreateInfo* info, VkShaderModule* module);

        /// <summary>Calls <c>vkDestroyShaderModule</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:104</c>).</summary>
        /// <param name="module">The module.</param>
        public void DestroyShaderModule(VkShaderModule module);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    internal sealed unsafe class NativeModules(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreateShaderModule(VkShaderModuleCreateInfo* info, VkShaderModule* module) =>
            device.PInvoke.vkCreateShaderModule.Invoke(device.Handle, info, null, module);

        /// <inheritdoc/>
        public void DestroyShaderModule(VkShaderModule module) => device.PInvoke.vkDestroyShaderModule.Invoke(device.Handle, module, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
