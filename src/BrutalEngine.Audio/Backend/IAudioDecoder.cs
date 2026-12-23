using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Backend;

/// <summary>
/// Turns one encoded sound into frames, piece by piece: it starts where its <see cref="AudioDecoderRequest"/> says, loops
/// as often as that asks for, and then ends.
/// </summary>
/// <remarks>
/// <para>
/// <b>Created by</b> <see cref="IAudioBackend.CreateDecoder"/>, <b>owned by</b> the caller, which disposes it before the
/// backend. The encoded bytes stay the caller's; they are read until <see cref="IDisposable.Dispose"/> returns.
/// </para>
/// <para>
/// <b>Threads:</b> any thread, but one at a time, <see cref="IDisposable.Dispose"/> included. Two decoders are independent
/// of each other. <see cref="Decode"/> and <see cref="IDisposable.Dispose"/> may run beside every member of the backend but
/// its <see cref="IDisposable.Dispose"/>. A decoder isn't for the audio thread: a call may block and allocate.
/// </para>
/// <para>
/// A second <see cref="IDisposable.Dispose"/> does nothing. See docs/design/audio.md section 2, "The backend interface".
/// </para>
/// </remarks>
public interface IAudioDecoder : IDisposable
{
    /// <summary>Decodes the next frames.</summary>
    /// <param name="destination">
    /// Where they go: whole frames of interleaved 32-bit float samples in the request's
    /// <see cref="AudioDecoderRequest.Format"/>. An empty span decodes nothing.
    /// </param>
    /// <returns>
    /// How many frames, not samples, were written from the start of <paramref name="destination"/>. Fewer than fit mean the
    /// end of the last pass, and every later call returns 0; what is behind them in the span is unspecified. The last pass
    /// ends at the request's <see cref="AudioDecoderRequest.FrameCount"/>, even if the bytes go on. Or
    /// <see cref="ErrorKind.InvalidData"/> when the bytes can't be decoded, when a pass ended before that count, or when one
    /// that another pass follows ran past it; or another kind, such as <see cref="ErrorKind.Native"/>, when the decoder itself
    /// fails. After a failure the decoder can only be disposed.
    /// </returns>
    /// <exception cref="ArgumentException">The length of <paramref name="destination"/> isn't whole frames.</exception>
    /// <exception cref="ObjectDisposedException">The decoder has been disposed.</exception>
    public Result<int> Decode(Span<float> destination);
}
