namespace BrutalEngine.Audio.Backend;

/// <summary>What <see cref="IAudioBackend.CreateDecoder"/> decodes, and from where to where.</summary>
/// <param name="Codec">The format of the encoded bytes.</param>
/// <param name="Data">
/// The address of the encoded bytes, a whole file of the codec's. Borrowed: they stay where they are, unchanged, until the
/// decoder's <see cref="System.IDisposable.Dispose"/> returns, or until <see cref="IAudioBackend.CreateDecoder"/> has failed.
/// </param>
/// <param name="Length">How many bytes there are.</param>
/// <param name="Format">The sample rate and the channel count of the sound in the bytes, which the decoder writes too.</param>
/// <param name="Start">
/// Where to start and how often to loop. Its <see cref="AudioStreamStart.LoopStartFrame"/> is a frame here, never -1:
/// the bytes don't say where their loop starts.
/// </param>
/// <param name="FrameCount">
/// How many frames one pass over all the bytes has, from frame 0 on, as it was measured when the sound was cooked. A
/// decoder uses it to notice a pass that is cut short or runs long.
/// </param>
/// <remarks>
/// <para>
/// A plain value: the record checks nothing. <c>default(AudioDecoderRequest)</c> isn't a valid request, because 0 is no
/// <see cref="AudioCodec"/>.
/// </para>
/// <para>
/// Equality compares every field, <paramref name="Data"/> as an address and not the bytes there. Immutable and safe to use
/// from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioDecoderRequest(
    AudioCodec Codec, nint Data, long Length, AudioFormat Format, AudioStreamStart Start, long FrameCount);
