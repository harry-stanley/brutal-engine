using System;

namespace BrutalEngine.Audio;

/// <summary>A set of <see cref="AudioCodec"/> values, such as the codecs a backend can decode.</summary>
/// <remarks>
/// Each flag has the value of the <see cref="AudioCodec"/> member it names. The values are fixed: new flags are only
/// ever added, never renumbered (docs/design/audio.md section 1).
/// </remarks>
[Flags]
public enum AudioCodecs
{
    /// <summary>No codec (value 0), the default.</summary>
    None = 0,

    /// <summary><see cref="AudioCodec.Vorbis"/>, Ogg Vorbis.</summary>
    Vorbis = 1,
}
