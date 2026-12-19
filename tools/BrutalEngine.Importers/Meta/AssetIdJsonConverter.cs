using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalEngine.Assets;

namespace BrutalEngine.Importers.Meta;

/// <summary>Reads and writes an <see cref="AssetId"/> as its text form, accepted exactly as <see cref="AssetId.TryParse"/> does.</summary>
internal sealed class AssetIdJsonConverter : JsonConverter<AssetId>
{
    /// <exception cref="JsonException">The value isn't a string holding an asset id; the serializer adds the position.</exception>
    public override AssetId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && AssetId.TryParse(reader.GetString(), out AssetId id)
            ? id
            : throw new JsonException("is not an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero.");

    public override void Write(Utf8JsonWriter writer, AssetId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
