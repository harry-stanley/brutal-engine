namespace SpriteStress.Benchmark;

/// <summary>What the benchmark measured for one frame (README, "Benchmark"). A missing time is <see cref="double.NaN"/>.</summary>
/// <param name="DeviceFrame">The graphics device's number for the frame, or -1 without a graphics device.</param>
/// <param name="SimulationMilliseconds">The time the frame's schedules took to run, in milliseconds.</param>
/// <param name="RenderMilliseconds">
/// The CPU time from the modules' <c>Extract</c> to their <c>EndFrame</c>, in milliseconds; NaN without a graphics device.
/// </param>
/// <param name="GpuMilliseconds">
/// The GPU time of the frame's labelled passes, in milliseconds; NaN until the device reported it, and when it never did.
/// </param>
/// <remarks>A plain immutable value; nothing allocates.</remarks>
internal readonly record struct FrameSample(long DeviceFrame, double SimulationMilliseconds, double RenderMilliseconds, double GpuMilliseconds)
{
    /// <summary>The frame's CPU time: the simulation time plus the render time when there is one.</summary>
    public double CpuMilliseconds => SimulationMilliseconds + (double.IsNaN(RenderMilliseconds) ? 0 : RenderMilliseconds);
}
