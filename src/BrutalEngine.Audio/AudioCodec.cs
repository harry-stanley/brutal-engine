namespace BrutalEngine.Audio;

/// <summary>A compressed audio format a backend can decode for streaming.</summary>
/// <remarks>
/// <see cref="AudioCodecs"/> is the matching flag set, with the same value per codec. The value 0 has no member, so
/// <c>default(AudioCodec)</c> isn't a codec. The values are fixed: new members are only ever added, never renumbered
/// (docs/design/audio.md section 1).
/// </remarks>
public enum AudioCodec
{
    /// <summary>Ogg Vorbis (ADR-0017).</summary>
    Vorbis = 1,
}
