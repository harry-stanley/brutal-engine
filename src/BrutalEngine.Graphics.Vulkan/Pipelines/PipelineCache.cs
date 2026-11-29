using System;
using System.Text;
using System.Text.Unicode;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// A device's one in-memory <c>VkPipelineCache</c> (docs/design/graphics-vulkan.md section 9, "Pipeline cache"), passed
/// to every pipeline creation, and what the device's pipeline factories share: the native seam, the gate, and keeping,
/// naming and destroying pipelines.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create(VulkanDeviceCore, VulkanCallGate)"/> calls <c>vkCreatePipelineCache</c>
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:105</c>) through the device's gate with no initial data: nothing is
/// read from or written to disk in M1. An injected fault replaces the call, so nothing is created behind it. Out of host
/// or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/> (and marked
/// on the gate), anything else <see cref="ErrorKind.Native"/>, each with the code.
/// </para>
/// <para>
/// The cache owns the native cache: <see cref="Dispose"/> destroys it (<c>vkDestroyPipelineCache</c>,
/// <c>VkDevice.gen.cs:106</c>) once, before the device is destroyed. Pipelines don't depend on the cache once created, so
/// it may go before them; a factory asked to create a pipeline after it throws <see cref="ObjectDisposedException"/>.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. Nothing here allocates, except <see cref="Create(VulkanDeviceCore, VulkanCallGate)"/>
/// (the object itself), the table growing in <see cref="Keep"/>, and <see cref="WriteEntryPoint"/>'s callers' buffers for
/// names longer than <see cref="StackNameBytes"/> minus one bytes.
/// </para>
/// </remarks>
internal sealed class PipelineCache : IDisposable
{
    /// <summary>The bytes of an entry point name, its NUL included, that a pipeline creation holds on the stack.</summary>
    internal const int StackNameBytes = 256;

    private readonly DebugNames.Naming _naming;
    private readonly VkPipelineCache _handle;
    private bool _disposed;

    private PipelineCache(INative native, DebugNames.Naming naming, VulkanCallGate gate, VkPipelineCache handle)
    {
        Native = native;
        _naming = naming;
        Gate = gate;
        _handle = handle;
    }

    /// <summary>Gets the native seam every pipeline call of the device goes through.</summary>
    public INative Native { get; }

    /// <summary>Gets the device's gate.</summary>
    public VulkanCallGate Gate { get; }

    /// <summary>Gets the native cache, for a pipeline creation.</summary>
    /// <exception cref="ObjectDisposedException">The cache is disposed.</exception>
    public VkPipelineCache Handle
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _handle;
        }
    }

    /// <summary>Creates the pipeline cache of a live device.</summary>
    /// <param name="core">The device; it outlives the cache.</param>
    /// <param name="gate">The device's gate.</param>
    /// <returns>The cache, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public static Result<PipelineCache> Create(VulkanDeviceCore core, VulkanCallGate gate)
    {
        ArgumentNullException.ThrowIfNull(core);
        return Create(new NativePipelines(core.Device), core.Naming, gate);
    }

    /// <summary>Creates a cache over a given native seam, so tests can observe or script the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="naming">The device's naming state.</param>
    /// <param name="gate">The device's gate.</param>
    /// <returns>The cache, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    internal static unsafe Result<PipelineCache> Create(INative native, DebugNames.Naming naming, VulkanCallGate gate)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(naming);
        ArgumentNullException.ThrowIfNull(gate);
        VkPipelineCacheCreateInfo info = new();
        VkPipelineCache cache = default;

        // Sound: the create info and the handle are locals of this frame, valid for the whole call.
        VkResult result = gate.TryTakeFault(VulkanCall.CreatePipelineCache, out VkResult injected) ? injected : native.CreatePipelineCache(&info, &cache);
        if (gate.Check(result, VulkanCall.CreatePipelineCache).TryGetError(out EngineError error))
        {
            return error;
        }

        return new PipelineCache(native, naming, gate, cache);
    }

    /// <summary>Destroys the native cache, once; later calls do nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Native.DestroyPipelineCache(_handle);
    }

    /// <summary>Gets the native layout of a live pipeline layout.</summary>
    /// <param name="layouts">The device's pipeline layout table.</param>
    /// <param name="id">The layout's id.</param>
    /// <param name="paramName">The caller's parameter, for the exception.</param>
    /// <returns>The layout.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> isn't a live pipeline layout in <paramref name="layouts"/>.</exception>
    internal static VkPipelineLayout LayoutOf(ObjectTable<PipelineLayoutFactory.Entry> layouts, ulong id, string paramName) =>
        layouts.TryGet(id, out PipelineLayoutFactory.Entry entry)
            ? entry.Layout
            : throw new ArgumentException("The id isn't a live pipeline layout of this device.", paramName);

    /// <summary>Gets the native module of a live shader module.</summary>
    /// <param name="modules">The device's shader module table.</param>
    /// <param name="id">The module's id.</param>
    /// <param name="paramName">The caller's parameter, for the exception.</param>
    /// <returns>The module.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> isn't a live shader module in <paramref name="modules"/>.</exception>
    internal static VkShaderModule ModuleOf(ObjectTable<ShaderModuleFactory.Entry> modules, ulong id, string paramName) =>
        modules.TryGet(id, out ShaderModuleFactory.Entry entry)
            ? entry.Module
            : throw new ArgumentException("The id isn't a live shader module of this device.", paramName);

    /// <summary>Gets the bytes an entry point name takes as NUL-terminated UTF-8.</summary>
    /// <param name="name">The name, not <see langword="null"/>; the front end has checked it isn't empty.</param>
    /// <returns>Its UTF-8 length plus one; an unpaired surrogate counts as U+FFFD, as <see cref="WriteEntryPoint"/> writes it.</returns>
    internal static int EntryPointBytes(string name) => Encoding.UTF8.GetByteCount(name) + 1;

    /// <summary>Writes an entry point name as NUL-terminated UTF-8, whole: a name is never cut.</summary>
    /// <param name="name">The name.</param>
    /// <param name="buffer">At least <see cref="EntryPointBytes"/> bytes.</param>
    internal static void WriteEntryPoint(string name, Span<byte> buffer) => buffer[Encoding.UTF8.GetBytes(name, buffer)] = 0;

    /// <summary>Keeps a new pipeline in a table and applies its debug name.</summary>
    /// <param name="table">The pipeline kind's table.</param>
    /// <param name="entry">The pipeline, its layout and its debug name.</param>
    /// <returns>The pipeline's id.</returns>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the pipeline is destroyed again.</exception>
    /// <remarks>
    /// The name is applied once (<see cref="DebugNames"/>, best effort and only with <c>VK_EXT_debug_utils</c>): as UTF-8 of
    /// at most <see cref="DebugNames.BufferSize"/> minus one bytes, cut at a character boundary. A null or empty name names
    /// nothing.
    /// </remarks>
    internal ulong Keep(ObjectTable<Entry> table, in Entry entry)
    {
        ulong id;
        try
        {
            id = table.Add(entry);
        }
        catch
        {
            Native.DestroyPipeline(entry.Pipeline);
            throw;
        }

        Name(entry.Pipeline, entry.Name);
        return id;
    }

    /// <summary>Destroys a pipeline (<c>vkDestroyPipeline</c>) and removes it from its table.</summary>
    /// <param name="table">The pipeline kind's table.</param>
    /// <param name="id">The pipeline's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    internal bool Destroy(ObjectTable<Entry> table, ulong id)
    {
        if (!table.TryRemove(id, out Entry entry))
        {
            return false;
        }

        Native.DestroyPipeline(entry.Pipeline);
        return true;
    }

    private unsafe void Name(VkPipeline pipeline, string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        // Sound: the buffer is a stack local, valid for the call, which copies the name. Conversion stops at the last
        // whole character that fits before the NUL.
        byte* utf8 = stackalloc byte[DebugNames.BufferSize];
        _ = Utf8.FromUtf16(name, new Span<byte>(utf8, DebugNames.BufferSize - 1), out _, out int written);
        DebugNames.Set(Native, _naming, VkObjectType.Pipeline, (ulong)pipeline.VkHandle, new ReadOnlySpan<byte>(utf8, written));
    }

    /// <summary>A live pipeline, the layout it was created on (which binding needs) and its debug name.</summary>
    /// <param name="Pipeline">The pipeline.</param>
    /// <param name="Layout">Its layout; the pipeline doesn't keep it alive.</param>
    /// <param name="Name">The description's debug name, for the leak report.</param>
    internal readonly record struct Entry(VkPipeline Pipeline, VkPipelineLayout Layout, string? Name);

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal unsafe interface INative : DebugNames.INamer
    {
        /// <summary>Calls <c>vkCreatePipelineCache</c>.</summary>
        /// <param name="info">The cache's description; valid during the call only.</param>
        /// <param name="cache">Receives the cache.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreatePipelineCache(VkPipelineCacheCreateInfo* info, VkPipelineCache* cache);

        /// <summary>Calls <c>vkDestroyPipelineCache</c>.</summary>
        /// <param name="cache">The cache.</param>
        public void DestroyPipelineCache(VkPipelineCache cache);

        /// <summary>Calls <c>vkCreateGraphicsPipelines</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:132</c>) for one pipeline.</summary>
        /// <param name="cache">The device's pipeline cache.</param>
        /// <param name="info">The pipeline's description, its whole chain included; valid during the call only.</param>
        /// <param name="pipeline">Receives the pipeline.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateGraphicsPipelines(VkPipelineCache cache, VkGraphicsPipelineCreateInfo* info, VkPipeline* pipeline);

        /// <summary>Calls <c>vkCreateComputePipelines</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:109</c>) for one pipeline.</summary>
        /// <param name="cache">The device's pipeline cache.</param>
        /// <param name="info">The pipeline's description; valid during the call only.</param>
        /// <param name="pipeline">Receives the pipeline.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreateComputePipelines(VkPipelineCache cache, VkComputePipelineCreateInfo* info, VkPipeline* pipeline);

        /// <summary>Calls <c>vkDestroyPipeline</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:110</c>).</summary>
        /// <param name="pipeline">The pipeline.</param>
        public void DestroyPipeline(VkPipeline pipeline);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    /// <remarks>
    /// Sound: every member passes the caller's pointers straight to the driver, as the <see cref="INative"/> contract
    /// gives them: each points to a structure, or room for one handle, that the caller keeps valid for the whole call,
    /// and each pipeline creation passes a count of 1, so the driver reads one create info and writes one pipeline. No
    /// pointer is kept after the call returns.
    /// </remarks>
    internal sealed unsafe class NativePipelines(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreatePipelineCache(VkPipelineCacheCreateInfo* info, VkPipelineCache* cache) =>
            device.PInvoke.vkCreatePipelineCache.Invoke(device.Handle, info, null, cache);

        /// <inheritdoc/>
        public void DestroyPipelineCache(VkPipelineCache cache) => device.PInvoke.vkDestroyPipelineCache.Invoke(device.Handle, cache, null);

        /// <inheritdoc/>
        public VkResult CreateGraphicsPipelines(VkPipelineCache cache, VkGraphicsPipelineCreateInfo* info, VkPipeline* pipeline) =>
            device.PInvoke.vkCreateGraphicsPipelines.Invoke(device.Handle, cache, 1, info, null, pipeline);

        /// <inheritdoc/>
        public VkResult CreateComputePipelines(VkPipelineCache cache, VkComputePipelineCreateInfo* info, VkPipeline* pipeline) =>
            device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, cache, 1, info, null, pipeline);

        /// <inheritdoc/>
        public void DestroyPipeline(VkPipeline pipeline) => device.PInvoke.vkDestroyPipeline.Invoke(device.Handle, pipeline, null);

        /// <inheritdoc/>
        public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info) => new DebugNames.DeviceNamer(device).SetName(info);
    }
}
