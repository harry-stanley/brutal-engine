using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime;

/// <summary>
/// The swapchain image a frame records into, with the status of its acquire (docs/design/runtime.md section 4). It is
/// passed to <see cref="IFrameModule.Record"/> by <see langword="in"/> reference.
/// </summary>
/// <param name="Status">
/// What acquiring the image reported. Only <see cref="AcquireStatus.Acquired"/> and <see cref="AcquireStatus.Recreated"/>
/// come with an image; <see cref="AcquireStatus.Recreated"/> also means the swapchain was recreated, so a module resizes
/// the targets that depend on it.
/// </param>
/// <param name="Image">
/// The acquired image. Valid only when <paramref name="Status"/> is <see cref="AcquireStatus.Acquired"/> or
/// <see cref="AcquireStatus.Recreated"/>, and only for the frame it was acquired in.
/// </param>
/// <remarks>
/// Plain immutable data: safe to share between threads.
/// </remarks>
public readonly record struct RenderTarget(AcquireStatus Status, SwapchainImage Image);
