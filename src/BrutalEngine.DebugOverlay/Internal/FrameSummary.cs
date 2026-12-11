namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>The frame part of the timings window (<see cref="TimingPanelModel.Summarise()"/>), in milliseconds.</summary>
/// <param name="LastMilliseconds">The last frame's delta.</param>
/// <param name="Fps">The last delta's rate in frames per second; 0 when the delta isn't positive.</param>
/// <param name="MinMilliseconds">The smallest delta in the history.</param>
/// <param name="AverageMilliseconds">The mean of the deltas in the history.</param>
/// <param name="MaxMilliseconds">The largest delta in the history.</param>
/// <param name="Frames">The number of deltas in the history.</param>
internal readonly record struct FrameSummary(
    double LastMilliseconds, double Fps, double MinMilliseconds, double AverageMilliseconds, double MaxMilliseconds, int Frames);
