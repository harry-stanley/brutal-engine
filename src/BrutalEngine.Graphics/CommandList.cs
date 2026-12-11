using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics;

/// <summary>
/// The recorder of a device's open frame (docs/design/graphics.md sections 4 and 9): <see cref="GraphicsDevice.BeginFrame"/>
/// hands one out, and <see cref="GraphicsDevice.SubmitFrame"/> takes it back.
/// </summary>
/// <remarks>
/// A small value tied to one device and one frame number. Every copy is valid only while that frame is open: after the
/// frame was submitted, or on another device, using it throws <see cref="InvalidOperationException"/>.
/// <c>default(CommandList)</c> belongs to no frame. Owner thread of its device. Copying allocates nothing.
/// </remarks>
public readonly struct CommandList
{
    // The pass argument of the debug-group calls that come from the list rather than a pass encoder.
    private const int Frame = -1;

    internal CommandList(GraphicsDevice device, long frameNumber)
    {
        Device = device;
        FrameNumber = frameNumber;
    }

    /// <summary>The device whose frame this is; <see langword="null"/> for <c>default</c>.</summary>
    internal GraphicsDevice? Device { get; }

    /// <summary>The frame's number on its device.</summary>
    internal long FrameNumber { get; }

    /// <summary>Allocates per-frame ring memory that the CPU writes and this frame's GPU work reads without a copy.</summary>
    /// <param name="byteCount">The bytes needed: from 1 to <see cref="int.MaxValue"/>.</param>
    /// <param name="usage">What the memory will be bound as: one or more <see cref="TransientUsage"/> flags.</param>
    /// <param name="allocation">
    /// The memory, its alias buffer handle and its offset, valid until <see cref="GraphicsDevice.SubmitFrame"/>;
    /// <c>default</c> on failure.
    /// </param>
    /// <returns>
    /// Success once the memory is reserved. Fails with <see cref="ErrorKind.Unavailable"/> on a lost device, or with the
    /// backend's failure (<see cref="ErrorKind.OutOfMemory"/>) when the ring or a dedicated block can't be created; then
    /// nothing is reserved or counted.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame: <c>default</c>, or a copy from a submitted frame. Or every buffer handle
    /// slot is live or retired (the device's buffer handle allocator is exhausted), so no alias handle can be issued;
    /// the memory stays unused.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="byteCount"/> is below 1 or above <see cref="int.MaxValue"/>, or <paramref name="usage"/> has a flag
    /// that isn't a <see cref="TransientUsage"/> member.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="usage"/> has no flag.</exception>
    /// <exception cref="OutOfMemoryException">The device's handle tables couldn't grow; the memory stays unused.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// <para>
    /// The memory comes from the frame slot's upload ring, after the frame's writes and earlier allocations, at the next
    /// offset aligned for <paramref name="usage"/> (see <see cref="TransientAllocation.Offset"/>; several flags take the
    /// largest of their alignments). An allocation that doesn't fit gets a dedicated block for this frame only, destroyed
    /// once the frame completes, as for <see cref="GraphicsDevice.WriteBuffer"/>: counted in
    /// <see cref="GraphicsStatistics.UploadOverflowBytes"/> once the allocation has succeeded, and logged at
    /// <see cref="Core.Logging.LogLevel.Warning"/> at most once per frame. Transient memory isn't a copy, so
    /// <see cref="GraphicsStatistics.UploadBytesLastFrame"/> doesn't count it.
    /// </para>
    /// <para>
    /// Owner thread. Allocates no managed memory once the slot's ring exists and the device has made as many alias handles
    /// in an earlier frame, except the exception; making the ring or a dedicated block allocates.
    /// </para>
    /// </remarks>
    public Result AllocateTransient(long byteCount, TransientUsage usage, out TransientAllocation allocation) =>
        DeviceFor(nameof(AllocateTransient)).AllocateTransient(this, byteCount, usage, out allocation);

    /// <summary>
    /// Returns a texture for this frame only, from the device's pool of transient render targets, creating it the first
    /// time the pool has no free texture of this description.
    /// </summary>
    /// <param name="description">The texture's description, checked as for <see cref="GraphicsDevice.CreateTexture"/>; the pool's key, every field included.</param>
    /// <returns>
    /// The texture, whose handle and default view (<see cref="GraphicsDevice.GetDefaultView"/>) are valid until
    /// <see cref="GraphicsDevice.SubmitFrame"/>. A warm pool can't fail. A texture the pool has to create fails as
    /// <see cref="GraphicsDevice.CreateTexture"/> does, with its messages (<see cref="ErrorKind.Unsupported"/>,
    /// <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/> for a loss it detects); then nothing is
    /// pooled. On a lost device it fails with <see cref="ErrorKind.Unavailable"/>, warm or not, without a backend call.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame: <c>default</c>, or a copy from a submitted frame. Or every texture or
    /// texture view handle slot is live or retired (that kind's handle allocator is exhausted); a texture the pool
    /// already took stays pooled.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The description breaks a structural rule (docs/design/graphics.md section 5). Or its usage has none of
    /// <see cref="TextureUsage.Sampled"/>, <see cref="TextureUsage.Storage"/>, <see cref="TextureUsage.ColorTarget"/> and
    /// <see cref="TextureUsage.DepthStencilTarget"/>: a transient texture is used through its default view, which a
    /// copy-only texture doesn't have. That check follows the structural ones and comes before the pool or the backend sees
    /// the description, on a lost device too.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A value in the description is outside its range or enum, or a side or the layers exceed the device's limits.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's tables couldn't grow; a texture the pool already took stays pooled.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// <para>
    /// The pool keeps every texture it created until <see cref="GraphicsDevice.Dispose"/> destroys them; a recovery
    /// discards them with the old backend device. Each frame hands each pooled texture out at most once, so asking twice
    /// for one description in a frame gives two textures. A pooled texture goes to a later frame only once the frame that
    /// last used it has completed, so a frame still in flight never shares one with this frame: the pool is warm after
    /// the first <see cref="GraphicsDeviceOptions.FramesInFlight"/> frames, and from then on each frame gets its textures
    /// back without a backend call.
    /// Pooled textures aren't counted in <see cref="GraphicsStatistics.LiveObjects"/> or reported as leaks; the device owns
    /// them, so <c>Destroy</c> and <c>CreateTextureView</c> refuse a transient texture with
    /// <see cref="InvalidOperationException"/>.
    /// </para>
    /// <para>
    /// A transient texture's content is undefined at its first use in a frame, whatever an earlier frame left in it: the
    /// frame graph starts it <see cref="Backend.ResourceState.Undefined"/>, and a render pass attachment that loads
    /// (<see cref="LoadOp.Load"/>) any subresource of it that nothing earlier in the frame used makes
    /// <see cref="GraphicsDevice.SubmitFrame"/> throw <see cref="InvalidOperationException"/> before any effect; the frame
    /// stays open. Use <see cref="LoadOp.Clear"/> or <see cref="LoadOp.DontCare"/> there. On a lost device nothing is
    /// planned, so nothing is refused.
    /// </para>
    /// <para>
    /// The guards come first, then the description, then the lost-device refusal. Owner thread. Allocates no managed
    /// memory once the pool holds a free texture of the description and the device's tables have grown to the most
    /// transient textures a frame had, except the exceptions; creating a texture allocates.
    /// </para>
    /// </remarks>
    public Result<TextureHandle> CreateTransientTexture(in TextureDescription description) =>
        DeviceFor(nameof(CreateTransientTexture)).CreateTransientTexture(this, description);

    /// <summary>Records a copy of a byte range from one buffer to another, or within one.</summary>
    /// <param name="copy">The buffers, the offsets and the size; checked by the copy rules of docs/design/graphics.md section 6.</param>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame: <c>default</c>, or a copy from a submitted frame. Or a pass is open (its
    /// encoder's <c>End</c> comes first), on a lost device too.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A buffer is the null handle, or the copy breaks a copy rule (<see cref="ArgumentOutOfRangeException"/> for a range);
    /// nothing is recorded.
    /// </exception>
    /// <exception cref="StaleHandleException">A buffer isn't a live buffer of this device; nothing is recorded.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// The copy runs in the frame after its writes (<see cref="GraphicsDevice.WriteBuffer"/>), in call order with the other
    /// recorded commands. A transient allocation's buffer can be the source. On a lost device the copy is checked, then
    /// nothing is recorded. Owner thread. Allocates nothing, except the exception and the stream's growth.
    /// </remarks>
    public void CopyBufferToBuffer(in BufferCopy copy) => DeviceFor(nameof(CopyBufferToBuffer)).CopyBufferToBuffer(this, copy);

    /// <summary>Records a copy from one region of one texture subresource to rows in a buffer.</summary>
    /// <param name="copy">The texture location, the region, the buffer and its rows; checked as for <see cref="CopyBufferToBuffer"/>.</param>
    /// <exception cref="InvalidOperationException">As for <see cref="CopyBufferToBuffer"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The texture or buffer is the null handle, or the copy breaks a copy rule (<see cref="ArgumentOutOfRangeException"/>
    /// for a range); nothing is recorded.
    /// </exception>
    /// <exception cref="StaleHandleException">The texture or buffer isn't live on this device; nothing is recorded.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>Ordering, lost-device behaviour and allocation as for <see cref="CopyBufferToBuffer"/>.</remarks>
    public void CopyTextureToBuffer(in TextureBufferCopy copy) => DeviceFor(nameof(CopyTextureToBuffer)).CopyTextureToBuffer(this, copy);

    /// <summary>Records a copy from rows in a buffer to one region of one texture subresource.</summary>
    /// <param name="copy">The buffer and its rows, the texture location and the region; checked as for <see cref="CopyBufferToBuffer"/>.</param>
    /// <exception cref="InvalidOperationException">As for <see cref="CopyBufferToBuffer"/>.</exception>
    /// <exception cref="ArgumentException">As for <see cref="CopyTextureToBuffer"/>; depth is never copied from a buffer.</exception>
    /// <exception cref="StaleHandleException">The texture or buffer isn't live on this device; nothing is recorded.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Ordering, lost-device behaviour and allocation as for <see cref="CopyBufferToBuffer"/>; a transient allocation's
    /// buffer can be the source.
    /// </remarks>
    public void CopyBufferToTexture(in TextureBufferCopy copy) => DeviceFor(nameof(CopyBufferToTexture)).CopyBufferToTexture(this, copy);

    /// <summary>Records a copy of a region from one texture subresource to another, of the same format and size.</summary>
    /// <param name="copy">Both locations, the source region and where it lands; checked as for <see cref="CopyBufferToBuffer"/>.</param>
    /// <exception cref="InvalidOperationException">As for <see cref="CopyBufferToBuffer"/>.</exception>
    /// <exception cref="ArgumentException">
    /// A texture is the null handle, or the copy breaks a copy rule (<see cref="ArgumentOutOfRangeException"/> for a
    /// range); nothing is recorded.
    /// </exception>
    /// <exception cref="StaleHandleException">A texture isn't a live texture of this device; nothing is recorded.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>No scaling. Ordering, lost-device behaviour and allocation as for <see cref="CopyBufferToBuffer"/>.</remarks>
    public void CopyTextureToTexture(in TextureCopy copy) => DeviceFor(nameof(CopyTextureToTexture)).CopyTextureToTexture(this, copy);

    /// <summary>Acquires the next image of a swapchain for this frame, recreating the swapchain first when it needs it.</summary>
    /// <param name="swapchain">A live swapchain of the list's device, not yet acquired in this frame.</param>
    /// <param name="image">
    /// The acquired image (its texture, view, size and format), valid in this frame only, when the result is
    /// <see cref="AcquireStatus.Acquired"/> or <see cref="AcquireStatus.Recreated"/>; <c>default</c> otherwise.
    /// </param>
    /// <returns>
    /// What happened (docs/design/graphics.md section 3): <see cref="AcquireStatus.Acquired"/>;
    /// <see cref="AcquireStatus.Recreated"/> after the swapchain was recreated (a real size change, a suboptimal or out-of-date
    /// acquire or present, or an earlier failed recreation); <see cref="AcquireStatus.Minimised"/> for a minimised window or
    /// a zero side, without recreating; <see cref="AcquireStatus.Skipped"/> when it is still out of date after one
    /// recreation, or a recreation failed for another reason (logged at <see cref="Core.Logging.LogLevel.Error"/>);
    /// <see cref="AcquireStatus.SurfaceLost"/> once the surface is gone, from then on; or
    /// <see cref="AcquireStatus.DeviceLost"/>. Only the first two come with an image.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame (<c>default</c>, or a copy from a submitted frame), or the swapchain already
    /// has an image acquired in this frame.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="swapchain"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException"><paramref name="swapchain"/> isn't a live swapchain of this device.</exception>
    /// <exception cref="OutOfMemoryException">The device's handle tables couldn't grow while recreating; the swapchain is left without images, so the next acquire creates it again.</exception>
    /// <exception cref="ObjectDisposedException">The device or the window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// <para>
    /// The window's size and state are read first (snapshots, no native call). The swapchain is recreated only when its
    /// window's pixel size really differs from the size it was created for, when an acquire or present marked it, or when an
    /// earlier recreation failed (then it is created again with no old swapchain). Recreation waits for the GPU to go idle,
    /// creates the new swapchain from the old one, and destroys the old one whatever the result. An out-of-date acquire
    /// recreates and retries once; an acquire timeout reports out of date, so a GPU that is really hung turns into a loss
    /// at the recreation's bounded wait.
    /// </para>
    /// <para>
    /// The device presents an acquired image when the frame is submitted, and clears it to black first if nothing in the
    /// frame wrote it: no recorded copy, and no <see cref="GraphicsDevice.WriteTexture"/> the frame lands. Owner thread.
    /// Allocates nothing on the steady path (no recreation, no loss), except the exception; a recreation allocates.
    /// </para>
    /// </remarks>
    public AcquireStatus AcquireSwapchainImage(SwapchainHandle swapchain, out SwapchainImage image) =>
        DeviceFor(nameof(AcquireSwapchainImage)).AcquireSwapchainImage(this, swapchain, out image);

    /// <summary>Begins a render pass of this frame, which renders to the description's attachments.</summary>
    /// <param name="description">The attachments and the label; checked, then copied into the command stream.</param>
    /// <returns>The pass's encoder, valid until its <see cref="RenderPassEncoder.End"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame (<c>default</c>, or a copy from a submitted frame), or a pass is open.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// There are more color attachments than <see cref="GraphicsLimits.MaxColorTargets"/>; an attachment's load or store
    /// operation isn't a <see cref="LoadOp"/> or <see cref="StoreOp"/> member; or the depth clear value isn't from 0 to 1.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// There is no attachment at all; an attachment's view is the null handle; a color attachment's texture lacks
    /// <see cref="TextureUsage.ColorTarget"/> usage, or the depth attachment's lacks
    /// <see cref="TextureUsage.DepthStencilTarget"/>; or the attachments' textures differ in sample count.
    /// </exception>
    /// <exception cref="StaleHandleException">An attachment's view or the label isn't live on the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// <para>
    /// The pass maps to dynamic rendering: the backend begins rendering with the attachments in order, then the depth
    /// one, and with the viewport and scissor covering the whole attachments. One pass is open at a time, and its
    /// <c>End</c> comes before the next pass, a copy or <see cref="GraphicsDevice.SubmitFrame"/>. Inside the pass a bind
    /// group can't bind a view of any attachment's texture. A labelled pass is a debug group and, with
    /// <see cref="GraphicsFeatures.TimestampQueries"/> enabled, gets two timestamp queries (see
    /// <see cref="GraphicsDevice.TryGetPassTimings"/>).
    /// </para>
    /// <para>
    /// The owner-thread and disposal guards come first, then the frame and pass checks, then the description; on a lost
    /// device every check still runs and the pass still opens, but nothing is recorded. Owner thread. Allocates nothing,
    /// except the exceptions, the stream's growth, and the device's attachment and timing lists the first time they are
    /// needed or past the most labelled passes an earlier frame in the slot had.
    /// </para>
    /// </remarks>
    public RenderPassEncoder BeginRenderPass(in RenderPassDescription description) =>
        DeviceFor(nameof(BeginRenderPass)).BeginRenderPass(this, description);

    /// <summary>Begins a compute pass of this frame.</summary>
    /// <param name="label">The pass's label, which names its debug group and its timestamps; <c>default</c> for none.</param>
    /// <returns>The pass's encoder, valid until its <see cref="ComputePassEncoder.End"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame (<c>default</c>, or a copy from a submitted frame), or a pass is open.
    /// </exception>
    /// <exception cref="StaleHandleException"><paramref name="label"/> isn't a label of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Pass order, timestamps, guard order and lost-device behaviour as for <see cref="BeginRenderPass"/>. Owner thread.
    /// Allocates nothing, except the exceptions, the stream's growth, and the slot's timing list past the most labelled
    /// passes an earlier frame in the slot had.
    /// </remarks>
    public ComputePassEncoder BeginComputePass(DebugLabel label = default) =>
        DeviceFor(nameof(BeginComputePass)).BeginComputePass(this, label);

    /// <summary>Opens a debug group in the frame, outside any pass; <see cref="PopDebugGroup"/> closes it before submission.</summary>
    /// <param name="label">The group's name: a label of the device, not <c>default</c>.</param>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame (<c>default</c>, or a copy from a submitted frame), or a pass is open (its
    /// encoder opens groups inside it).
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="label"/> is <c>default(DebugLabel)</c>.</exception>
    /// <exception cref="StaleHandleException"><paramref name="label"/> isn't a label of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Groups nest without a limit and may span passes; they must balance within the frame, so
    /// <see cref="GraphicsDevice.SubmitFrame"/> throws while one is open. Lost-device behaviour as for
    /// <see cref="BeginRenderPass"/>. Owner thread. Allocates nothing, except the exceptions, the stream's growth and, past
    /// the deepest nesting an earlier frame had, the device's label stack.
    /// </remarks>
    public void PushDebugGroup(DebugLabel label) =>
        DeviceFor(nameof(PushDebugGroup)).PassState(FrameNumber, nameof(CommandList) + "." + nameof(PushDebugGroup), out CommandWriter? stream).PushDebugGroup(Frame, label, stream, nameof(CommandList) + "." + nameof(PushDebugGroup));

    /// <summary>Closes the innermost debug group the frame opened outside passes.</summary>
    /// <exception cref="InvalidOperationException">
    /// The list isn't its device's open frame (<c>default</c>, or a copy from a submitted frame), a pass is open, or no
    /// group the list opened is open.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// The record carries the closed group's label. Lost-device behaviour as for <see cref="BeginRenderPass"/>. Owner
    /// thread. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void PopDebugGroup() =>
        DeviceFor(nameof(PopDebugGroup)).PassState(FrameNumber, nameof(CommandList) + "." + nameof(PopDebugGroup), out CommandWriter? stream).PopDebugGroup(Frame, stream, nameof(CommandList) + "." + nameof(PopDebugGroup));

    // The list's device, for a member that needs its open frame; the device checks that the frame is open.
    private GraphicsDevice DeviceFor(string member) => Device ?? throw new InvalidOperationException(
        $"CommandList.{member}: the command list is default and belongs to no frame. Use the one BeginFrame returned.");
}
