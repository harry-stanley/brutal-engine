namespace BrutalEngine.Audio;

/// <summary>The shape of a PCM stream: its sample rate and channel count.</summary>
/// <param name="SampleRate">Frames per second, in Hz. The engine supports 8,000 to 192,000.</param>
/// <param name="Channels">Samples per frame: 1 (mono) or 2 (stereo, interleaved left then right).</param>
/// <remarks>
/// A plain value: the constructor checks nothing, and the ranges above are checked where a format is used, so any
/// value can be held and compared. Equality compares both fields. Immutable and safe to use from any thread. No member
/// allocates, except <c>ToString</c>.
/// </remarks>
public readonly record struct AudioFormat(int SampleRate, int Channels);
