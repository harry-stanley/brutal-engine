using System;

namespace BrutalEngine.Runtime;

/// <summary>
/// What a frame hook knows about the frame it is called in: its number, its timing, the host's phase and the engine
/// context (docs/design/runtime.md section 4). The host passes one to every <see cref="IFrameModule"/> hook, by
/// <see langword="in"/> reference.
/// </summary>
/// <remarks>
/// <para>
/// Within one frame every hook gets the same values: the host builds the context once, after the frame clock advanced,
/// and before the first hook.
/// </para>
/// <para>
/// Only the host creates one. <c>default(FrameContext)</c> holds frame 0, a default <see cref="FrameTiming"/>,
/// <see cref="HostPhase.Starting"/> and a <see langword="null"/> <see cref="Engine"/>; the host never passes such a
/// value.
/// </para>
/// <para>
/// Immutable: copying it or reading its properties allocates nothing. The values may be read on any thread, but the
/// <see cref="Engine"/> context's members are for the main thread only.
/// </para>
/// </remarks>
public readonly struct FrameContext
{
    /// <summary>Creates the context of one frame.</summary>
    /// <param name="frameNumber">The number of frames that ran before this one.</param>
    /// <param name="timing">What the frame clock measured for this frame.</param>
    /// <param name="phase">The host's phase during this frame.</param>
    /// <param name="engine">The engine context.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frameNumber"/> is negative.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="engine"/> is <see langword="null"/>.</exception>
    internal FrameContext(long frameNumber, FrameTiming timing, HostPhase phase, EngineContext engine)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frameNumber);
        ArgumentNullException.ThrowIfNull(engine);
        FrameNumber = frameNumber;
        Timing = timing;
        Phase = phase;
        Engine = engine;
    }

    /// <summary>The number of frames that ran before this one: 0 in the first frame of the run, then 1, 2 and so on.</summary>
    /// <remarks>
    /// The same count as <see cref="HostRunResult.FramesRun"/>, so a run's last frame has the number
    /// <c>FramesRun - 1</c>.
    /// </remarks>
    public long FrameNumber { get; }

    /// <summary>
    /// What <see cref="FixedStepClock.Advance"/> returned for this frame: the fixed steps the frame simulates, the frame's
    /// delta and <see cref="FrameTiming.Alpha"/> for interpolation.
    /// </summary>
    public FrameTiming Timing { get; }

    /// <summary>The host's phase during this frame (<see cref="EngineContext.Phase"/> when the frame began).</summary>
    public HostPhase Phase { get; }

    /// <summary>The engine context: the same instance the game and every module get.</summary>
    /// <remarks>Its members are for the main thread only, where the host calls every hook.</remarks>
    public EngineContext Engine { get; }
}
