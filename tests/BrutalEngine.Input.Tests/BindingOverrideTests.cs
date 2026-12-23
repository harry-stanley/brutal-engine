using System;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class BindingOverrideTests
{
    // Frames with every way to hold a control, over slots that were changed, added and left without a control.
    [Fact]
    public void Frames_DoNotAllocate()
    {
        ButtonRig rig = new(Parse("game: ~jump key:Space or key:Up; zoom mouse-wheel:X+; steer axis1d=key:A,key:D; turn mouse-wheel:Y"));
        InputService service = rig.Service;
        InputBatch[] batches = [Keys("+W/w +E/w ~E/w wheel=1,2 move=3,4 +mouse:Left"), Keys("-E/w ~W/w -W/w -mouse:Left +J"), Keys("-J")];
        foreach (string call in (string[])["set jump 0 keycode:w", "set jump 1 none", "set jump 2 mouse:Left", "set zoom 0 mouse-wheel:Y+", "set steer 0 Positive key:J", "set turn 0 mouse-delta:X"])
        {
            rig.Call(call);
        }

        ButtonAction jump = service.GetButton("jump");
        ButtonAction zoom = service.GetButton("zoom");
        Axis1DAction steer = service.GetAxis1D("steer");
        Axis1DAction turn = service.GetAxis1D("turn");
        _ = Exercise(4);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        (int presses, float amounts) = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // In a round: a press and two repeats of jump, two notches for zoom, and 1 and 3 from the axes.
        Assert.Equal((5000, 4000f), (presses, amounts));

        (int Presses, float Amounts) Exercise(int rounds)
        {
            (int presses, float amounts) = (0, 0f);
            for (int i = 0; i < rounds; i++)
            {
                foreach (InputBatch batch in batches)
                {
                    service.BeginFrame(batch.Events, TimeSpan.Zero);
                    service.BeginFixedStep();
                    presses += service.Fixed.GetPressCount(jump) + service.Fixed.GetPressCount(zoom);
                    amounts += service.Fixed.GetValue(steer) + service.Frame.GetValue(turn);
                }
            }

            return (presses, amounts);
        }
    }
}
