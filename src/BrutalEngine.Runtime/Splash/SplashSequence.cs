using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// A run's splash (docs/design/runtime.md section 5): the BRUTAL logo, then the game's logos in order, each with its own
/// <see cref="SplashTimeline"/> and <see cref="SplashRenderer"/>, and the <see cref="SplashStatistics"/> of the whole run.
/// </summary>
/// <remarks>
/// Owner thread of the device; not thread-safe. Owns its renderers: dispose it before the device. Creation allocates;
/// <see cref="Record"/> (as <see cref="SplashRenderer.Record"/> documents), <see cref="EndFrame"/> and
/// <see cref="Skip"/> allocate nothing.
/// </remarks>
internal sealed class SplashSequence : IDisposable
{
    private readonly SplashRenderer[] _renderers;
    private readonly SplashTimeline[] _timelines;

    // The current logo's index (the logo count once complete), and whether the last frame presented that logo.
    private int _current;
    private bool _chained;

    private SplashSequence(SplashRenderer[] renderers, SplashTimeline[] timelines)
    {
        _renderers = renderers;
        _timelines = timelines;
    }

    /// <summary>Gets the run's splash and scene frame counts, for the exit log line.</summary>
    public SplashStatistics Statistics { get; } = new();

    /// <summary>Gets a value indicating whether every logo has ended. Once <see langword="true"/>, it stays so.</summary>
    public bool IsComplete => _current == _timelines.Length;

    /// <summary>
    /// Creates the timelines and the renderers of the BRUTAL logo (<see cref="BuiltInLogos.Brutal"/>) and of each game
    /// logo, in that order; each game logo's renderer is capped at the BRUTAL logo's area
    /// (<see cref="SplashRenderer.AreaCap"/>).
    /// </summary>
    /// <param name="device">The device. Not owned.</param>
    /// <param name="format">The swapchain's format, one of the four <see cref="SplashRenderer.Create"/> takes.</param>
    /// <param name="options">The splash's options, already validated.</param>
    /// <param name="ticksPerSecond">
    /// The present clock's frequency for windowed timelines; <see langword="null"/> for an
    /// <see cref="Platform.HeadlessMode.Offscreen"/> run, whose timelines count presented frames.
    /// </param>
    /// <param name="createRenderer">Creates each logo's renderer: <see cref="SplashRenderer.Create"/> outside tests.</param>
    /// <returns>
    /// The sequence, owned by the caller; or the first renderer's failure, after disposing the renderers already made.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A duration is too long to count in the clock's ticks; nothing is created.
    /// </exception>
    public static Result<SplashSequence> Create(
        GraphicsDevice device,
        TextureFormat format,
        SplashOptions options,
        long? ticksPerSecond,
        Func<GraphicsDevice, SplashLogo, TextureFormat, Result<SplashRenderer>> createRenderer)
    {
        int count = options.GameLogos.Count + 1;
        SplashLogo brutal = BuiltInLogos.Brutal;
        var timelines = new SplashTimeline[count];
        for (int i = 0; i < count; i++)
        {
            TimeSpan duration = i == 0 ? options.BrutalLogoDuration : options.GameLogoDuration;
            timelines[i] = ticksPerSecond is { } frequency
                ? SplashTimeline.Windowed(duration, frequency, isBrutalLogo: i == 0)
                : SplashTimeline.Headless(duration, isBrutalLogo: i == 0);
        }

        var renderers = new SplashRenderer[count];
        for (int i = 0; i < count; i++)
        {
            Result<SplashRenderer> created = createRenderer(device, i == 0 ? brutal : options.GameLogos[i - 1], format);
            if (!created.TryGetValue(out SplashRenderer? renderer))
            {
                DisposeAll(renderers.AsSpan(0, i));
                return created.Error;
            }

            renderer.AreaCap = i == 0 ? null : new PixelSize(brutal.Width, brutal.Height);
            renderers[i] = renderer;
        }

        return new SplashSequence(renderers, timelines);
    }

    /// <summary>Records the current logo into the frame's acquired swapchain image; only before completion.</summary>
    /// <param name="commands">The open frame's command list.</param>
    /// <param name="image">The image the frame acquired (its acquire returned Acquired or Recreated).</param>
    /// <returns>Success, or <see cref="SplashRenderer.Record"/>'s failure.</returns>
    public Result Record(CommandList commands, in SwapchainImage image) =>
        _renderers[_current].Record(commands, image.View, new PixelSize(image.Width, image.Height), image.Format);

    /// <summary>
    /// Reports a frame's outcome, or a minimised wait (not presented). A presented frame before completion credits the
    /// current logo, chained to the previous frame only if that one presented too; the logo ends once its timeline is
    /// complete, and the next starts at its own first present, which credits 0. After completion a presented frame counts
    /// as a scene frame.
    /// </summary>
    /// <param name="presented">
    /// Whether the frame presented: its acquire returned Acquired or Recreated and its submit returned
    /// <see cref="FrameStatus.Ready"/>.
    /// </param>
    /// <param name="timestamp">The present clock read after the submit; ignored when not presented.</param>
    public void EndFrame(bool presented, long timestamp)
    {
        if (IsComplete)
        {
            if (presented)
            {
                Statistics.Presented(false, timestamp);
            }

            return;
        }

        if (presented)
        {
            Statistics.Presented(true, timestamp);
            _timelines[_current].Presented(timestamp, _chained);
            Advance();
        }

        _chained = presented;
    }

    /// <summary>
    /// Asks to end the current logo: the BRUTAL logo ends only once its 2.0 s floor is credited, a game logo at once.
    /// Does nothing once complete.
    /// </summary>
    public void Skip()
    {
        if (!IsComplete)
        {
            _timelines[_current].Skip();
            Advance();
        }
    }

    /// <summary>Disposes every renderer; the statistics stay readable. A second call does nothing.</summary>
    public void Dispose() => DisposeAll(_renderers);

    private static void DisposeAll(ReadOnlySpan<SplashRenderer> renderers)
    {
        foreach (SplashRenderer renderer in renderers)
        {
            renderer.Dispose();
        }
    }

    // Moves to the next logo once the current one is complete; that logo starts at its own first present.
    private void Advance()
    {
        if (_timelines[_current].IsComplete)
        {
            _current++;
        }
    }
}
