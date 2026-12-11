using System;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class TimingPanelModelTests
{
    [Fact]
    public void MinAverageMax_PartlyFilledRing()
    {
        var model = new TimingPanelModel(16);

        Push(model, 20, 10, 30);
        FrameSummary frame = model.Summarise();

        // Over the 3 deltas pushed, not the ring's 16 slots.
        Assert.Equal(10, frame.MinMilliseconds);
        Assert.Equal(20, frame.AverageMilliseconds);
        Assert.Equal(30, frame.MaxMilliseconds);
        Assert.Equal(3, frame.Frames);
        Assert.Equal([20f, 10f, 30f], model.Deltas.ToArray());
        Assert.Equal(0, model.Offset);
    }

    [Fact]
    public void MinAverageMax_WrappedRing()
    {
        var model = new TimingPanelModel(16);

        // 1 to 20 ms: the first 4 (1-4 ms) are overwritten, leaving 5-20 ms.
        for (int ms = 1; ms <= 20; ms++)
        {
            model.Push(TimeSpan.FromMilliseconds(ms));
        }

        FrameSummary frame = model.Summarise();

        Assert.Equal(5, frame.MinMilliseconds);
        Assert.Equal(12.5, frame.AverageMilliseconds);
        Assert.Equal(20, frame.MaxMilliseconds);
        Assert.Equal(16, frame.Frames);

        // The graph reads oldest first from the offset: 5 ms sits where 1 ms was, after 17-20 ms at slots 0-3.
        Assert.Equal(16, model.Deltas.Length);
        Assert.Equal(4, model.Offset);
        Assert.Equal(5f, model.Deltas[model.Offset]);
        Assert.Equal(20f, model.Deltas[model.Offset - 1]);
    }

    [Fact]
    public void MinAverageMax_EmptyRing_AllZero()
    {
        var model = new TimingPanelModel(16);

        Assert.Equal(default, model.Summarise());
        Assert.Equal(0, model.Deltas.Length);
    }

    [Fact]
    public void MinAverageMax_RingOfOneValue()
    {
        var model = new TimingPanelModel(16);

        Push(model, 7);

        FrameSummary frame = model.Summarise();
        Assert.Equal((7d, 7d, 7d), (frame.MinMilliseconds, frame.AverageMilliseconds, frame.MaxMilliseconds));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(240)]
    public void Capacity_IsTheGivenHistory(int capacity)
    {
        var model = new TimingPanelModel(capacity);

        for (int i = 0; i < capacity + 3; i++)
        {
            model.Push(TimeSpan.FromMilliseconds(1));
        }

        Assert.Equal(capacity, model.Capacity);
        Assert.Equal(capacity, model.Count);
        Assert.Equal(3, model.Offset);
    }

    [Fact]
    public void LastDelta_MillisecondsAndFps()
    {
        var model = new TimingPanelModel(16);

        // The last delta is exact, not the history's float: 1/60 s is 166,666 ticks.
        Push(model, 40);
        model.Push(TimeSpan.FromTicks(166_666));
        FrameSummary frame = model.Summarise();

        Assert.Equal(16.6666, frame.LastMilliseconds);
        Assert.Equal(1000 / 16.6666, frame.Fps);
    }

    [Fact]
    public void LastDelta_Zero_ShowsNoRate()
    {
        var model = new TimingPanelModel(16);

        Push(model, 20, 0);
        FrameSummary frame = model.Summarise();

        Assert.Equal(0, frame.LastMilliseconds);
        Assert.Equal(0, frame.Fps);
        Assert.Equal(0, frame.MinMilliseconds);
        Assert.Equal(10, frame.AverageMilliseconds);
    }

    [Fact]
    public void StepsAndSpiral_Shown()
    {
        // The window writes them as given; drawn through Layout, they reach the text buffer in this order.
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);

        overlay.Layout(new OverlayStats { FixedSteps = 3, SpiralCount = 12_345_678_901 });

        Assert.Contains("Fixed steps 3, spiral frames 12345678901", TimingText.Lines(overlay));
    }

    [Fact]
    public void Schedules_InExecutionOrderWithSum()
    {
        SystemTiming[] systems = [new("Move", Ms(1.5)), new("Collide", Ms(0.25)), new("Animate", Ms(3))];
        var schedule = new OverlayScheduleTimings("Update", 1, systems);

        ScheduleSummary summary = TimingPanelModel.Summarise(schedule);

        Assert.Equal(new ScheduleSummary("Update", 1, false, 3, 4.75), summary);
        Assert.Equal(new SystemRow("Move", 1.5), TimingPanelModel.System(schedule, 0));
        Assert.Equal(new SystemRow("Collide", 0.25), TimingPanelModel.System(schedule, 1));
        Assert.Equal(new SystemRow("Animate", 3), TimingPanelModel.System(schedule, 2));
    }

    [Fact]
    public void Schedules_NoSystems_SumZero()
    {
        ScheduleSummary summary = TimingPanelModel.Summarise(new OverlayScheduleTimings("PostUpdate", 2, ReadOnlyMemory<SystemTiming>.Empty));

        Assert.Equal(new ScheduleSummary("PostUpdate", 2, false, 0, 0), summary);
    }

    [Fact]
    public void Schedules_DrawnInOrderWithSum()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        OverlayScheduleTimings[] schedules =
        [
            new("Update", 1, new SystemTiming[] { new("Move", Ms(1.5)), new("Collide", Ms(0.25)) }),
            new("PostUpdate", 2, new SystemTiming[] { new("Transforms", Ms(0.5)) }),
        ];

        overlay.Layout(new OverlayStats { Schedules = schedules });

        string[] lines = TimingText.Lines(overlay);
        int update = Array.IndexOf(lines, "Update: 1 run, times (ms)");
        Assert.True(update > 0, string.Join(" | ", lines));
        // The GPU part follows the schedules: with default stats, its one-line state.
        Assert.Equal(["Move", "1.50", "Collide", "0.25", "Total", "1.75", "PostUpdate: 2 runs, times (ms)", "Transforms", "0.50", "Total", "0.50", "GPU timing unavailable"], lines[(update + 1)..]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    [InlineData(0)]
    public void FixedUpdate_LabelledAsLastStep(int runs)
    {
        SystemTiming[] systems = [new("Physics", Ms(2))];

        ScheduleSummary fixedUpdate = TimingPanelModel.Summarise(new OverlayScheduleTimings(ScheduleLabel.FixedUpdate.Name, runs, systems));
        ScheduleSummary update = TimingPanelModel.Summarise(new OverlayScheduleTimings(ScheduleLabel.Update.Name, runs, systems));
        ScheduleSummary otherCase = TimingPanelModel.Summarise(new OverlayScheduleTimings("fixedupdate", runs, systems));

        Assert.True(fixedUpdate.LastStep);
        Assert.False(update.LastStep);
        Assert.False(otherCase.LastStep);
    }

    [Fact]
    public void FixedUpdate_DrawnWithLastStepLabel()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        OverlayScheduleTimings[] schedules = [new("FixedUpdate", 3, new SystemTiming[] { new("Physics", Ms(2)) })];

        overlay.Layout(new OverlayStats { Schedules = schedules });

        Assert.Contains("FixedUpdate: 3 runs, last step's times (ms)", TimingText.Lines(overlay));
    }

    [Fact]
    public void Frame_DrawnWithLastDeltaAndHistory()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(10));
        overlay.Layout(default);
        fixture.Frame(overlay, TimeSpan.FromMilliseconds(40));

        overlay.Layout(default);

        string[] lines = TimingText.Lines(overlay);
        Assert.Equal("Frame 40.00 ms, 25.00 fps", lines[0]);
        Assert.Equal("Min 10.00, avg 25.00, max 40.00 ms over 2 frames", lines[1]);
    }

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromTicks((long)(milliseconds * TimeSpan.TicksPerMillisecond));

    private static void Push(TimingPanelModel model, params int[] milliseconds)
    {
        foreach (int ms in milliseconds)
        {
            model.Push(TimeSpan.FromMilliseconds(ms));
        }
    }
}
