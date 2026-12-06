using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using BrutalEngine.Graphics.Vulkan.Validation;

namespace BrutalEngine.Graphics.Vulkan;

/// <summary>
/// The Vulkan backend's device (docs/design/graphics-vulkan.md section 17, G9e): the contract's members over the
/// components built for it (the object factories, the pipeline cache, the descriptor pools, the frame slots, the frame
/// recorder, the swapchains and the validation canary), each a thin delegation, and the window surfaces.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ownership.</b> Made by <see cref="Create"/> from a device core that <c>VulkanBackend.CreateDevice</c> (or a test)
/// made on a chosen adapter; on success the device owns the core, every object it creates, and its instance when told
/// to (the backend's devices always are). Object ids are the factories' table ids, so they are non-zero and opaque.
/// Handles in a description resolve through the front end's <see cref="BackendObjectTable"/>, which the front end keeps
/// for the device's lifetime.
/// </para>
/// <para>
/// <b>Errors and device loss</b> (section 12). The front end validates every argument first, so the device passes
/// descriptions straight to its factories, which throw only for front-end bugs. Every native status goes through the
/// device's <see cref="VulkanCallGate"/>. Once the gate is lost, every creation returns the gate's
/// <see cref="VulkanCallGate.LostError"/> without calling the driver (<see cref="ErrorKind.Timeout"/> after a timeout
/// loss, <see cref="ErrorKind.Unavailable"/> otherwise) and <c>SetDebugName</c> does nothing, while
/// <c>Destroy</c> still destroys, because destroying stays valid after a reported loss. After a timeout loss
/// (<see cref="VulkanCallGate.LostTimedOut"/>) nothing native is destroyed any more: a hung GPU may still use it, so
/// <c>Destroy</c> only forgets the id and <see cref="Dispose"/> leaks every native object on purpose.
/// </para>
/// <para>
/// <b>Threading.</b> Every member runs on the device's owner thread, never re-entrantly, so nothing locks. The creation
/// members may allocate; the property getters, <c>GetFormatSupport</c>, <c>SetDebugName</c> and <c>Destroy</c>
/// allocate no managed memory.
/// </para>
/// </remarks>
internal sealed partial class VulkanDevice : IBackendDevice
{
    private readonly VulkanInstance _instance;
    private readonly bool _ownsInstance;
    private readonly VulkanDeviceCore _core;
    private readonly VulkanCallGate _gate;
    private readonly VmaHandle _vma;
    private readonly BackendObjectTable _objects;
    private readonly LogCategory _log;
    private readonly PipelineCache _cache;
    private readonly BufferFactory _buffers;
    private readonly TextureFactory _textures;
    private readonly ViewFactory _views;
    private readonly SamplerFactory _samplers;
    private readonly ShaderModuleFactory _modules;
    private readonly SetLayoutFactory _setLayouts;
    private readonly PipelineLayoutFactory _pipelineLayouts;
    private readonly GraphicsPipelineFactory _graphicsPipelines;
    private readonly ComputePipelineFactory _computePipelines;
    private readonly ObjectTable<PersistentPools.PooledSet> _bindGroups = new();
    private readonly Dictionary<ulong, BindGroupLayoutEntry[]> _layoutEntries = [];
    private readonly PersistentPools _persistentPools;
    private readonly FramePools _framePools;
    private readonly FrameSlots _slots;
    private readonly BindGroupWriter _writer;
    private readonly FrameRecorder _recorder;
    private readonly nint _timeout;
    private readonly ulong[][] _frameGroups;
    private readonly int[] _frameGroupCounts;
    private readonly FrameRecorder.INative _commands;
    private readonly ValidationCanary? _canary;
    private readonly ObjectTable<Surface> _surfaces = new();
    private readonly ObjectTable<SwapchainState> _swapchains = new();
    private FrameRecorder.AcquiredImage[] _acquired = new FrameRecorder.AcquiredImage[FrameSlots.StackSemaphores];
    private VkSemaphore[] _waits = new VkSemaphore[FrameSlots.StackSemaphores];
    private VkSemaphore[] _signals = new VkSemaphore[FrameSlots.StackSemaphores];
    private int _openSlot;
    private bool _disposed;

    private VulkanDevice(in Parts parts, BackendDeviceRequest request, BackendObjectTable objects, VmaHandle vma, PipelineCache cache, FramePools framePools, FrameSlots slots)
    {
        (_instance, _ownsInstance, _core, _gate, Adapter) = (parts.Instance, parts.OwnsInstance, parts.Core, parts.Gate, parts.Adapter);
        (_objects, _vma, _cache, _log, _framePools, _slots) = (objects, vma, cache, parts.Log, framePools, slots);
        _timeout = ToNanoseconds(request.GpuTimeout);
        _persistentPools = new PersistentPools(_core, _gate);
        _writer = new BindGroupWriter(_core);
        _commands = parts.Commands ?? new FrameRecorder.NativeCommands(_core.Device);
        _recorder = new FrameRecorder(_commands, FrameRecorder.LabelsEnabled(_core));
        _canary = request.Validation ? new ValidationCanary(_core, vma, _gate) : null;
        _frameGroups = new ulong[request.FramesInFlight][];
        _frameGroupCounts = new int[request.FramesInFlight];
        Array.Fill(_frameGroups, []);
        _buffers = new BufferFactory(_core, vma, _gate, _log);
        _textures = new TextureFactory(_core, vma, _gate, _log);
        _views = new ViewFactory(_core, _gate);
        _samplers = new SamplerFactory(_core, _gate);
        _modules = new ShaderModuleFactory(_core, _gate);
        _setLayouts = new SetLayoutFactory(_core, _gate);
        _pipelineLayouts = new PipelineLayoutFactory(_core, _setLayouts.Table, _gate);
        _graphicsPipelines = new GraphicsPipelineFactory(cache, _modules.Table, _pipelineLayouts.Table, _core.Portability);
        _computePipelines = new ComputePipelineFactory(cache, _modules.Table, _pipelineLayouts.Table);
    }

    /// <summary>Gets the adapter the device was created on, as enumeration reported it; immutable.</summary>
    public GraphicsAdapterInfo Adapter { get; }

    /// <summary>Gets the enabled features and the adapter's limits, read once at creation; immutable.</summary>
    public GraphicsCapabilities Capabilities => _core.Capabilities;

    /// <summary>Gets the error messages the validation layer reported on the device's instance; 0 without validation. Only grows.</summary>
    public long ValidationErrors => _instance.ValidationErrors;

    /// <summary>Gets the warning messages the validation layer reported on the device's instance; 0 without validation. Only grows.</summary>
    public long ValidationWarnings => _instance.ValidationWarnings;

    /// <summary>Gets the device's gate, for the fault seam of the backend's tests.</summary>
    internal VulkanCallGate Gate => _gate;

    /// <summary>Gets the device core, for tests that query the device's adapter and queue family.</summary>
    internal VulkanDeviceCore Core => _core;

    /// <summary>Gets the frame slots' descriptor pools; exists for tests, which observe which chain a frame group comes from.</summary>
    internal FramePools FramePools => _framePools;

    /// <summary>Gets the persistent descriptor pools; exists for tests, which check that frame groups never come from them.</summary>
    internal PersistentPools PersistentPools => _persistentPools;

    /// <summary>Gets the tables a frame's ids resolve in: the device's own, not copies.</summary>
    internal RecorderContext Context => new(_objects, _textures.Table, _views.Table, _buffers.Table, _graphicsPipelines.Table, _computePipelines.Table, _bindGroups);

    /// <summary>Creates a device over a core made on a chosen adapter: its allocator, pipeline cache, factories and frame slots.</summary>
    /// <param name="parts">The instance, the core, its gate, the adapter's report and the log category.</param>
    /// <param name="request">The front end's request the core was made for; its frames in flight and timeout are used.</param>
    /// <param name="objects">The front end's handle table that descriptions' handles resolve in; it outlives the device.</param>
    /// <returns>
    /// The device, which then owns the core (and the instance when <see cref="Parts.OwnsInstance"/> is set); or the
    /// first failure (the allocator's, the pipeline cache's or the frame slots', through the gate), after which everything
    /// this call made is destroyed and the core and instance stay the caller's.
    /// </returns>
    /// <exception cref="ArgumentNullException">A reference in <paramref name="parts"/>, <paramref name="request"/> or <paramref name="objects"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The request's frames in flight are outside 1 to 3 (a front-end bug).</exception>
    /// <exception cref="ObjectDisposedException">The core is disposed.</exception>
    /// <remarks>Allocates. <c>VulkanBackend.CreateDevice</c> makes its devices through it, and so do the device tests.</remarks>
    internal static Result<VulkanDevice> Create(in Parts parts, BackendDeviceRequest request, BackendObjectTable objects)
    {
        ArgumentNullException.ThrowIfNull(parts.Instance, "parts.Instance");
        ArgumentNullException.ThrowIfNull(parts.Core, "parts.Core");
        ArgumentNullException.ThrowIfNull(parts.Gate, "parts.Gate");
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(objects);
        Result<VmaHandle> vma = VmaAllocatorFactory.Create(parts.Core, parts.Gate);
        if (!vma.TryGetValue(out VmaHandle allocator))
        {
            return vma.Error;
        }

        Result<PipelineCache> cache = PipelineCache.Create(parts.Core, parts.Gate);
        if (cache.IsFailure)
        {
            allocator.Destroy();
            return cache.Error;
        }

        FramePools framePools = new(parts.Core, parts.Gate, request.FramesInFlight, request.Allocator, parts.Log);
        Result<FrameSlots> slots = FrameSlots.Create(parts.Core, request.FramesInFlight, request.Allocator, parts.Gate, framePools);
        if (slots.IsFailure)
        {
            framePools.Dispose();
            cache.Value.Dispose();
            allocator.Destroy();
            return slots.Error;
        }

        return new VulkanDevice(parts, request, objects, allocator, cache.Value, framePools, slots.Value);
    }

    /// <summary>
    /// Converts <c>GpuTimeout</c> to the nanoseconds every wait takes, saturating at <see cref="long.MaxValue"/>: the
    /// options have no upper bound, and <see cref="TimeSpan.MaxValue"/> in nanoseconds doesn't fit a <see langword="long"/>.
    /// </summary>
    /// <param name="timeout">The validated, positive timeout.</param>
    /// <returns>The nanoseconds as BRUTAL's <c>nint</c> for <c>uint64_t</c> (section 13, rule 7); never negative.</returns>
    internal static nint ToNanoseconds(TimeSpan timeout) =>
        unchecked((nint)(timeout.Ticks > long.MaxValue / TimeSpan.NanosecondsPerTick ? long.MaxValue : timeout.Ticks * TimeSpan.NanosecondsPerTick));

    /// <summary>Reports what the device can do with textures of one format.</summary>
    /// <param name="format">A defined format other than <see cref="TextureFormat.Undefined"/>.</param>
    /// <returns>The supported uses, worked out at creation; <see cref="FormatSupport.None"/> when the format can't be used.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> isn't one of the 16 formats (a front-end bug).</exception>
    public FormatSupport GetFormatSupport(TextureFormat format) => _core.GetFormatSupport(format);

    /// <summary>
    /// Test only, the negative canary (section 1): makes the next <c>Execute</c> record, first in its prologue, one image
    /// barrier on a backend-owned image that claims a layout the image is never in, which the validation layer reports.
    /// </summary>
    /// <exception cref="InvalidOperationException">The device was created without validation.</exception>
    /// <remarks>
    /// Injections before one <c>Execute</c> coalesce into one message, and the layer stops repeating it after its
    /// duplicate-message limit. A canary image that can't be created is logged at <see cref="LogLevel.Error"/> and nothing
    /// is pending; on a lost device nothing is injected and the driver isn't called. The next <c>Execute</c> takes the pending
    /// barrier before it records the plan, so a frame whose recording then fails drops the injection unsubmitted. May
    /// allocate (the first injection).
    /// </remarks>
    public void InjectValidationError()
    {
        if (_canary is null)
        {
            throw new InvalidOperationException("InjectValidationError needs a device created with validation: without the layer the violation is undefined behaviour.");
        }

        if (!_gate.IsLost && _canary.Inject().TryGetError(out EngineError error))
        {
            _log.Error($"validation canary not injected: {error.Message} ({error.NativeCode})");
        }
    }

    /// <summary>
    /// Waits, bounded, for the device to go idle, then destroys every swapchain and owned surface, every object still
    /// alive, the canary, the frame slots and descriptor pools, the pipeline cache, the allocator, the core and, when
    /// owned, the instance; once. After a timeout loss
    /// (including one that wait meets) it destroys nothing native and logs one <see cref="LogLevel.Error"/> line instead
    /// (section 5); the slots' and pools' unmanaged arrays are freed either way.
    /// </summary>
    /// <remarks>
    /// The objects go newest kind first: bind groups (with their pools), pipelines, layouts, shader modules, samplers,
    /// views, then textures and buffers through the backend leak report, which logs each. May allocate.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_gate.IsLost)
        {
            // A failure needs no handling here: a timeout marks the gate, checked next; a reported loss allows destroying.
            _ = WaitIdle();
        }

        if (_gate.LostTimedOut)
        {
            _log.Error($"device abandoned after a GPU timeout: native objects leaked");
            _slots.Dispose();
            _framePools.Dispose();
            return;
        }

        DestroyAll(_swapchains, id => { DestroySwapchain(id); return true; });
        DestroyAll(_surfaces, id => { DestroySurface(id); return true; });
        _canary?.Dispose();
        _slots.Dispose();
        _framePools.Dispose();
        _persistentPools.Dispose();
        DestroyAll(_graphicsPipelines.Table, _graphicsPipelines.Destroy);
        DestroyAll(_computePipelines.Table, _computePipelines.Destroy);
        DestroyAll(_pipelineLayouts.Table, _pipelineLayouts.Destroy);
        DestroyAll(_setLayouts.Table, _setLayouts.Destroy);
        DestroyAll(_modules.Table, _modules.Destroy);
        DestroyAll(_samplers.Table, _samplers.Destroy);
        DestroyAll(_views.Table, _views.Destroy);
        _ = BackendLeakReport.DestroyAll(_textures, _buffers, _log);
        _cache.Dispose();
        _vma.Destroy();
        _core.Dispose();
        if (_ownsInstance)
        {
            _instance.Dispose();
        }
    }

    // Destroys the newest entry until the table is empty, bounded by the count it started with.
    private static void DestroyAll<TEntry>(ObjectTable<TEntry> table, Func<ulong, bool> destroy)
    {
        int left = table.Count;
        for (int step = 0; step < left; step++)
        {
            ObjectTable<TEntry>.Enumerator entries = table.GetEnumerator();
            if (!entries.MoveNext())
            {
                return;
            }

            _ = destroy(entries.Current.Id);
        }
    }

    /// <summary>What <see cref="Create"/> builds the device over.</summary>
    /// <param name="Instance">The instance the core was made from; it outlives the device unless the device owns it.</param>
    /// <param name="OwnsInstance">Whether <see cref="Dispose"/> disposes <paramref name="Instance"/> after the core.</param>
    /// <param name="Core">The device core, made on the adapter with <paramref name="Gate"/>.</param>
    /// <param name="Gate">The core's gate, which every component shares.</param>
    /// <param name="Adapter">The adapter as enumeration reported it.</param>
    /// <param name="Log">The backend's <c>Graphics.Vulkan</c> category; <c>default</c> for nowhere.</param>
    /// <param name="Commands">The frame recorder's and the canary's native seam, for tests that observe the recorded calls; <see langword="null"/> for the device's own.</param>
    internal readonly record struct Parts(VulkanInstance Instance, bool OwnsInstance, VulkanDeviceCore Core, VulkanCallGate Gate, GraphicsAdapterInfo Adapter, LogCategory Log, FrameRecorder.INative? Commands = null);

    /// <summary>A surface the device holds: its handle and whether the device destroys it.</summary>
    /// <param name="Handle">The surface.</param>
    /// <param name="Owned">Whether <c>DestroySurface</c> and disposal destroy it; a test's surface stays the test's.</param>
    private readonly record struct Surface(VkSurfaceKHR Handle, bool Owned);

    /// <summary>A live swapchain and the texture and view ids its images were registered under.</summary>
    private sealed record SwapchainState(VulkanSwapchain Swapchain, ulong[] Textures, ulong[] Views);
}
