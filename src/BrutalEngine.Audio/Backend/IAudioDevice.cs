using System;

namespace BrutalEngine.Audio.Backend;

/// <summary>
/// An open playback device: it calls its <see cref="IAudioRenderer"/> on its own audio thread and plays what the
/// renderer writes.
/// </summary>
/// <remarks>
/// <para>
/// <b>Created by</b> <see cref="IAudioBackend.OpenDevice"/>, <b>owned by</b> the caller (the engine), which disposes it.
/// </para>
/// <para>
/// <b>Threads:</b> every member belongs to the owner thread, the thread that opened the device. Only
/// <see cref="IAudioRenderer.Render"/> runs on the device's audio thread.
/// </para>
/// <para>
/// <b>Dispose</b> stops the calls: it returns after the last <see cref="IAudioRenderer.Render"/> call has returned, and
/// no call starts after that, so the caller can free what the renderer reads, or start another device with the same
/// renderer, as soon as it returns. See docs/design/audio.md section 2, "The backend interface".
/// </para>
/// </remarks>
public interface IAudioDevice : IDisposable
{
    /// <summary>
    /// What <see cref="IAudioRenderer.Render"/> must produce: 2 channels of 32-bit float at the negotiated rate.
    /// </summary>
    /// <value>
    /// The format negotiated when the device opened, from the requested sample rate (or the device's preferred one when
    /// the request named none); always 2 channels. The backend converts it to the hardware's format and channel layout,
    /// so it doesn't change while the device is open, even when <see cref="Poll"/> reports
    /// <see cref="AudioDevicePoll.FormatChanged"/>. Owner thread; allocates nothing.
    /// </value>
    public AudioFormat Format { get; }

    /// <summary>The device period in frames, for latency estimates.</summary>
    /// <value>
    /// The frames the device consumes per period, as negotiated; a <see cref="IAudioRenderer.Render"/> call isn't
    /// bound to this length. Owner thread; allocates nothing.
    /// </value>
    public int BufferFrames { get; }

    /// <summary>The device's name, as the backend reports it.</summary>
    /// <value>The name; owned by the device. Owner thread; allocates nothing.</value>
    public string Name { get; }

    /// <summary>Begins calling the renderer on the device's audio thread.</summary>
    /// <remarks>
    /// Owner thread. Before <c>Start</c> the device makes no <see cref="IAudioRenderer.Render"/> call. Call it once.
    /// </remarks>
    public void Start();

    /// <summary>Reports whether the device's output changed or went away since the previous poll.</summary>
    /// <returns>
    /// <see cref="AudioDevicePoll.Unchanged"/>, <see cref="AudioDevicePoll.FormatChanged"/> or
    /// <see cref="AudioDevicePoll.Lost"/>.
    /// </returns>
    /// <remarks>
    /// Owner thread. A poll may make system calls, so the engine calls it at most every 500 ms (docs/design/audio.md
    /// section 7, "Device change and loss").
    /// </remarks>
    public AudioDevicePoll Poll();
}
