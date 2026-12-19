using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Audio;

/// <summary>How one sample of PCM audio is stored, for example in a cooked clip.</summary>
/// <remarks>
/// The mixer itself always works in 32-bit floats. The value 0 has no member, so <c>default(AudioSampleFormat)</c>
/// isn't a format. The values are fixed: new members are only ever added, never renumbered (docs/design/audio.md
/// section 1).
/// </remarks>
public enum AudioSampleFormat
{
    /// <summary>Signed 16-bit integers: half the memory of <see cref="Float32"/>.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "The design note's name for the format: it names the type each sample is stored as.")]
    Int16 = 1,

    /// <summary>32-bit IEEE floats.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "The design note's name for the format: it names the type each sample is stored as.")]
    Float32 = 2,
}
