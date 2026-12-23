using System;

namespace BrutalEngine.Audio.Backend;

/// <summary>
/// The pull callback a device calls for audio: whatever produces the sound (the engine's mixer) implements it, and the
/// device plays what <see cref="Render"/> writes.
/// </summary>
/// <remarks>
/// <para>
/// A device calls <see cref="Render"/> only between its <see cref="IAudioDevice.Start"/> and the return of its
/// <see cref="IDisposable.Dispose"/>, from one thread at a time: the device's audio thread. A device never has two
/// callers of <see cref="Render"/> at once.
/// </para>
/// <para>
/// <b>Ownership:</b> borrowed. <see cref="IAudioBackend.OpenDevice"/> hands the renderer to the device it opens, and the
/// device uses it until its <see cref="IDisposable.Dispose"/> returns; neither disposes the renderer. See
/// docs/design/audio.md section 2, "The backend interface", and section 4, "Threads and queues".
/// </para>
/// </remarks>
public interface IAudioRenderer
{
    /// <summary>Fills <paramref name="destination"/> with the next frames to play.</summary>
    /// <param name="destination">
    /// Whole frames of interleaved 32-bit float samples in the device's <see cref="IAudioDevice.Format"/>: its length is
    /// a multiple of that format's channel count (2 samples per frame, left then right). The renderer writes every
    /// sample; the span is valid only during the call.
    /// </param>
    /// <remarks>
    /// Called on the audio thread. An implementation never allocates, locks, blocks or throws there: a call that waits
    /// is an audible gap, and a device has nothing to do with an exception but drop the call.
    /// <see cref="OfflineAudioBackend.Render"/> passes it on to its caller.
    /// </remarks>
    public void Render(Span<float> destination);
}
