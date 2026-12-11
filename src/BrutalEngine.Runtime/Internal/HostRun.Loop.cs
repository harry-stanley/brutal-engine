using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The frame loop of docs/design/runtime.md section 4, "One frame". A run with a splash starts in the Splash phase (no
// schedule, no module rendering) and switches to Running once the splash completes; one without starts in Running. With
// a window, each frame renders and the present paces the loop; without a surface, the loop paces itself by waiting for
// events. Every pump is followed by
// the frame modules' BeginFrame, so they see each batch while it is valid (until the next pump), also while the main
// window is minimised and the loop waits instead of running frames. Each frame's managed allocations are measured from
// before its pump to after its device-loss check, and added to the steady-state total unless the frame is non-steady
// (section 4, "Zero allocation"); a minimised wait isn't a frame and isn't measured.
internal sealed partial class HostRun
{
    // How long one wait for events lasts while the main window is minimised: 1 s.
    private const long MinimisedWaitTicks = TimeSpan.TicksPerSecond;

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

        // The loop schedules, built at initialisation, and the meter that starts from their system counts.
        ScheduleCollection schedules = world.Schedules;
        Schedule fixedUpdate = schedules[ScheduleLabel.FixedUpdate];
        Schedule update = schedules[ScheduleLabel.Update];
        Schedule postUpdate = schedules[ScheduleLabel.PostUpdate];
        SteadyFrameMeter meter = _meter = new([fixedUpdate.SystemCount, update.SystemCount, postUpdate.SystemCount]);

        // Start-up and initialisation time isn't simulated: the first frame measures from here.
        _step = HostStep.Running;
        SetPhase(_splash is null ? HostPhase.Running : HostPhase.Splash);
        frameClock.Rebase(clock.GetTimestamp());
        while (fatal is null && !context.ExitRequested && (frameLimit is null || _framesRun < frameLimit))
        {
            meter.BeginFrame();
            PlatformEventBatch batch = platform.PumpEvents();
            if (EndsRun(batch, mainWindow))
            {
                context.RequestExit();
            }

            // A display event rebuilds the platform's display list, which allocates.
            if (HasDisplayEvent(batch))
            {
                meter.MarkNonSteady();
            }

            // A press asks to end the current logo; once the last logo has ended, the game starts before this frame.
            if (context.Phase == HostPhase.Splash)
            {
                if (HasPress(batch))
                {
                    _splash!.Skip();
                }

                if (_splash!.IsComplete && (fatal = EnterRunning(frameClock, clock)) is not null)
                {
                    break;
                }
            }

            if (IsMinimised(_window))
            {
                // No frame: the modules see the batch, then the loop waits for the restore. The paused time is dropped,
                // not simulated or clamped into a spiral, and the iteration isn't counted as a frame.
                FrameContext paused = new(_framesRun, default, context.Phase, context);
                modules.BeginFrame(in paused);
                modules.EndFrame(in paused);
                if (!context.ExitRequested)
                {
                    _ = platform.WaitForEvents(TimeSpan.FromTicks(MinimisedWaitTicks));
                }

                // A mark made while paused belongs to this iteration, which isn't measured, not to the next frame. The wait
                // presented nothing, so the splash's next present credits 0.
                _ = context.ConsumeFrameNonSteady();
                _splash?.EndFrame(false, 0);
                frameClock.Rebase(clock.GetTimestamp());
                continue;
            }

            // A swapchain whose recreation a minimised window cancelled is created once the window is restored.
            if (_graphics is { } restored && _swapchain.IsNull && (fatal = CreateSwapchainAgain(restored)) is not null)
            {
                break;
            }

            long frameTimestamp = clock.GetTimestamp();
            FrameTiming timing = frameClock.Advance(frameTimestamp);
            _frameTimes.Add(timing.Delta);
            FrameContext frame = new(_framesRun, timing, context.Phase, context);
            modules.BeginFrame(in frame);

            // The game isn't initialised during the splash, so no schedule runs.
            if (frame.Phase == HostPhase.Running)
            {
                for (int step = 0; step < timing.Steps; step++)
                {
                    RunSchedule(meter, fixedUpdate, 0, frameClock.FixedDelta);
                }

                RunSchedule(meter, update, 1, timing.Delta);
                RunSchedule(meter, postUpdate, 2, timing.Delta);
            }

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

            // A loss is handled once its frame has completed, before the next one: recovered, or the end of the run. Either
            // allocates, so the frame is non-steady.
            if (_graphics?.IsLost == true)
            {
                meter.MarkNonSteady();
            }

            if (fatal is null && _deviceLoss?.AfterFrame() is { } lost)
            {
                fatal = lost;
                _abandonGpu = _deviceLoss.TimedOut;
                WriteCrashReport(lost, frame.FrameNumber);
            }

            meter.EndFrame(frame.Phase, context.ConsumeFrameNonSteady());
        }

        return fatal;
    }

    // One rendered frame: the device's frame begins, the modules extract and prepare, the swapchain image is acquired
    // (after Prepare: only Record needs it), the modules record into it in start order, then the debug overlay, and the
    // frame is submitted, also
    // without an image; on a lost device too, whose frame calls are no-ops. A lost surface makes the host destroy and
    // recreate the swapchain after the submit, unless the device is lost (recovery gives it a new surface); a failed
    // recreation is fatal (a Running failure) unless a minimised main window cancelled it. Allocates nothing unless it
    // recreates the swapchain: the device's recreation (Recreated, or Skipped after a recreation) or the host's (a lost
    // surface) makes the frame non-steady. In a splash frame only the splash's current logo records, into an acquired
    // image; after the submit the splash learns whether the frame presented, and a logo that can't record is fatal.
    private HostFailure? Render(GraphicsDevice graphics, ModuleRegistry modules, in FrameContext frame)
    {
        bool splash = frame.Phase == HostPhase.Splash;
        _ = graphics.BeginFrame(out CommandList commands);
        if (!splash)
        {
            modules.Extract(in frame);
            modules.Prepare(in frame);
        }

        AcquireStatus status = commands.AcquireSwapchainImage(_swapchain, out SwapchainImage image);
        if (status is AcquireStatus.Recreated or AcquireStatus.Skipped)
        {
            _meter!.MarkNonSteady();
        }

        bool hasImage = status is AcquireStatus.Acquired or AcquireStatus.Recreated;
        Result recorded = splash && hasImage ? _splash!.Record(commands, in image) : Result.Success;
        if (!splash)
        {
            RenderTarget target = new(status, image);
            modules.Record(in frame, commands, in target);

            // The overlay records after every other module, so it draws on top; never over the splash. The switch is read
            // here too, so release builds keep no call into the overlay's module.
            if (RuntimeFeatures.IsDevelopmentBuild && _overlay is { } overlay)
            {
                overlay.RecordLast(in frame, commands, in target);
            }
        }

        bool presented = graphics.SubmitFrame(commands) == FrameStatus.Ready && hasImage;
        _splash?.EndFrame(presented, _platform!.Clock.GetTimestamp());
        if (recorded.TryGetError(out EngineError error))
        {
            return new HostFailure(HostStep.Splash, error);
        }

        return status == AcquireStatus.SurfaceLost && !graphics.IsLost ? RecreateSwapchain(graphics) : null;
    }

    // The splash has completed: its renderers are disposed, the game is initialised (the GameInitialize step, whose
    // failure ends the run), the frame clock is rebased so initialisation time isn't simulated, and the phase switches to
    // Running. Allocates; the frame that follows is the first of its phase, so it is non-steady.
    private HostFailure? EnterRunning(FixedStepClock frameClock, TimeProvider clock)
    {
        _splash!.Dispose();
        HostFailure? failed = Step(HostStep.GameInitialize, InitializeGame);
        if (failed is null)
        {
            frameClock.Rebase(clock.GetTimestamp());
            _step = HostStep.Running;
            SetPhase(HostPhase.Running);
        }

        return failed;
    }

    // Destroys the main window's lost swapchain and creates it again; on failure the run has no swapchain left to destroy.
    private HostFailure? RecreateSwapchain(GraphicsDevice graphics)
    {
        graphics.Destroy(_swapchain);
        _swapchain = default;
        _context!.Swapchain = default;
        return CreateSwapchainAgain(graphics);
    }

    // Creates the main window's swapchain in place of a destroyed one. A creation that is Cancelled while the main window
    // is minimised leaves the run without a swapchain until the restore; any other failure is fatal. Allocates, so the
    // frame is non-steady whatever the result.
    private HostFailure? CreateSwapchainAgain(GraphicsDevice graphics)
    {
        _meter!.MarkNonSteady();
        Result<SwapchainHandle> created = CreateMainSwapchain(graphics);
        if (!created.TryGetValue(out SwapchainHandle swapchain))
        {
            return created.Error.Kind == ErrorKind.Cancelled && IsMinimised(_window) ? null : new HostFailure(HostStep.Running, created.Error);
        }

        _swapchain = swapchain;
        _context!.Swapchain = swapchain;
        return null;
    }

    // Runs a loop schedule once the meter has compared its system count with its count before its previous run.
    private static void RunSchedule(SteadyFrameMeter meter, Schedule schedule, int slot, TimeSpan delta)
    {
        meter.BeforeScheduleRun(slot, schedule.SystemCount);
        schedule.Run(delta);
    }

    // Whether the main window is minimised: its state says so, or a side of its pixel size is zero. False without one.
    private static bool IsMinimised(IWindow? window) =>
        window is not null && ((window.State & WindowState.Minimized) != 0 || window.PixelSize.Width == 0 || window.PixelSize.Height == 0);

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

    // Whether the batch has a key press or a mouse button press, which asks to end the current splash logo.
    private static bool HasPress(PlatformEventBatch batch)
    {
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (platformEvent.Kind is PlatformEventKind.KeyDown or PlatformEventKind.MouseButtonDown)
            {
                return true;
            }
        }

        return false;
    }

    // Whether the batch has a display event (DisplayAdded, DisplayRemoved, DisplayContentScaleChanged or
    // DisplayCurrentModeChanged): the platform rebuilt its display list for it.
    private static bool HasDisplayEvent(PlatformEventBatch batch)
    {
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (platformEvent.Kind is PlatformEventKind.DisplayAdded or PlatformEventKind.DisplayRemoved
                or PlatformEventKind.DisplayContentScaleChanged or PlatformEventKind.DisplayCurrentModeChanged)
            {
                return true;
            }
        }

        return false;
    }
}
