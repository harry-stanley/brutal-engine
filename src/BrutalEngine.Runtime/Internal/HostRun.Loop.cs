using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The frame loop of docs/design/runtime.md section 4, "One frame". There is no splash yet, so the run goes straight to
// the Running phase. With a window, each frame renders through the frame modules' Extract, Prepare and Record phases and
// the present paces the loop; without a surface, the loop paces itself by waiting for events. Every pump is followed by
// the frame modules' BeginFrame, so they see each batch while it is valid (until the next pump).
internal sealed partial class HostRun
{
    // Runs frames until an exit is requested (RequestExit; QuitRequested, or WindowCloseRequested for the main window,
    // pumped) or FrameLimit frames ran. A frame always completes: an exit requested during it, or a fatal failure from
    // it, ends the loop after it. Returns that failure, or null.
    private HostFailure? RunFrames()
    {
        EngineContext context = _context!;
        IPlatform platform = _platform!;
        EcsWorld world = _world!;
        ModuleRegistry modules = context.Modules;
        FixedStepClock frameClock = _frameClock!;
        TimeProvider clock = platform.Clock;
        int? frameLimit = _options.FrameLimit;
        WindowId? mainWindow = _window?.Id;
        HostFailure? fatal = null;

        // Start-up and initialisation time isn't simulated: the first frame measures from here.
        context.SetPhase(HostPhase.Running);
        frameClock.Rebase(clock.GetTimestamp());
        while (fatal is null && !context.ExitRequested && (frameLimit is null || _framesRun < frameLimit))
        {
            if (EndsRun(platform.PumpEvents(), mainWindow))
            {
                context.RequestExit();
            }

            long frameTimestamp = clock.GetTimestamp();
            FrameTiming timing = frameClock.Advance(frameTimestamp);
            FrameContext frame = new(_framesRun, timing, context.Phase, context);
            modules.BeginFrame(in frame);
            for (int step = 0; step < timing.Steps; step++)
            {
                world.RunSchedule(ScheduleLabel.FixedUpdate, frameClock.FixedDelta);
            }

            world.RunSchedule(ScheduleLabel.Update, timing.Delta);
            world.RunSchedule(ScheduleLabel.PostUpdate, timing.Delta);
            if (_graphics is { } graphics)
            {
                fatal = Render(graphics, modules, in frame);
            }
            else
            {
                // Sleep until the next fixed step is due, or an event arrives: the fraction of a step that remained at
                // the frame's timestamp, rounded up so the next frame doesn't wake just short of it, less the time the
                // frame has spent since. A frame that took longer than that waits zero, which only checks for events:
                // never negative, so never an infinite wait.
                long remaining = (long)Math.Ceiling((1.0 - timing.Alpha) * frameClock.FixedDelta.Ticks);
                long wait = Math.Max(0, remaining - clock.GetElapsedTime(frameTimestamp).Ticks);
                _ = platform.WaitForEvents(TimeSpan.FromTicks(wait));
            }

            modules.EndFrame(in frame);
            _framesRun++;
        }

        return fatal;
    }

    // One rendered frame: the device's frame begins, the modules extract and prepare, the swapchain image is acquired
    // (after Prepare: only Record needs it), the modules record into it in start order, and the frame is submitted, also
    // without an image. A lost surface makes the host destroy and recreate the swapchain after the submit; a failed
    // recreation is fatal (a Running failure). Allocates nothing unless it recreates the swapchain.
    private HostFailure? Render(GraphicsDevice graphics, ModuleRegistry modules, in FrameContext frame)
    {
        // TODO(#368): handle DeviceLost from BeginFrame, the acquire and SubmitFrame.
        _ = graphics.BeginFrame(out CommandList commands);
        modules.Extract(in frame);
        modules.Prepare(in frame);
        AcquireStatus status = commands.AcquireSwapchainImage(_swapchain, out SwapchainImage image);
        RenderTarget target = new(status, image);
        modules.Record(in frame, commands, in target);
        _ = graphics.SubmitFrame(commands);
        return status == AcquireStatus.SurfaceLost ? RecreateSwapchain(graphics) : null;
    }

    // Destroys the main window's lost swapchain and creates it again; on failure the run has no swapchain left to destroy.
    private HostFailure? RecreateSwapchain(GraphicsDevice graphics)
    {
        EngineContext context = _context!;
        graphics.Destroy(_swapchain);
        _swapchain = default;
        context.Swapchain = default;
        Result<SwapchainHandle> created = CreateMainSwapchain(graphics);
        if (!created.TryGetValue(out SwapchainHandle swapchain))
        {
            return new HostFailure(HostStep.Running, created.Error);
        }

        _swapchain = swapchain;
        context.Swapchain = swapchain;
        return null;
    }

    // Whether the batch asks to end the run: a quit request, or a close request for the main window (another window's
    // close request is the game's to handle).
    private static bool EndsRun(PlatformEventBatch batch, WindowId? mainWindow)
    {
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (platformEvent.Kind == PlatformEventKind.QuitRequested
                || (platformEvent.Kind == PlatformEventKind.WindowCloseRequested && platformEvent.Window == mainWindow))
            {
                return true;
            }
        }

        return false;
    }
}
