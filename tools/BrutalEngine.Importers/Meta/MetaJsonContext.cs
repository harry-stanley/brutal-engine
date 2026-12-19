using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalEngine.Assets;

namespace BrutalEngine.Importers.Meta;

/// <summary>
/// The source-generated JSON metadata <see cref="AssetMeta.Read"/> deserialises a sidecar through: no reflection, so
/// it works under NativeAOT and trimming. Property names are case-sensitive camelCase, a property may appear only
/// once, a JSON <c>null</c> is refused where the type isn't nullable, and nesting stops at
/// <see cref="AssetMeta.MaxDepth"/>.
/// </summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    MaxDepth = AssetMeta.MaxDepth,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(MetaDocument))]
internal sealed partial class MetaJsonContext : JsonSerializerContext;

/// <summary>A sidecar as JSON holds it, before <see cref="AssetMeta.Read"/> turns it into an <see cref="AssetMeta"/>.</summary>
/// <remarks>Unknown top-level properties are refused, so a typo never silently does nothing.</remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class MetaDocument
{
    public int Version { get; init; }

    public string? Importer { get; init; }

    public int SettingsVersion { get; init; }

    /// <summary>The settings value as read; <see cref="JsonValueKind.Undefined"/> when the property is missing.</summary>
    public JsonElement Settings { get; init; }

    /// <summary>Read so the property is known; its rules and its type come with the compression setting.</summary>
    public string? Compression { get; init; }

    public MetaEntryDocument[]? Assets { get; init; }
}

/// <summary>One entry of a sidecar's <c>assets</c> list as JSON holds it.</summary>
/// <remarks>A struct, so a <c>null</c> entry is refused with its position.</remarks>
internal readonly record struct MetaEntryDocument
{
    public required string Name { get; init; }

    [JsonConverter(typeof(AssetIdJsonConverter))]
    public required AssetId Id { get; init; }

    [JsonConverter(typeof(AssetKindJsonConverter))]
    public required AssetKind Kind { get; init; }
}
