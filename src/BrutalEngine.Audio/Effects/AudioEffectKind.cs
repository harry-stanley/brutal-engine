namespace BrutalEngine.Audio.Effects;

/// <summary>Which effect an <see cref="AudioEffectSettings"/> describes.</summary>
/// <remarks>The values are fixed: new members are only ever added, never renumbered (docs/design/audio.md section 1).</remarks>
public enum AudioEffectKind
{
    /// <summary>No effect (value 0, the default): an empty slot.</summary>
    None = 0,

    /// <summary>A low-pass filter, which will keep what is below its cutoff (<see cref="FilterSettings"/>).</summary>
    LowPass = 1,

    /// <summary>A high-pass filter, which will keep what is above its cutoff (<see cref="FilterSettings"/>).</summary>
    HighPass = 2,

    /// <summary>A reverb (<see cref="ReverbSettings"/>).</summary>
    Reverb = 3,

    /// <summary>A compressor (<see cref="CompressorSettings"/>).</summary>
    Compressor = 4,

    /// <summary>A limiter (<see cref="LimiterSettings"/>).</summary>
    Limiter = 5,

    /// <summary>An effect the game supplies, known by its name only.</summary>
    Custom = 6,
}
