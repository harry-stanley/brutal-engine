using System;
using System.Globalization;

namespace BrutalEngine.Runtime.Splash;

/// <summary>What a run presented: splash frames, how long the splash lasted, and the frames after it. Only presented
/// frames count.</summary>
/// <remarks>Promoted unchanged from M0's HelloWindow sample (docs/design/runtime.md section 5). <see cref="Format"/>
/// gives the exit log line <c>splash: X frames over Y.YY s, scene: Z frames</c>. Not thread-safe: the frame loop owns
/// it.</remarks>
internal sealed class SplashStatistics
{
    private long _splashStart;
    private long _splashEnd;

    /// <summary>Gets the number of presented splash frames.</summary>
    public int SplashFrames { get; private set; }

    /// <summary>Gets the number of presented scene frames (the frames after the splash).</summary>
    public int SceneFrames { get; private set; }

    /// <summary>Records a presented frame. Doesn't allocate.</summary>
    /// <param name="splash">Whether the frame showed a splash logo.</param>
    /// <param name="timestamp">The frame's timestamp on the monotonic clock.</param>
    public void Presented(bool splash, long timestamp)
    {
        if (splash)
        {
            if (SplashFrames == 0)
            {
                _splashStart = timestamp;
            }

            SplashFrames++;
        }
        else
        {
            SceneFrames++;
        }

        // The splash lasts until the first scene frame; until then, it has lasted at least to this frame.
        if (SplashFrames > 0 && SceneFrames <= 1)
        {
            _splashEnd = timestamp;
        }
    }

    /// <summary>Gets the time from the first splash frame to the first scene frame, or to the last splash frame if the
    /// scene never started.</summary>
    /// <param name="ticksPerSecond">The clock's frequency.</param>
    /// <returns>The splash duration in seconds, or 0 if no splash frame was presented.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticksPerSecond"/> isn't positive.</exception>
    public double SplashSeconds(long ticksPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerSecond);
        return SplashFrames == 0 ? 0 : (double)(_splashEnd - _splashStart) / ticksPerSecond;
    }

    /// <summary>Formats the statistics for the log, with the invariant culture.</summary>
    /// <param name="ticksPerSecond">The clock's frequency.</param>
    /// <returns><c>splash: X frames over Y.YY s, scene: Z frames</c>. Allocates: call it once, at exit.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticksPerSecond"/> isn't positive.</exception>
    public string Format(long ticksPerSecond) => string.Create(
        CultureInfo.InvariantCulture,
        $"splash: {SplashFrames} frames over {SplashSeconds(ticksPerSecond):F2} s, scene: {SceneFrames} frames");
}
