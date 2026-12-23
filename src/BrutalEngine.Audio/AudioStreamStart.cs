namespace BrutalEngine.Audio;

/// <summary>
/// Where a stream starts and how often it loops (docs/design/audio.md section 5, "Streaming"). It plays from
/// <paramref name="StartFrame"/> to its end, and then <paramref name="Loops"/> times from
/// <paramref name="LoopStartFrame"/> to its end, without a gap.
/// </summary>
/// <param name="StartFrame">
/// The first frame to play, counted from the stream's beginning: 0 or more, and less than the stream's length.
/// </param>
/// <param name="Loops">How often the loop section follows the first pass: 0 for not at all, -1 for without end.</param>
/// <param name="LoopStartFrame">
/// The first frame of the loop section, counted from the stream's beginning: 0 or more, and less than the stream's length;
/// or -1 for the loop start the stream itself carries. It may be before or behind <paramref name="StartFrame"/>.
/// </param>
/// <remarks>
/// A plain value: the constructor checks nothing, because only the stream knows its length.
/// <c>default(AudioStreamStart)</c> plays the whole stream once. Equality compares every field. Immutable and safe to use
/// from any thread. No member allocates, except <c>ToString</c>.
/// </remarks>
public readonly record struct AudioStreamStart(long StartFrame, int Loops, long LoopStartFrame);
