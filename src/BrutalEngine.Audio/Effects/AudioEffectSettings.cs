using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using BrutalEngine.Audio.Internal;

namespace BrutalEngine.Audio.Effects;

/// <summary>
/// Any effect of a bus as one value: which kind it is, with that kind's settings or the name of a custom effect
/// (docs/design/audio.md section 1, "Mixer setup and effects").
/// </summary>
/// <remarks>
/// <para>
/// Made only through the factories, one per kind. <c>default(AudioEffectSettings)</c> is
/// <see cref="AudioEffectKind.None"/>: an empty slot, with no payload. Reading the payload of another kind throws
/// <see cref="InvalidOperationException"/>, so look at <see cref="Kind"/> first.
/// </para>
/// <para>
/// A plain value: the factories check nothing except a null name. The ranges of the settings, and the grammar
/// <c>[a-z0-9._-]{1,64}</c> of a custom effect's name, are the ones <see cref="AudioMixerSetup.FromJson"/> and
/// <see cref="IAudioEngine.SetBusEffect"/> check. The engine runs all kinds but the reverb so far, a custom effect
/// only with a factory from <see cref="IAudioEngine.ApplySetup"/>.
/// </para>
/// <para>
/// Equality compares the kind and that kind's payload; names compare ordinally, so their case counts. Immutable and safe
/// to use from any thread. No member allocates, except <c>ToString</c> and a member that throws.
/// </para>
/// </remarks>
public readonly record struct AudioEffectSettings
{
    // The fields of the other kinds are always zero, because each factory sets only its own. So the compiler's equality,
    // which compares every field, compares the kind and its payload.
    private readonly FilterSettings _filter;
    private readonly ReverbSettings _reverb;
    private readonly CompressorSettings _compressor;
    private readonly LimiterSettings _limiter;
    private readonly string? _name;

    private AudioEffectSettings(
        AudioEffectKind kind,
        FilterSettings filter = default,
        ReverbSettings reverb = default,
        CompressorSettings compressor = default,
        LimiterSettings limiter = default,
        string? name = null)
    {
        Kind = kind;
        _filter = filter;
        _reverb = reverb;
        _compressor = compressor;
        _limiter = limiter;
        _name = name;
    }

    /// <summary>The kind of effect, which decides which payload property can be read; none for <c>None</c>.</summary>
    public AudioEffectKind Kind { get; }

    /// <summary>The settings of a low-pass or high-pass filter, as given to the factory.</summary>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Kind"/> is neither <see cref="AudioEffectKind.LowPass"/> nor <see cref="AudioEffectKind.HighPass"/>.
    /// </exception>
    public FilterSettings Filter =>
        Kind is AudioEffectKind.LowPass or AudioEffectKind.HighPass ? _filter : throw WrongKind(nameof(Filter));

    /// <summary>The settings of a reverb, as given to the factory.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> isn't <see cref="AudioEffectKind.Reverb"/>.</exception>
    public ReverbSettings ReverbParameters =>
        Kind == AudioEffectKind.Reverb ? _reverb : throw WrongKind(nameof(ReverbParameters));

    /// <summary>The settings of a compressor, as given to the factory.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> isn't <see cref="AudioEffectKind.Compressor"/>.</exception>
    public CompressorSettings CompressorParameters =>
        Kind == AudioEffectKind.Compressor ? _compressor : throw WrongKind(nameof(CompressorParameters));

    /// <summary>The settings of a limiter, as given to the factory.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> isn't <see cref="AudioEffectKind.Limiter"/>.</exception>
    public LimiterSettings LimiterParameters =>
        Kind == AudioEffectKind.Limiter ? _limiter : throw WrongKind(nameof(LimiterParameters));

    /// <summary>The name of a custom effect, as given to the factory; never null.</summary>
    /// <exception cref="InvalidOperationException"><see cref="Kind"/> isn't <see cref="AudioEffectKind.Custom"/>.</exception>
    public string CustomName => Kind == AudioEffectKind.Custom ? _name! : throw WrongKind(nameof(CustomName));

    /// <summary>Describes a low-pass filter.</summary>
    /// <param name="settings">Its cutoff and resonance. Kept as given: nothing is checked.</param>
    /// <returns>A <see cref="AudioEffectKind.LowPass"/> effect. Allocates nothing.</returns>
    public static AudioEffectSettings LowPass(FilterSettings settings) => new(AudioEffectKind.LowPass, filter: settings);

    /// <summary>Describes a high-pass filter.</summary>
    /// <param name="settings">Its cutoff and resonance. Kept as given: nothing is checked.</param>
    /// <returns>A <see cref="AudioEffectKind.HighPass"/> effect. Allocates nothing.</returns>
    public static AudioEffectSettings HighPass(FilterSettings settings) => new(AudioEffectKind.HighPass, filter: settings);

    /// <summary>Describes a reverb.</summary>
    /// <param name="settings">Its settings. Kept as given: nothing is checked.</param>
    /// <returns>A <see cref="AudioEffectKind.Reverb"/> effect. Allocates nothing.</returns>
    public static AudioEffectSettings Reverb(ReverbSettings settings) => new(AudioEffectKind.Reverb, reverb: settings);

    /// <summary>Describes a compressor.</summary>
    /// <param name="settings">Its settings. Kept as given: nothing is checked.</param>
    /// <returns>A <see cref="AudioEffectKind.Compressor"/> effect. Allocates nothing.</returns>
    public static AudioEffectSettings Compressor(CompressorSettings settings) =>
        new(AudioEffectKind.Compressor, compressor: settings);

    /// <summary>Describes a limiter.</summary>
    /// <param name="settings">Its settings. Kept as given: nothing is checked.</param>
    /// <returns>A <see cref="AudioEffectKind.Limiter"/> effect. Allocates nothing.</returns>
    public static AudioEffectSettings Limiter(LimiterSettings settings) => new(AudioEffectKind.Limiter, limiter: settings);

    /// <summary>Describes an effect the game supplies.</summary>
    /// <param name="name">The effect's name. Only null is refused: the grammar isn't checked here.</param>
    /// <returns>A <see cref="AudioEffectKind.Custom"/> effect. Allocates nothing.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static AudioEffectSettings Custom(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new(AudioEffectKind.Custom, name: name);
    }

    /// <summary>
    /// Checks the kind's payload: every setting against its documented range, or a custom effect's name against its
    /// grammar.
    /// </summary>
    /// <param name="field">
    /// The name of the payload's first field that is out of range, NaN or infinite (<c>CutoffHz</c>), or
    /// <see cref="CustomName"/> for a name outside the grammar; <see langword="null"/> when the check passes.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the payload is valid, and for <see cref="AudioEffectKind.None"/>, which is an empty
    /// slot in a setup.
    /// </returns>
    /// <remarks>Allocates nothing. Safe to call from any thread.</remarks>
    internal bool TryValidate([NotNullWhen(false)] out string? field)
    {
        switch (Kind)
        {
            case AudioEffectKind.LowPass or AudioEffectKind.HighPass:
                return _filter.TryValidate(out field);
            case AudioEffectKind.Reverb:
                return _reverb.TryValidate(out field);
            case AudioEffectKind.Compressor:
                return _compressor.TryValidate(out field);
            case AudioEffectKind.Limiter:
                return _limiter.TryValidate(out field);
            case AudioEffectKind.Custom:
                field = AudioName.IsValid(_name!) ? null : nameof(CustomName);
                return field is null;
            default:
                field = null;
                return true;
        }
    }

    // What the compiler's ToString prints between the braces. The compiler's own version would read every payload
    // property, and those of the other kinds throw.
    [SuppressMessage(
        "CodeQuality",
        "IDE0051:Remove unused private members",
        Justification = "The ToString the compiler writes for a record calls it, which the rule doesn't see.")]
    private bool PrintMembers(StringBuilder builder)
    {
        _ = builder.Append("Kind = ").Append(Kind.ToString());
        _ = Kind switch
        {
            AudioEffectKind.LowPass or AudioEffectKind.HighPass => Print(builder, nameof(Filter), _filter.ToString()),
            AudioEffectKind.Reverb => Print(builder, nameof(ReverbParameters), _reverb.ToString()),
            AudioEffectKind.Compressor => Print(builder, nameof(CompressorParameters), _compressor.ToString()),
            AudioEffectKind.Limiter => Print(builder, nameof(LimiterParameters), _limiter.ToString()),
            AudioEffectKind.Custom => Print(builder, nameof(CustomName), _name!),
            _ => builder,
        };
        return true;
    }

    private static StringBuilder Print(StringBuilder builder, string payload, string value) =>
        builder.Append(", ").Append(payload).Append(" = ").Append(value);

    private InvalidOperationException WrongKind(string payload) => new($"The effect's kind is {Kind}, which has no {payload}.");
}
