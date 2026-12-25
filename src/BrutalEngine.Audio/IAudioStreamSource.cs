using System;
using BrutalEngine.Core;

namespace BrutalEngine.Audio;

/// <summary>
/// A long sound that is read piece by piece, a little ahead of what is heard: music from a file, or samples a game makes
/// itself (docs/design/audio.md section 5, "Streaming").
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IAudioEngine.Play(IAudioStreamSource, in AudioPlayOptions)"/> plays a source, once, and takes it over. One that was
/// never played is its creator's to dispose. <see cref="IAudioEngine.OpenStream"/> makes the source of a cooked file, which only
/// the engine that opened it can play.
/// </para>
/// <para>
/// <b>Order of the calls:</b> <see cref="Start"/>, once. When that has succeeded <see cref="Format"/>, once, and then
/// <see cref="Read"/> again and again, until one gives fewer frames than fit or fails. At the end
/// <see cref="IDisposable.Dispose"/>, once, and nothing after it. When the sound isn't needed any more, the disposal can come
/// after any call, and also without a <see cref="Start"/>.
/// </para>
/// <para>
/// <b>Threads:</b> with one exception, every call comes from the one stream thread of the engine, never from the audio
/// thread, and the thread makes one call at a time for all of the engine's sources. So a call may allocate and wait for a
/// file, but as long as it takes, no other source is read: each has at most 16,384 frames in reserve, a third of a second
/// at 48,000 Hz, and is silent when they are over, until there are more. A call must not wait without end, because the
/// engine's own disposal waits for it.
/// </para>
/// <para>
/// The exception is a disposal: when there is no room for one more sound, the source that was to be played is disposed at
/// once, on the game's thread and without any other call before it. The stream thread can be in a call of another source at
/// that time, so whatever sources share has to be safe for that.
/// </para>
/// <para>
/// <b>Exceptions:</b> one from <see cref="Start"/>, <see cref="Format"/> or <see cref="Read"/> ends the sound like a failure of
/// the kind <see cref="ErrorKind.Unspecified"/> with the exception's message, cut at 1,024 characters. One from
/// <see cref="IDisposable.Dispose"/> is logged and changes nothing.
/// </para>
/// </remarks>
public interface IAudioStreamSource : IDisposable
{
    /// <summary>Gets the format of the frames that <see cref="Read"/> writes.</summary>
    /// <value>
    /// 1 or 2 channels at 8,000 to 192,000 Hz; any other format fails the sound. It is read once, after <see cref="Start"/>
    /// has succeeded, so it can be unknown until then and must not change afterwards.
    /// </value>
    public AudioFormat Format { get; }

    /// <summary>Gets the source ready for its first <see cref="Read"/>, for example by opening its file.</summary>
    /// <param name="start">
    /// The first frame to give, and how often to loop from where. The source makes the whole sequence itself. The frames come
    /// as the game gave them, so the source checks them against its length.
    /// </param>
    /// <returns>Success, or the error that keeps the source from being read. Then only its disposal follows.</returns>
    public Result Start(in AudioStreamStart start);

    /// <summary>Gives the next frames, from the first one that <see cref="Start"/> was given.</summary>
    /// <param name="destination">
    /// Where they go: room for 1 to 4,096 whole frames of interleaved 32-bit float samples, in the source's
    /// <see cref="Format"/>. What is in it before is unspecified. A sample that isn't finite is taken as 0.
    /// </param>
    /// <returns>
    /// How many frames, not samples, were written from the start of <paramref name="destination"/>. Fewer than fit, 0 included,
    /// mean that the sound is over once these have been heard. A number below 0 or above what fits is a failure of the kind
    /// <see cref="ErrorKind.InvalidData"/>. An error ends the sound as well, behind the frames given before it.
    /// </returns>
    public Result<int> Read(Span<float> destination);
}
