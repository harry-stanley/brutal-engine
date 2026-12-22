using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrutalEngine.Input;

/// <summary>
/// The source-generated JSON metadata <see cref="InputMapJson"/> deserialises an input map through: no reflection, so it
/// works under NativeAOT and trimming. Property names are camelCase and case-sensitive, an unknown or repeated property
/// is refused, and so is a JSON <c>null</c> for a string or a list.
/// </summary>
[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    MaxDepth = InputMapJson.MaxDepth,
    AllowDuplicateProperties = false,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(InputMapVersionDocument))]
[JsonSerializable(typeof(InputMapDocument))]
internal sealed partial class InputMapJsonContext : JsonSerializerContext;

/// <summary>The version of an input map of any version: every other property is skipped.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
internal sealed class InputMapVersionDocument
{
    /// <summary>The value as read, of any JSON type. <see cref="JsonValueKind.Undefined"/> when it is missing.</summary>
    public JsonElement Version { get; set; }
}

/// <summary>
/// An input map as JSON holds it. In this and the other documents a <see langword="null"/> string is a property the file
/// leaves out, and the other properties start at the definition records' defaults.
/// </summary>
internal sealed class InputMapDocument
{
    /// <summary>Declared so the property is known; <see cref="InputMapVersionDocument"/> has read it.</summary>
    public JsonElement Version { get; set; }

    [DisallowNull]
    public string? Name { get; set; }

    public InputContextDocument[] Contexts { get; set; } = [];
}

/// <summary>A context as JSON holds it.</summary>
internal sealed class InputContextDocument
{
    [DisallowNull]
    public string? Name { get; set; }

    public InputActionDocument[] Actions { get; set; } = [];

    public bool TextEntry { get; set; }

    public bool BlocksLowerContexts { get; set; }
}

/// <summary>An action as JSON holds it.</summary>
internal sealed class InputActionDocument
{
    [DisallowNull]
    public string? Name { get; set; }

    [DisallowNull]
    public string? Kind { get; set; }

    public InputBindingDocument[] Bindings { get; set; } = [];

    public InputProcessorDocument[] Processors { get; set; } = [];

    public bool PassThrough { get; set; }

    public float PressThreshold { get; set; } = InputActionDefinition.DefaultPressThreshold;

    public bool KeyRepeat { get; set; }
}

/// <summary>A binding as JSON holds it: a control, or a composite with its parts as properties.</summary>
internal sealed class InputBindingDocument
{
    [DisallowNull]
    public string? Control { get; set; }

    [DisallowNull]
    public string? Composite { get; set; }

    [DisallowNull]
    public string? Negative { get; set; }

    [DisallowNull]
    public string? Positive { get; set; }

    [DisallowNull]
    public string? Up { get; set; }

    [DisallowNull]
    public string? Down { get; set; }

    [DisallowNull]
    public string? Left { get; set; }

    [DisallowNull]
    public string? Right { get; set; }

    [DisallowNull]
    public string? X { get; set; }

    [DisallowNull]
    public string? Y { get; set; }

    public string[] Modifiers { get; set; } = [];

    public InputProcessorDocument[] Processors { get; set; } = [];
}

/// <summary>
/// A processor as JSON holds it. The arguments are kept as read, because their type depends on the kind;
/// <see cref="JsonValueKind.Undefined"/> is one the file leaves out.
/// </summary>
internal sealed class InputProcessorDocument
{
    [DisallowNull]
    public string? Kind { get; set; }

    public JsonElement Lower { get; set; }

    public JsonElement Upper { get; set; }

    public JsonElement X { get; set; }

    public JsonElement Y { get; set; }
}
