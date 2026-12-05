using System;
using BrutalEngine.Platform;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The frame loop of docs/design/runtime.md section 4, "One frame", for a run without a surface: no splash, so the run
// goes straight to the Running phase; no rendering, so the loop paces itself by waiting for events.
internal sealed partial class HostRun
{
    // Runs frames until an exit is requested (RequestExit, or QuitRequested pumped) or FrameLimit frames ran. A frame
    // always completes: an exit requested during it ends the loop after it.
    private void RunFrames()
    {
        EngineContext context = _context!;
        IPlatform platform = _platform!;
        EcsWorld world = _world!;
        FixedStepClock frameClock = _frameClock!;
        TimeProvider clock = platform.Clock;
        int? frameLimit = _options.FrameLimit;

        // Start-up and initialisation time isn't simulated: the first frame measures from here.
        context.SetPhase(HostPhase.Running);
        frameClock.Rebase(clock.GetTimestamp());
        while (!context.ExitRequested && (frameLimit is null || _framesRun < frameLimit))
        {
            if (HasQuitRequest(platform.PumpEvents()))
            {
                context.RequestExit();
            }

            FrameTiming timing = frameClock.Advance(clock.GetTimestamp());
            for (int step = 0; step < timing.Steps; step++)
            {
                world.RunSchedule(ScheduleLabel.FixedUpdate, frameClock.FixedDelta);
            }

            world.RunSchedule(ScheduleLabel.Update, timing.Delta);
            world.RunSchedule(ScheduleLabel.PostUpdate, timing.Delta);

            // Sleep until the next fixed step is due, or an event arrives: the remaining fraction of a step, rounded up
            // so the next frame doesn't wake just short of it.
            _ = platform.WaitForEvents(TimeSpan.FromTicks((long)Math.Ceiling((1.0 - timing.Alpha) * frameClock.FixedDelta.Ticks)));
            _framesRun++;
        }
    }

    private static bool HasQuitRequest(PlatformEventBatch batch)
    {
        foreach (ref readonly PlatformEvent platformEvent in batch.Events)
        {
            if (platformEvent.Kind == PlatformEventKind.QuitRequested)
            {
                return true;
            }
        }

        return false;
    }
}
