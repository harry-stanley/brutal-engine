using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The source-generated JSON metadata <see cref="MixerSetupJson"/> reads a mixer setup through: no reflection, so it works
/// under NativeAOT and trimming. Property names are camelCase and case-sensitive, an unknown or repeated property is
/// refused, and so is a JSON <c>null</c> for a string or a list.
/// </summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    MaxDepth = MixerSetupJson.MaxDepth,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(MixerSetupVersionDocument))]
[JsonSerializable(typeof(MixerSetupDocument))]
internal sealed partial class MixerSetupJsonContext : JsonSerializerContext;

/// <summary>The version of a mixer setup of any version: every other property is skipped.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed class MixerSetupVersionDocument
{
    /// <summary>The value as read, of any JSON type. <see cref="JsonValueKind.Undefined"/> when it is missing.</summary>
    public JsonElement Version { get; set; }
}

/// <summary>
/// A mixer setup as JSON holds it. In this and the other documents a <see langword="null"/> string is a property the file
/// leaves out, and the other properties start at the defaults of <see cref="AudioBusSetup"/>.
/// </summary>
internal sealed class MixerSetupDocument
{
    /// <summary>Declared so the property is known; <see cref="MixerSetupVersionDocument"/> has read it.</summary>
    public JsonElement Version { get; set; }

    public BusDocument[] Buses { get; set; } = [];
}

/// <summary>A bus as JSON holds it.</summary>
internal sealed class BusDocument
{
    [DisallowNull]
    public string? Name { get; set; }

    [DisallowNull]
    public string? Parent { get; set; }

    public float Volume { get; set; } = 1f;

    public float Pan { get; set; }

    public bool Mute { get; set; }

    public bool Solo { get; set; }

    public EffectDocument[] Effects { get; set; } = [];
}

/// <summary>
/// An effect as JSON holds it: its kind, a custom effect's name and the settings of every kind, which are kept as read,
/// because the kind decides which must be there. <see cref="JsonValueKind.Undefined"/> is one the file leaves out.
/// </summary>
internal sealed class EffectDocument
{
    [DisallowNull]
    public string? Kind { get; set; }

    [DisallowNull]
    public string? Name { get; set; }

    public JsonElement CutoffHz { get; set; }

    public JsonElement Q { get; set; }

    public JsonElement RoomSize { get; set; }

    public JsonElement Damping { get; set; }

    public JsonElement Wet { get; set; }

    public JsonElement Dry { get; set; }

    public JsonElement Width { get; set; }

    public JsonElement ThresholdDb { get; set; }

    public JsonElement Ratio { get; set; }

    public JsonElement AttackMs { get; set; }

    public JsonElement ReleaseMs { get; set; }

    public JsonElement MakeupDb { get; set; }

    public JsonElement CeilingDb { get; set; }
}
