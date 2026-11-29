using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Creates and destroys a device's compute pipelines (docs/design/graphics-vulkan.md section 9) through its
/// <see cref="PipelineCache"/>, and keeps them in the compute pipeline kind's <see cref="ObjectTable{TEntry}"/>, as
/// <c>IBackendDevice.CreateComputePipeline</c> and <c>Destroy</c> need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> takes the layout and the module as the ids the caller resolved the description's handles to
/// (through the front end's <c>BackendObjectTable</c>), looks each up in the device's tables, copies the entry point name
/// into NUL-terminated UTF-8 (on the stack when it takes at most <see cref="PipelineCache.StackNameBytes"/> bytes with its
/// NUL, otherwise in an array; never cut), and calls <c>vkCreateComputePipelines</c> with the device's pipeline cache
/// through the device's gate: an injected fault replaces the call, so nothing is created behind it.
/// </para>
/// <para>
/// Out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/>
/// (and marked on the gate), and every other failure, the driver rejecting the shader or the layout,
/// <see cref="ErrorKind.InvalidData"/> (<see cref="VkCheck.Error"/>'s override for this call), each with the code. A
/// failure leaves nothing to destroy. The debug name is applied as <see cref="PipelineCache.Keep"/> says.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> allocates nothing once the table has a free
/// slot, unless the entry point name is longer than the stack buffer; <see cref="Destroy"/> allocates nothing.
/// </para>
/// </remarks>
internal sealed class ComputePipelineFactory
{
    private readonly PipelineCache _cache;
    private readonly ObjectTable<ShaderModuleFactory.Entry> _modules;
    private readonly ObjectTable<PipelineLayoutFactory.Entry> _layouts;

    /// <summary>Creates the factory of a device.</summary>
    /// <param name="cache">The device's pipeline cache, which every creation uses; it outlives the factory.</param>
    /// <param name="modules">The device's shader module table (<see cref="ShaderModuleFactory.Table"/>).</param>
    /// <param name="layouts">The device's pipeline layout table (<see cref="PipelineLayoutFactory.Table"/>).</param>
    /// <param name="table">The table pipelines are kept in, or <see langword="null"/> for a new one; tests pass a small one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cache"/>, <paramref name="modules"/> or <paramref name="layouts"/> is <see langword="null"/>.</exception>
    public ComputePipelineFactory(PipelineCache cache, ObjectTable<ShaderModuleFactory.Entry> modules, ObjectTable<PipelineLayoutFactory.Entry> layouts, ObjectTable<PipelineCache.Entry>? table = null)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
        Table = table ?? new ObjectTable<PipelineCache.Entry>();
    }

    /// <summary>Gets the live compute pipelines, by id.</summary>
    public ObjectTable<PipelineCache.Entry> Table { get; }

    /// <summary>Creates a compute pipeline and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end; its entry point and debug name are used.</param>
    /// <param name="layout">The backend id of the description's layout.</param>
    /// <param name="module">The backend id of the compute stage's module.</param>
    /// <returns>The pipeline's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="description"/> or its entry point (<c>description.Compute.EntryPoint</c>) is <see langword="null"/>;
    /// checked before any native call.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="layout"/> isn't a live pipeline layout, or <paramref name="module"/> a live shader module, of this
    /// device; checked before any native call.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The pipeline cache is disposed; checked before any native call.</exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new pipeline is destroyed again.</exception>
    public unsafe Result<ulong> Create(ComputePipelineDescription description, ulong layout, ulong module)
    {
        ArgumentNullException.ThrowIfNull(description);
        string entryPoint = description.Compute.EntryPoint;
        ArgumentNullException.ThrowIfNull(entryPoint, "description.Compute.EntryPoint");
        VkPipelineLayout vkLayout = PipelineCache.LayoutOf(_layouts, layout, nameof(layout));
        VkShaderModule vkModule = PipelineCache.ModuleOf(_modules, module, nameof(module));
        VkPipelineCache cache = _cache.Handle;
        int bytes = PipelineCache.EntryPointBytes(entryPoint);
        Span<byte> name = bytes <= PipelineCache.StackNameBytes ? stackalloc byte[PipelineCache.StackNameBytes] : new byte[bytes];
        PipelineCache.WriteEntryPoint(entryPoint, name);
        VkPipeline pipeline = default;

        // Sound: the name is a stack local or an array fixed here, and the create info and the handle are locals of
        // this frame, all valid for the whole call; the driver copies what it keeps.
        fixed (byte* entry = name)
        {
            VkComputePipelineCreateInfo info = new()
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = vkModule, Name = entry },
                Layout = vkLayout,
            };
            VkResult result = _cache.Gate.TryTakeFault(VulkanCall.CreateComputePipelines, out VkResult injected)
                ? injected
                : _cache.Native.CreateComputePipelines(cache, &info, &pipeline);
            if (_cache.Gate.Check(result, VulkanCall.CreateComputePipelines).TryGetError(out EngineError error))
            {
                return error;
            }
        }

        return _cache.Keep(Table, new PipelineCache.Entry(pipeline, vkLayout, description.DebugName));
    }

    /// <summary>Destroys a compute pipeline (<c>vkDestroyPipeline</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The pipeline's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id) => _cache.Destroy(Table, id);
}
