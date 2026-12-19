namespace BrutalEngine.Audio.Backend;

/// <summary>
/// Which playback device <see cref="IAudioBackend.OpenDevice"/> opens, and the sample rate and period asked for.
/// </summary>
/// <param name="DeviceName">
/// The name of a device <see cref="IAudioBackend.GetPlaybackDevices"/> lists, or <see langword="null"/> for the system
/// default device.
/// </param>
/// <param name="SampleRate">The sample rate asked for, in Hz, or <see langword="null"/> for the device's preferred rate.</param>
/// <param name="BufferFrames">The device period asked for, in frames, or <see langword="null"/> for the backend's choice.</param>
/// <remarks>
/// <para>
/// A plain value: the record checks nothing. The backend reads the values as a request, and the opened device reports
/// what was negotiated (<see cref="IAudioDevice.Format"/>, <see cref="IAudioDevice.BufferFrames"/>).
/// </para>
/// <para>
/// <c>default(AudioDeviceRequest)</c> has every field <see langword="null"/>: the system default device at its preferred
/// rate and the backend's period. Equality compares every field, names ordinally. Immutable and safe to use from any
/// thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioDeviceRequest(string? DeviceName, int? SampleRate, int? BufferFrames);
