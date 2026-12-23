using System;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrutalEngine.Input;

/// <summary>
/// The source-generated JSON metadata <see cref="UserBindingsJson"/> reads a user-bindings file through: no reflection, so
/// it works under NativeAOT and trimming. Property names are camelCase and case-sensitive. Unlike in an input map, an unknown
/// property is skipped, so that a later version of the game can add one.
/// </summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    MaxDepth = InputMapJson.MaxDepth,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(UserBindingsHead))]
[JsonSerializable(typeof(UserBindingsDocument))]
internal sealed partial class UserBindingsJsonContext : JsonSerializerContext;

/// <summary>What is checked of a file, of any version, before its entries are read.</summary>
internal sealed class UserBindingsHead
{
    /// <summary>The value as read, of any JSON type. <see cref="JsonValueKind.Undefined"/> when it is missing.</summary>
    public JsonElement Version { get; set; }

    /// <summary>The number of entries, or 0 when it isn't a list, which <see cref="UserBindingsDocument"/> then refuses.</summary>
    [JsonConverter(typeof(JsonItemCounter))]
    public int Overrides { get; set; }
}

/// <summary>A file as JSON holds it. A <see langword="null"/> string here and in an entry is a property the file leaves out.</summary>
internal sealed class UserBindingsDocument
{
    [DisallowNull]
    public string? Map { get; set; }

    public BindingOverrideDocument[] Overrides { get; set; } = [];
}

/// <summary>An entry as JSON holds it.</summary>
internal sealed class BindingOverrideDocument
{
    [DisallowNull]
    public string? Action { get; set; }

    /// <summary><see langword="null"/> when it is missing, or null in the file.</summary>
    public int? Binding { get; set; }

    [DisallowNull]
    public string? Part { get; set; }

    /// <summary>The text, or <see langword="null"/> for no control or when it is missing (<see cref="HasControl"/>).</summary>
    public string? Control
    {
        get;
        set
        {
            field = value;
            HasControl = true;
        }
    }

    /// <summary>Whether the file has the control, null included. Not public, so it isn't a property of the format.</summary>
    internal bool HasControl { get; private set; }
}

/// <summary>Reads a JSON list as its number of items, without keeping any. Stateless.</summary>
internal sealed class JsonItemCounter : JsonConverter<int>
{
    /// <summary>True: <see cref="Read"/> gets a JSON null too, which would otherwise fail before the version is judged.</summary>
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return 0;
        }

        int count = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            reader.Skip();
            count++;
        }

        return count;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
        throw new NotSupportedException("A number of items can't be written as a list.");
}
