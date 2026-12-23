using System;

namespace BrutalEngine.Audio.Mixing;

/// <summary>What the effects that follow a bus's level have in common (docs/design/audio.md section 3, "The DSP set").</summary>
/// <remarks>Pure functions, safe on any thread. They allocate nothing.</remarks>
internal static class Dynamics
{
    /// <summary>Gets the level of a frame, which is that of its louder side, so that both sides get the same gain.</summary>
    /// <param name="left">The left sample.</param>
    /// <param name="right">The right sample.</param>
    /// <returns>The larger magnitude. A sample that is NaN or infinite counts as 0, so it turns nothing down.</returns>
    internal static float Peak(float left, float right) =>
        Math.Max(float.IsFinite(left) ? Math.Abs(left) : 0f, float.IsFinite(right) ? Math.Abs(right) : 0f);

    /// <summary>
    /// Gets what is left, after one frame, of the distance to a value that is approached with a time constant: after that
    /// time 1 / e of it, 36.8 %.
    /// </summary>
    /// <param name="milliseconds">The time constant, above 0.</param>
    /// <param name="sampleRate">The mixer's sample rate, in Hz.</param>
    /// <returns>A factor between 0 and 1.</returns>
    internal static double Smoothing(double milliseconds, int sampleRate) => Math.Exp(-1_000 / (milliseconds * sampleRate));
}
