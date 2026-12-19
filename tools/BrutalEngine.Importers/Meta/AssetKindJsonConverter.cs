using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrutalEngine.Assets;

namespace BrutalEngine.Importers.Meta;

/// <summary>Reads and writes an <see cref="AssetKind"/> as its four-character code, accepted exactly as <see cref="AssetKind.TryFromCode"/> does.</summary>
internal sealed class AssetKindJsonConverter : JsonConverter<AssetKind>
{
    /// <exception cref="JsonException">The value isn't a string holding a kind code; the serializer adds the position.</exception>
    public override AssetKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && AssetKind.TryFromCode(reader.GetString(), out AssetKind kind)
            ? kind
            : throw new JsonException("is not an asset kind: four ASCII letters or digits.");

    public override void Write(Utf8JsonWriter writer, AssetKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
