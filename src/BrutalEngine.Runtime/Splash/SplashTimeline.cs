using System;

namespace BrutalEngine.Runtime.Splash;

/// <summary>Decides when one splash logo is complete, from the frames that presented it. A logo is never complete
/// early, and once complete it stays complete.</summary>
/// <remarks>
/// <para>
/// Promoted from M0's HelloWindow sample and changed as docs/design/runtime.md section 5 describes: one timeline per
/// logo, with that logo's duration, fed the on-screen credit of its own presented frames.
/// </para>
/// <para>
/// <b>Windowed</b> timelines credit only time the logo was on screen. After every presented frame the host passes that
/// frame's present timestamp <c>t_k</c> to <see cref="Presented"/>. Frame <c>k</c> credits <c>t_k - t_(k-1)</c> only
/// when frames <c>k-1</c> and <c>k</c> both presented this logo; the logo's first present, and the first present after
/// a frame or wait that didn't present it, credit 0. The logo is complete once its credit reaches its duration, so at
/// least the duration lies between two of its own presents.
/// </para>
/// <para>
/// <b>Headless</b> timelines have no viewer and an unpredictable frame rate, so they count presented frames instead:
/// <c>ceil(seconds x 60)</c> of them (<see cref="HeadlessFrames"/> at the 2.0 s default).
/// </para>
/// <para>
/// <see cref="Skip"/> ends a BRUTAL logo only once <see cref="MinimumSeconds"/> of credit (or the headless frames of
/// that floor) have been reached, and a game logo at any time.
/// </para>
/// <para>Not thread-safe: the frame loop owns it. Allocates nothing after construction.</para>
/// </remarks>
internal sealed class SplashTimeline
{
    /// <summary>The shortest time the BRUTAL logo is shown, in seconds (long enough to be legible, BRUTAL LICENSE 2.2).
    /// It is also the BRUTAL logo's skip floor.</summary>
    public const double MinimumSeconds = 2.0;

    /// <summary>The frame rate that headless timelines assume when converting a duration to frames.</summary>
    public const int HeadlessFramesPerSecond = 60;

    /// <summary>The number of presented frames of a headless logo at the default 2.0 s: ceil(<see cref="MinimumSeconds"/>
    /// x <see cref="HeadlessFramesPerSecond"/>).</summary>
    public const int HeadlessFrames = 120;

    private static TimeSpan MinimumDuration => TimeSpan.FromSeconds(MinimumSeconds);

    // Units are clock ticks (windowed) or presented frames (headless).
    private readonly bool _headless;
    private readonly long _duration;
    private readonly long _skipFloor;
    private bool _presented;
    private long _lastTimestamp;

    private SplashTimeline(bool headless, long duration, long skipFloor)
    {
        _headless = headless;
        _duration = duration;
        _skipFloor = skipFloor;
    }

    /// <summary>Gets a value indicating whether the logo is complete. Once <see langword="true"/>, it stays
    /// <see langword="true"/>.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Gets the credit so far: on-screen clock ticks (windowed) or presented frames (headless). It stops
    /// growing once the logo is complete.</summary>
    public long Credited { get; private set; }

    /// <summary>Creates the timeline of a logo in a windowed run, timed by the presents' monotonic clock.</summary>
    /// <param name="duration">How long the logo is shown: at least <see cref="MinimumSeconds"/> for the BRUTAL logo,
    /// more than zero for a game logo. Converted to clock ticks rounded up, so the logo is never shorter.</param>
    /// <param name="ticksPerSecond">The clock's frequency, e.g. <see cref="System.Diagnostics.Stopwatch.Frequency"/>.</param>
    /// <param name="isBrutalLogo"><see langword="true"/> for the BRUTAL logo (skippable only after its floor),
    /// <see langword="false"/> for a game logo (skippable at any time).</param>
    /// <returns>The timeline.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ticksPerSecond"/> isn't positive;
    /// <paramref name="duration"/> is out of range, or too long to count in <see cref="long"/> clock ticks.</exception>
    public static SplashTimeline Windowed(TimeSpan duration, long ticksPerSecond, bool isBrutalLogo)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerSecond);
        ThrowIfInvalid(duration, isBrutalLogo);
        long ticks = ToUnits(duration, ticksPerSecond, nameof(duration));

        // The floor is at most the BRUTAL logo's duration, so it fits whenever the duration does.
        return new SplashTimeline(headless: false, ticks, isBrutalLogo ? ToUnits(MinimumDuration, ticksPerSecond, nameof(duration)) : 0);
    }

    /// <summary>Creates the timeline of a logo in a headless run, counted in presented frames.</summary>
    /// <param name="duration">How long the logo would be shown at <see cref="HeadlessFramesPerSecond"/>, with the same
    /// limits as <see cref="Windowed"/>.</param>
    /// <param name="isBrutalLogo">As for <see cref="Windowed"/>; the BRUTAL logo's floor is <see cref="HeadlessFrames"/>
    /// frames.</param>
    /// <returns>A timeline that completes after ceil(seconds x <see cref="HeadlessFramesPerSecond"/>) presented frames.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is out of range.</exception>
    public static SplashTimeline Headless(TimeSpan duration, bool isBrutalLogo)
    {
        ThrowIfInvalid(duration, isBrutalLogo);
        return new SplashTimeline(
            headless: true,
            ToUnits(duration, HeadlessFramesPerSecond, nameof(duration)),
            isBrutalLogo ? HeadlessFrames : 0);
    }

    /// <summary>Records a frame that presented this logo. Call it after the present, once per presented frame.</summary>
    /// <param name="presentTimestamp">The monotonic clock read after the present, in the ticks given to
    /// <see cref="Windowed"/>. Never less than in the previous call. Headless timelines ignore it apart from that
    /// check.</param>
    /// <param name="previousFramePresentedThisLogo">Whether the frame before this one presented this logo, with no
    /// non-presenting frame or minimised wait in between. Ignored on this timeline's first present, which credits 0,
    /// and by headless timelines.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="presentTimestamp"/> is less than in the previous
    /// call. Nothing changes.</exception>
    /// <remarks>On a complete timeline it checks the timestamp and changes nothing else. Allocates nothing.</remarks>
    public void Presented(long presentTimestamp, bool previousFramePresentedThisLogo)
    {
        if (_presented)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(presentTimestamp, _lastTimestamp);
        }

        // presentTimestamp >= _lastTimestamp, so the wrapping subtraction gives the true difference as an unsigned value,
        // even across the whole long range.
        ulong elapsed = unchecked((ulong)(presentTimestamp - _lastTimestamp));
        bool chained = _presented && previousFramePresentedThisLogo;
        _presented = true;
        _lastTimestamp = presentTimestamp;
        if (IsComplete)
        {
            return;
        }

        if (_headless)
        {
            Credit(1);
        }
        else if (chained)
        {
            Credit(elapsed);
        }
    }

    /// <summary>Asks to end the logo (a key press, mouse button or gamepad button). A BRUTAL logo ends only once its
    /// credit has reached the floor (<see cref="MinimumSeconds"/>, or <see cref="HeadlessFrames"/> when headless);
    /// before that, nothing changes. A game logo ends at any time, even before its first present.</summary>
    /// <remarks>Allocates nothing.</remarks>
    public void Skip()
    {
        if (Credited >= _skipFloor)
        {
            IsComplete = true;
        }
    }

    private void Credit(ulong amount)
    {
        // Compared with what's left rather than added first, so a huge difference can't overflow the credit.
        ulong remaining = (ulong)(_duration - Credited);
        if (amount >= remaining)
        {
            Credited = _duration;
            IsComplete = true;
        }
        else
        {
            Credited += (long)amount;
        }
    }

    private static void ThrowIfInvalid(TimeSpan duration, bool isBrutalLogo)
    {
        if (isBrutalLogo)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(duration, MinimumDuration);
        }
        else
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        }
    }

    // ceil(duration * unitsPerSecond), exact in 128 bits. Units are clock ticks or headless frames; only clock ticks can
    // overflow, since TimeSpan.MaxValue at 60 frames a second fits in a long.
    private static long ToUnits(TimeSpan duration, long unitsPerSecond, string paramName)
    {
        Int128 units = (((Int128)duration.Ticks * unitsPerSecond) + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
        if (units > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(paramName, duration, "The duration is too long to count at this frequency in a long.");
        }

        return (long)units;
    }
}
