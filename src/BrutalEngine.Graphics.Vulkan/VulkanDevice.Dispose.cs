using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan;

// Shutdown (docs/design/graphics-vulkan.md section 5, "Shutdown" and the abandon rule after a hung GPU).
internal sealed partial class VulkanDevice
{
    /// <summary>
    /// Gets or sets the list <see cref="Dispose"/> records its destructions in, for tests that check the order:
    /// <see langword="null"/> (the default) records nothing. Each leaked object adds its kind (<c>"texture view"</c>), each
    /// swapchain and surface <c>"swapchain"</c> and <c>"surface"</c>, and each later step its name.
    /// </summary>
    internal List<string>? DisposeTrace { get; set; }

    /// <summary>Gets the instance the device was made from, for tests that release an abandoned device's own instance.</summary>
    internal VulkanInstance Instance => _instance;

    /// <summary>
    /// Shuts the device down once (section 5): waits, then destroys every object still alive in section 5's order,
    /// logging each persistent one as a backend leak; after a timeout loss it abandons the device instead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The wait: on a live device the bounded <see cref="WaitIdle"/> (fence and present-fence waits of at most
    /// <c>GpuTimeout</c>, then <c>vkDeviceWaitIdle</c>). Then, whenever the device is lost by a reported loss, whether
    /// before the call or reported by that wait (which stops at the failed fence wait), <c>vkDeviceWaitIdle</c> again,
    /// through the gate, its <c>VK_ERROR_DEVICE_LOST</c> ignored, because destroying objects stays valid after a reported
    /// loss.
    /// </para>
    /// <para>
    /// Then every persistent object still in the device's tables, each logged at <see cref="LogLevel.Error"/> as
    /// <c>Backend leak: texture view 'shadow' was still alive at disposal and is destroyed now</c> (<c>(unnamed)</c>
    /// without a name), each kind newest first: graphics pipelines, compute pipelines, bind groups and then their pools,
    /// pipeline layouts, bind group layouts, shader modules, samplers, texture views, textures and buffers. Swapchain
    /// images and views and the frame bind groups of every slot not reset since aren't leaks: their ids are forgotten first. Then the swapchains,
    /// the surfaces (destroying those the device owns, the unused selection surface included), the validation canary,
    /// the frame slots, the timestamp query pools (with <c>TimestampQueries</c>), the frame descriptor pools, the pipeline cache, the allocator, the device core and, when the device
    /// owns it, the instance (its messenger, then the instance, then the sink's handle).
    /// </para>
    /// <para>
    /// After a timeout loss (<see cref="VulkanCallGate.LostTimedOut"/>), including one the wait meets, a hung GPU may
    /// still use every object, so nothing native is waited for or destroyed: one <see cref="LogLevel.Error"/> line,
    /// <c>device abandoned after a GPU timeout: native objects leaked</c>, is logged, the frame slots' and pools'
    /// unmanaged arrays are freed (the query pools are left alone), and the instance and its sink's handle stay alive, because the layer may still call
    /// back. A second call, of this or <see cref="DisposeForRecovery"/>, does nothing. May allocate (log text, the order's
    /// lambdas).
    /// </para>
    /// </remarks>
    public void Dispose() => Shutdown(_log);

    /// <summary>
    /// Shuts the device down once for a recovery from device loss, through <see cref="Dispose"/>'s own body, except that
    /// the objects still in the device's tables are destroyed without a <c>Backend leak</c> line, because the front end's
    /// recovery drops them on purpose.
    /// </summary>
    /// <remarks>A second call, of this or <see cref="Dispose"/>, does nothing. May allocate.</remarks>
    public void DisposeForRecovery() => Shutdown(default);

    // Dispose's body; each object still alive is logged through leaks, the no-op default(LogCategory) for a recovery.
    private void Shutdown(LogCategory leaks)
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

        // A separate check: WaitIdle stops at a fence wait that reports the loss, before its own vkDeviceWaitIdle.
        if (_gate.IsLost && !_gate.LostTimedOut)
        {
            WaitIdleAfterLoss();
        }

        if (_gate.LostTimedOut)
        {
            _log.Error($"device abandoned after a GPU timeout: native objects leaked");
            _slots.Dispose();
            _framePools.Dispose();
            return;
        }

        ForgetNonLeaks();
        _ = BackendLeakReport.DestroyAll(_graphicsPipelines.Table, "graphics pipeline", e => e.Name, Traced("graphics pipeline", _graphicsPipelines.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_computePipelines.Table, "compute pipeline", e => e.Name, Traced("compute pipeline", _computePipelines.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_bindGroups, "bind group", _ => null, Traced("bind group", FreeBindGroup), leaks);
        Step("descriptor pools", _persistentPools.Dispose);
        _ = BackendLeakReport.DestroyAll(_pipelineLayouts.Table, "pipeline layout", e => e.Name, Traced("pipeline layout", _pipelineLayouts.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_setLayouts.Table, "bind group layout", e => e.Name, Traced("bind group layout", _setLayouts.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_modules.Table, "shader module", e => e.Name, Traced("shader module", _modules.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_samplers.Table, "sampler", e => e.Description.DebugName, Traced("sampler", _samplers.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_views.Table, "texture view", e => e.Description.DebugName, Traced("texture view", _views.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_textures.Table, "texture", e => e.Description.DebugName, Traced("texture", _textures.Destroy), leaks);
        _ = BackendLeakReport.DestroyAll(_buffers.Table, "buffer", e => e.Name, Traced("buffer", _buffers.Destroy), leaks);
        DestroyEach(_swapchains, Traced("swapchain", id => { DestroySwapchain(id); return true; }));
        DestroyEach(_surfaces, Traced("surface", id => { DestroySurface(id); return true; }));
        if (_canary is not null)
        {
            Step("canary", _canary.Dispose);
        }

        Step("frame slots", _slots.Dispose);
        if (_queries is not null)
        {
            Step("query pools", _queries.Dispose);
        }

        Step("frame pools", _framePools.Dispose);
        Step("pipeline cache", _cache.Dispose);
        Step("allocator", _vma.Destroy);
        Step("device", _core.Dispose);
        if (_ownsInstance)
        {
            Step("instance", _instance.Dispose);
        }
    }

    // Destroys the newest entry until the table is empty, bounded by the count it started with.
    private static void DestroyEach<TEntry>(ObjectTable<TEntry> table, Func<ulong, bool> destroy)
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

    // vkDeviceWaitIdle after a reported loss, so nothing destroyed next is still queued; its loss result is expected.
    private unsafe void WaitIdleAfterLoss()
    {
        Device device = _core.Device;

        // Sound: the device is alive (the core is disposed only further down) and the command takes only its handle.
        VkResult result = _gate.TryTakeFault(VulkanCall.DeviceWaitIdle, out VkResult injected) ? injected : device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
        _ = _gate.Check(result, VulkanCall.DeviceWaitIdle);
    }

    // Swapchain images and views belong to their swapchains, and the frame bind groups of every slot not reset since
    // (the open frame's and completed frames') to their slots' pools, which take them back at the reset or disposal:
    // forgotten here so the leak sweep sees only objects the front end created.
    private void ForgetNonLeaks()
    {
        foreach ((ulong _, SwapchainState state) in _swapchains)
        {
            for (int i = 0; i < state.Textures.Length; i++)
            {
                _ = _textures.Table.TryRemove(state.Textures[i], out _);
                _ = _views.Table.TryRemove(state.Views[i], out _);
            }
        }

        for (int slot = 0; slot < _frameGroups.Length; slot++)
        {
            for (int i = 0; i < _frameGroupCounts[slot]; i++)
            {
                _ = _bindGroups.TryRemove(_frameGroups[slot][i], out _);
            }
        }
    }

    private bool FreeBindGroup(ulong id) => _bindGroups.TryRemove(id, out PersistentPools.PooledSet set) && _persistentPools.Free(set).IsSuccess;

    private Func<ulong, bool> Traced(string kind, Func<ulong, bool> destroy)
    {
        if (DisposeTrace is not { } trace)
        {
            return destroy;
        }

        return id =>
        {
            trace.Add(kind);
            return destroy(id);
        };
    }

    private void Step(string name, Action step)
    {
        DisposeTrace?.Add(name);
        step();
    }
}
