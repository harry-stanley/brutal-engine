using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// The host's steady frames with the real debug overlay installed (docs/design/runtime.md section 9): they allocate no
/// managed memory. Runs alone, in <see cref="OverlaySteadyRunsAlone"/>.
/// </summary>
[Collection(nameof(OverlaySteadyRunsAlone))]
public sealed class OverlaySteadyFrameTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SteadyFrames_DoNotAllocate(int framesInFlight)
    {
        _ = RunRealOverlay(40, framesInFlight);
        HostRunResult result = RunRealOverlay(1000, framesInFlight);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.InRange(result.SteadyStateFrames, 990, 999);
    }

    // Hidden until frame 6, so no frame the overlay marks coincides with the device's first frames, in which every slot's
    // labelled-pass list grows past its first 8 entries.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void SteadyFrames_OverlayShownLater_DoNotAllocate(int framesInFlight)
    {
        _ = RunRealOverlay(40, framesInFlight, showAfter: 5);
        HostRunResult result = RunRealOverlay(1000, framesInFlight, showAfter: 5);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.InRange(result.SteadyStateFrames, 990, 999);
    }

    // The real overlay, shown by its toggle key in frame 1, or pressed at the end of frame showAfter, over a device that
    // times ten labelled passes a frame (more than its first tick buffer holds) and finishes each frame as it is
    // submitted; no recorded backend calls.
    private static HostRunResult RunRealOverlay(int frames, int framesInFlight, long showAfter = -1)
    {
        using OverlayRig rig = new() { RealOverlay = true };
        rig.EnableTimestamps();
        rig.Backend.Script.RecordCalls = false;
        DebugLabel[] labels = [];
        OverlayProbe probe = new(rig.Journal)
        {
            Quiet = true,
            OnRecord = (_, commands, _) =>
            {
                foreach (DebugLabel label in labels)
                {
                    commands.BeginComputePass(label).End();
                }
            },
            OnEnd = frame =>
            {
                rig.Device.CompleteFrame((int)(frame.FrameNumber % framesInFlight));
                if (frame.FrameNumber == showAfter)
                {
                    PressToggle(rig.Platform!, frame.Engine.Window!.Id);
                }
            },
        };
        OverlayGame game = new(probe)
        {
            OnInitialize = context =>
            {
                labels = [.. Enumerable.Range(0, 10).Select(i => context.Graphics!.CreateDebugLabel("Pass" + i))];
                if (showAfter < 0)
                {
                    PressToggle(rig.Platform!, context.Window!.Id);
                }

                return Result.Success;
            },
        };

        return rig.Run(game, rig.Options(o => o with { FrameLimit = frames, Graphics = new GraphicsSettings { FramesInFlight = framesInFlight } }));
    }

    // Queues a press of the overlay's toggle key for the window.
    private static void PressToggle(FakePlatform platform, WindowId window) =>
        platform.Enqueue(PlatformEvent.CreateKey(new PlatformEventHeader(PlatformEventKind.KeyDown, window, 1), new KeyEventData(Scancode.Grave, new Keycode('`'), KeyModifiers.None, false)));
}
