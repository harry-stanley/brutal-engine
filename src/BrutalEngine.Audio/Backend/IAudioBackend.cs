using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Backend;

/// <summary>
/// A platform audio backend: it lists playback devices, opens the device an <see cref="IAudioRenderer"/> plays through, and
/// makes decoders for compressed sound. Public so that other assemblies, and games, can implement it; nothing in this contract is a native type.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ownership:</b> its creator owns it; an engine given the backend borrows it and doesn't dispose it. The creator
/// disposes it on the owner thread after the engine, once every device it opened and every decoder it made is disposed.
/// </para>
/// <para>
/// <b>Threads:</b> every member but <see cref="CreateDecoder"/> belongs to the owner thread, the thread that created the
/// backend.
/// </para>
/// <para>
/// <b>Failures:</b> a device that can't be opened (no driver, no device, a named device that is gone) is a failed
/// <see cref="Result{T}"/>, not an exception. See docs/design/audio.md section 2, "The backend interface".
/// </para>
/// </remarks>
public interface IAudioBackend : IDisposable
{
    /// <summary>The backend's name, for logs and diagnostics, for example <c>sdl3</c>.</summary>
    /// <value>A constant name. Owner thread; allocates nothing.</value>
    public string Name { get; }

    /// <summary>The codecs this backend can decode.</summary>
    /// <value>
    /// A fixed set, the codecs <see cref="CreateDecoder"/> accepts; <see cref="AudioCodecs.None"/> for a backend that decodes
    /// nothing. Owner thread; allocates nothing.
    /// </value>
    public AudioCodecs Codecs { get; }

    /// <summary>Opens a playback device that will pull its audio from <paramref name="renderer"/>.</summary>
    /// <param name="request">
    /// Which device to open, and the sample rate and period asked for. A <see langword="null"/>
    /// <see cref="AudioDeviceRequest.DeviceName"/> selects the system default device.
    /// </param>
    /// <param name="renderer">
    /// The renderer the device calls after <see cref="IAudioDevice.Start"/>. Borrowed: the device uses it until its
    /// <see cref="IDisposable.Dispose"/> returns and never disposes it.
    /// </param>
    /// <returns>
    /// The open device, not yet started, owned by the caller; or the error when no device could be opened.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Format negotiation:</b> the caller asks for a sample rate (or <see langword="null"/> for the device's
    /// preferred one) and always gets 2 channels of 32-bit float; the device's <see cref="IAudioDevice.Format"/> reports
    /// what <see cref="IAudioRenderer.Render"/> must produce, and the backend converts that to the hardware's format and
    /// channel layout.
    /// </para>
    /// <para>Owner thread. Allocates (the device, and the error's message on failure).</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="renderer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="request"/> asks for a rate outside 8,000 to 192,000 Hz or a period below 1 frame. Every backend checks
    /// that before it looks for a device, so it throws even where there is none.
    /// </exception>
    public Result<IAudioDevice> OpenDevice(in AudioDeviceRequest request, IAudioRenderer renderer);

    /// <summary>Lists the playback devices, one entry per physical device.</summary>
    /// <param name="destination">
    /// The list to fill: the backend clears it, then adds the devices. The system default device has no entry of its
    /// own; open it with a <see langword="null"/> <see cref="AudioDeviceRequest.DeviceName"/>.
    /// </param>
    /// <remarks>Owner thread. Allocates (the names, and the list's growth).</remarks>
    public void GetPlaybackDevices(List<AudioDeviceInfo> destination);

    /// <summary>Makes a decoder for one encoded sound.</summary>
    /// <param name="request">
    /// What to decode, and from where to where. The caller checks that it is valid, as <see cref="AudioDecoderRequest"/>
    /// describes. The bytes are borrowed until the decoder is disposed.
    /// </param>
    /// <returns>
    /// The decoder, owned by the caller; or <see cref="ErrorKind.Unsupported"/>, naming the codec, when it isn't one of
    /// <see cref="Codecs"/>; or <see cref="ErrorKind.InvalidData"/> when the bytes aren't a sound in that codec or end before
    /// the start frame; or another kind, such as <see cref="ErrorKind.Native"/>, when the decoder itself fails.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Any thread, several at once included, and also while the owner thread opens, starts or disposes a device: the engine
    /// decodes on a thread of its own. Only the backend's <see cref="IDisposable.Dispose"/> must not overlap a call.
    /// </para>
    /// <para>May block. Allocates (the decoder, and the error's message on failure).</para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The backend has been disposed.</exception>
    public Result<IAudioDecoder> CreateDecoder(in AudioDecoderRequest request);
}
