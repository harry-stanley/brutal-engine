using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Validation;

/// <summary>
/// The negative validation canary of one device (docs/design/graphics-vulkan.md section 1, "The negative canary"): an
/// injection makes the next frame record one known validation violation on a backend-owned image, so a test that sees
/// the device's validation error count grow proves the layer is loaded.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Inject"/> creates the canary image on its first call, a 1x1 <c>R8G8B8A8_UNORM</c> 2D image with sampled
/// usage, <c>OPTIMAL</c> tiling and initial layout <c>UNDEFINED</c>, placed as <see cref="BackendMemory.DeviceLocal"/>
/// through VMA, and then marks an injection pending. <see cref="Record"/>, which the frame's prologue calls (section 5),
/// records the pending injection as one image barrier on that image from <c>SHADER_READ_ONLY_OPTIMAL</c> to
/// <c>GENERAL</c> and clears the mark. The image is never in <c>SHADER_READ_ONLY_OPTIMAL</c>: it starts in
/// <c>UNDEFINED</c> and every recorded barrier leaves the layer tracking it in <c>GENERAL</c>, so the layer reports the
/// claimed old layout at submit on the first injection and on every later one, whatever else the frame records. The
/// image isn't a swapchain image, so a frame with no acquired image reports it too.
/// </para>
/// <para>
/// Injections coalesce: the mark is a flag, so several injections before one <see cref="Record"/> record one barrier and
/// produce one message. Each message the layer reports counts toward its duplicate-message limit (10 reports of one
/// message per instance by default), after which it stops repeating it.
/// </para>
/// <para>
/// <b>Failures.</b> When the image can't be created, <see cref="Inject"/> returns the error (out of memory is
/// <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/> and marked on the gate, anything
/// else <see cref="ErrorKind.Native"/>) and nothing changes: no image, no pending injection; a later call tries again. An
/// injected <see cref="VulkanCall.CreateImage"/> fault replaces the call. Whether validation is on is the caller's check:
/// with no layer to catch it, the violation is undefined behaviour on real hardware.
/// </para>
/// <para>
/// <see cref="Dispose"/> destroys the image, once, with the device's other objects (before the allocator). Not
/// thread-safe: the device's owner thread uses it. <see cref="Record"/> allocates no managed memory, except to throw.
/// </para>
/// </remarks>
internal sealed unsafe class ValidationCanary : IDisposable
{
    private readonly TextureFactory.INative _native;
    private readonly VulkanCallGate _gate;
    private VkImage _image;
    private VmaAllocation _allocation;
    private bool _pending;
    private bool _disposed;

    /// <summary>Creates the canary of a live device; it creates nothing until the first injection.</summary>
    /// <param name="core">The device; it outlives the canary.</param>
    /// <param name="vma">The device's allocator; it outlives the canary.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="vma"/> is the null handle.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public ValidationCanary(VulkanDeviceCore core, VmaHandle vma, VulkanCallGate gate)
        : this(new TextureFactory.NativeTextures((core ?? throw new ArgumentNullException(nameof(core))).Device, vma), gate)
    {
    }

    /// <summary>Creates a canary over a given native seam, so tests can observe or script the calls.</summary>
    /// <param name="native">Creates and destroys the image.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    internal ValidationCanary(TextureFactory.INative native, VulkanCallGate gate)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
    }

    /// <summary>Gets whether an injection waits for the next <see cref="Record"/>.</summary>
    public bool IsPending => _pending;

    /// <summary>Gets the canary image: the null handle until the first successful <see cref="Inject"/> and after <see cref="Dispose"/>.</summary>
    public VkImage Image => _image;

    /// <summary>Creates the canary image if it doesn't exist yet, then marks an injection pending.</summary>
    /// <returns>Success, or the image creation's error with nothing changed, as the remarks give it.</returns>
    /// <exception cref="ObjectDisposedException">The canary is disposed.</exception>
    public Result Inject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_image.VkHandle == 0)
        {
            VkImageCreateInfo info = new()
            {
                ImageType = VkImageType._2D,
                Format = VkFormat.R8G8B8A8UNorm,
                Extent = new VkExtent3D { Width = 1, Height = 1, Depth = 1 },
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,

                // Sampled usage makes SHADER_READ_ONLY_OPTIMAL a layout the image may claim, so the only violation is the
                // layout it isn't in.
                Usage = VkImageUsageFlags.SampledBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined,
            };
            VmaAllocationCreateInfo placement = MemoryPlacement.For(BackendMemory.DeviceLocal);
            VkImage image = default;
            VmaAllocation allocation = default;

            // Sound: every pointer is to a local of this frame, valid for the whole call; VMA copies the descriptions.
            VkResult result = _gate.TryTakeFault(VulkanCall.CreateImage, out VkResult injected)
                ? injected
                : _native.CreateImage(&info, &placement, &image, &allocation);
            if (_gate.Check(result, VulkanCall.CreateImage).TryGetError(out EngineError error))
            {
                return error;
            }

            _image = image;
            _allocation = allocation;
        }

        _pending = true;
        return Result.Success;
    }

    /// <summary>Records the pending injection's barrier, if there is one, and clears the mark; records nothing otherwise.</summary>
    /// <param name="native">Makes the native call (the frame recorder's seam).</param>
    /// <param name="commands">The frame's command buffer, recording, outside a render pass.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The canary is disposed.</exception>
    public void Record(FrameRecorder.INative native, VkCommandBuffer commands)
    {
        ArgumentNullException.ThrowIfNull(native);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pending)
        {
            return;
        }

        VkImageMemoryBarrier2 barrier = new()
        {
            SrcStageMask = VkPipelineStageFlags2.AllCommandsBit,
            SrcAccessMask = VkAccessFlags2.MemoryWriteBit,
            DstStageMask = VkPipelineStageFlags2.AllCommandsBit,
            DstAccessMask = VkAccessFlags2.MemoryReadBit | VkAccessFlags2.MemoryWriteBit,

            // The violation: the image is never in this layout (section 1).
            OldLayout = VkImageLayout.ShaderReadOnlyOptimal,
            NewLayout = VkImageLayout.General,
            SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            Image = _image,
            SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
        };
        VkDependencyInfo dependency = new() { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };

        // Sound: the barrier and the dependency info are stack locals of this frame; the call copies them.
        native.PipelineBarrier(commands, &dependency);
        _pending = false;
    }

    /// <summary>Destroys the canary image, if one was created; later calls do nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pending = false;
        if (_image.VkHandle != 0)
        {
            _native.DestroyImage(_image, _allocation);
            _image = default;
            _allocation = default;
        }
    }
}
