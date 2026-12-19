namespace BrutalEngine.Audio.Backend;

/// <summary>What <see cref="IAudioDevice.Poll"/> found since the previous poll.</summary>
/// <remarks>
/// The values are fixed: new members are only ever added, never renumbered. See docs/design/audio.md section 7,
/// "Device change and loss", for what the engine does with each.
/// </remarks>
public enum AudioDevicePoll
{
    /// <summary>Nothing the engine has to act on (value 0, the default).</summary>
    Unchanged = 0,

    /// <summary>
    /// The device now plays through hardware with another sample rate or channel count, for example after the system
    /// default moved to headphones. <see cref="IAudioDevice.Format"/> is unchanged: the backend converts.
    /// </summary>
    FormatChanged = 1,

    /// <summary>
    /// The device's output is gone: every output device was removed, or the device chosen by name was. The device stays
    /// open until it is disposed, and the engine decides whether to keep it or open another.
    /// </summary>
    Lost = 2,
}
