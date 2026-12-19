using System;

namespace BrutalEngine.Audio.Backend;

/// <summary>One playback device, as <see cref="IAudioBackend.GetPlaybackDevices"/> lists it.</summary>
/// <param name="Name">
/// The device's name, which <see cref="AudioDeviceRequest.DeviceName"/> takes to open it. Must not be
/// <see langword="null"/>.
/// </param>
/// <param name="PreferredFormat">The format the device prefers: its native sample rate and channel count.</param>
/// <remarks>
/// <para>
/// A backend lists one entry per physical device. The system default device has no entry of its own: a
/// <see langword="null"/> <see cref="AudioDeviceRequest.DeviceName"/> selects it.
/// </para>
/// <para>
/// The constructor throws <see cref="ArgumentNullException"/> (parameter <c>Name</c>) for a <see langword="null"/>
/// name and checks nothing else. <c>default(AudioDeviceInfo)</c> isn't an entry a backend lists: its
/// <see cref="Name"/> is empty and its <see cref="PreferredFormat"/> is <c>default</c>.
/// </para>
/// <para>
/// Equality compares <see cref="Name"/> (ordinal) and <see cref="PreferredFormat"/>, so <c>default</c> equals an entry
/// created with an empty name and a default format. Immutable and safe to use from any thread. No member allocates,
/// except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct AudioDeviceInfo(string Name, AudioFormat PreferredFormat)
{
    private readonly string? _name = Name ?? throw new ArgumentNullException(nameof(Name));

    /// <summary>The device's name.</summary>
    /// <value>The name the entry was created with; empty for <c>default(AudioDeviceInfo)</c>. Allocates nothing.</value>
    public string Name => _name ?? string.Empty;

    /// <summary>Whether <paramref name="other"/> has the same name (ordinal) and preferred format.</summary>
    /// <param name="other">The entry to compare with.</param>
    /// <returns><see langword="true"/> when both properties are equal. Allocates nothing.</returns>
    public bool Equals(AudioDeviceInfo other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal) && PreferredFormat == other.PreferredFormat;

    /// <summary>A hash of <see cref="Name"/> and <see cref="PreferredFormat"/>, consistent with <see cref="Equals(AudioDeviceInfo)"/>.</summary>
    /// <returns>The hash. Allocates nothing.</returns>
    public override int GetHashCode() => HashCode.Combine(Name, PreferredFormat);
}
