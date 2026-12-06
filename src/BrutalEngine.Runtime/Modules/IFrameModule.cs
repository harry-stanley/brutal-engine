using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime;

/// <summary>
/// Optional per-frame hooks of a module (docs/design/runtime.md sections 3 and 4): a module that implements this
/// interface as well as <see cref="IEngineModule"/> is called in each frame of the loop.
/// </summary>
/// <remarks>
/// <para>
/// <b>Who is called.</b> Every module that has started (<see cref="ModuleState.Started"/>) and implements this interface,
/// in start order. A module that is degraded, never started or has stopped gets no hook. The registry builds the list
/// once, when the modules start, so calling the hooks allocates nothing.
/// </para>
/// <para>
/// <b>When.</b> In each frame, <see cref="BeginFrame"/> comes right after the platform's event pump, so
/// <see cref="Platform.IPlatform.Events"/> holds that pump's batch (valid only until the next pump); then the world's
/// schedules run; <see cref="EndFrame"/> ends the frame. <see cref="Extract"/>, <see cref="Prepare"/> and
/// <see cref="Record"/> belong to frames that render: a run without a surface
/// (<see cref="Platform.HeadlessMode.NoSurface"/>) never calls them.
/// </para>
/// <para>
/// <b>Rules.</b> Every hook is called on the main thread. Hooks run in steady-state frames, so they shouldn't allocate.
/// An exception from a hook isn't caught: the modules after it aren't called, and it propagates out of the host's run
/// unchanged, as an exception from any game or module code does.
/// </para>
/// </remarks>
public interface IFrameModule
{
    /// <summary>Begins a frame, right after the platform's event pump: for example, to snapshot input.</summary>
    /// <param name="frame">The frame.</param>
    /// <remarks><see cref="Platform.IPlatform.Events"/> (through <see cref="FrameContext.Engine"/>) holds this frame's events.</remarks>
    public void BeginFrame(in FrameContext frame);

    /// <summary>Copies what the frame renders out of the world: the only phase that reads the world for rendering.</summary>
    /// <param name="frame">The frame; <see cref="FrameTiming.Alpha"/> interpolates between the last two fixed states.</param>
    public void Extract(in FrameContext frame);

    /// <summary>Prepares the frame's GPU data from what <see cref="Extract"/> copied, before the swapchain image is acquired.</summary>
    /// <param name="frame">The frame.</param>
    public void Prepare(in FrameContext frame);

    /// <summary>Records the module's rendering into the frame's command list.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="commands">The frame's command list. Valid only during this call.</param>
    /// <param name="target">The swapchain image and the status of its acquire.</param>
    public void Record(in FrameContext frame, CommandList commands, in RenderTarget target);

    /// <summary>Ends a frame, after the frame's simulation and its wait or submit: for example, to complete asynchronous loads.</summary>
    /// <param name="frame">The frame: the same values <see cref="BeginFrame"/> got.</param>
    public void EndFrame(in FrameContext frame);
}
