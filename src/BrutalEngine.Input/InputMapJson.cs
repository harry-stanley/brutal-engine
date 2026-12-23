using System;
using System.Collections.Generic;
using System.Text.Json;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// Reads the JSON form of an input map (docs/design/input.md, section 9) into a definition, for
/// <see cref="InputMap.FromJson"/>. The first problem is thrown as a <see cref="JsonException"/> with its JSON path, by
/// the serializer or by the mapping, and <see cref="Read"/> turns it into the error. The members that
/// <see cref="UserBindingsJson"/> uses too are internal. Allocates; not used in a frame. Stateless and thread-safe.
/// </summary>
internal static class InputMapJson
{
    /// <summary>The largest input <see cref="Read"/> takes, in bytes: 1 MiB.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>The deepest nesting <see cref="Read"/> takes, in objects and arrays, the root object included.</summary>
    public const int MaxDepth = 32;

    /// <summary>The version of the format that <see cref="Read"/> reads and <see cref="InputMapJsonWriter"/> writes.</summary>
    public const int FormatVersion = 1;

    /// <summary>Reads a definition, checking everything about it but the rules of <see cref="InputMap.Create"/>.</summary>
    /// <param name="utf8Json">The input map's bytes.</param>
    /// <returns>The definition, with no null in it, or the first failure as <see cref="InputMap.FromJson"/> documents.</returns>
    public static Result<InputMapDefinition> Read(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length > MaxBytes)
        {
            return Error(ErrorKind.InvalidData, Invariant($"{utf8Json.Length} bytes, expected at most {MaxBytes}"));
        }

        try
        {
            // On its own first, so that a newer map with properties this version doesn't know is reported as newer.
            int version = ReadVersion(utf8Json);
            if (version > FormatVersion)
            {
                return Error(
                    ErrorKind.Unsupported, Invariant($"version {version} is newer than {FormatVersion}, the newest this engine reads"));
            }

            // Not null: the version was read from an object.
            InputMapDocument map = JsonSerializer.Deserialize(utf8Json, InputMapJsonContext.Default.InputMapDocument)!;
            return new InputMapDefinition { Name = Required(map.Name, "name"), Contexts = Map(map.Contexts, "contexts", Context) };
        }
        catch (JsonException exception)
        {
            return Error(
                ErrorKind.InvalidData,
                Describe(exception, "an unknown or repeated property, or a value of the wrong type", InputMessageText.MaxQuotedChars));
        }
    }

    // Reads the whole input, so malformed JSON is found here wherever it is.
    private static int ReadVersion(ReadOnlySpan<byte> utf8Json)
    {
        InputMapVersionDocument map = JsonSerializer.Deserialize(utf8Json, InputMapJsonContext.Default.InputMapVersionDocument)
            ?? throw Problem("", "null, expected an object");
        return Version(map.Version, FormatVersion);
    }

    /// <summary>Reads the <c>version</c> of a file.</summary>
    /// <param name="value">The value, of any JSON type or missing.</param>
    /// <param name="current">The version this engine writes, the only one it reads.</param>
    /// <returns>The version, <paramref name="current"/> or a higher one.</returns>
    /// <exception cref="JsonException">It is missing, lower or not an <see cref="int"/>.</exception>
    internal static int Version(JsonElement value, int current)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version) || version < current)
        {
            string missing = value.ValueKind == JsonValueKind.Undefined ? "missing, " : "";
            throw Problem("version", Invariant($"{missing}expected {current}"));
        }

        return version;
    }

    private static InputContextDefinition Context(InputContextDocument context, string path) => new()
    {
        Name = Required(context.Name, path + ".name"),
        Actions = Map(context.Actions, path + ".actions", Action),
        TextEntry = context.TextEntry,
        BlocksLowerContexts = context.BlocksLowerContexts,
    };

    private static InputActionDefinition Action(InputActionDocument action, string path) => new()
    {
        Name = Required(action.Name, path + ".name"),
        Kind = action.Kind switch
        {
            "button" => ActionKind.Button,
            "axis1d" => ActionKind.Axis1D,
            "axis2d" => ActionKind.Axis2D,
            _ => throw UnknownName(action.Kind, path + ".kind", "button, axis1d or axis2d"),
        },
        Bindings = Map(action.Bindings, path + ".bindings", Binding),
        Processors = Map(action.Processors, path + ".processors", Processor),
        PassThrough = action.PassThrough,
        PressThreshold = action.PressThreshold,
        KeyRepeat = action.KeyRepeat,
    };

    private static InputBinding Binding(InputBindingDocument binding, string path)
    {
        if ((binding.Control is null) == (binding.Composite is null))
        {
            throw Problem(
                path,
                binding.Control is null
                    ? "neither control nor composite, expected one of them"
                    : "both control and composite, expected one of them");
        }

        return new()
        {
            Control = binding.Control is null ? default : Control(binding.Control, path + ".control"),
            Composite = binding.Composite switch
            {
                null => CompositeKind.None,
                "axis1d" => CompositeKind.Axis1D,
                "axis2d" => CompositeKind.Axis2D,
                "vector2" => CompositeKind.Vector2,
                _ => throw UnknownName(binding.Composite, path + ".composite", "axis1d, axis2d or vector2"),
            },
            Parts = Parts(binding, path),
            Modifiers = Map(binding.Modifiers, path + ".modifiers", Control),
            Processors = Map(binding.Processors, path + ".processors", Processor),
        };
    }

    // Whether the parts are the composite's is InputMap.Create's rule. A simple binding's are refused here, by their name.
    private static List<CompositeControl> Parts(InputBindingDocument binding, string path)
    {
        List<CompositeControl> parts = [];
        Add(CompositePart.Negative, binding.Negative, ".negative");
        Add(CompositePart.Positive, binding.Positive, ".positive");
        Add(CompositePart.Up, binding.Up, ".up");
        Add(CompositePart.Down, binding.Down, ".down");
        Add(CompositePart.Left, binding.Left, ".left");
        Add(CompositePart.Right, binding.Right, ".right");
        Add(CompositePart.X, binding.X, ".x");
        Add(CompositePart.Y, binding.Y, ".y");
        return parts;

        void Add(CompositePart part, string? control, string name)
        {
            if (control is null)
            {
                return;
            }

            if (binding.Composite is null)
            {
                throw Problem(path + name, "a composite's part, expected none in a simple binding");
            }

            parts.Add(new(part, Control(control, path + name)));
        }
    }

    private static InputControl Control(string text, string path) =>
        InputControl.TryParse(text, out InputControl control)
            ? control
            : throw Problem(path, $"'{InputMessageText.Quote(text)}', expected a control such as key:Space");

    private static InputProcessor Processor(InputProcessorDocument processor, string path)
    {
        // The JSON type of the bounds and of the factors: Undefined when the kind doesn't take them, True for either bool.
        (ProcessorKind kind, JsonValueKind bounds, JsonValueKind factors) = processor.Kind switch
        {
            "deadzone" => (ProcessorKind.Deadzone, JsonValueKind.Number, JsonValueKind.Undefined),
            "scale" => (ProcessorKind.Scale, JsonValueKind.Undefined, JsonValueKind.Number),
            "invert" => (ProcessorKind.Invert, JsonValueKind.Undefined, JsonValueKind.True),
            "normalize" => (ProcessorKind.Normalize, JsonValueKind.Undefined, JsonValueKind.Undefined),
            _ => throw UnknownName(processor.Kind, path + ".kind", "deadzone, scale, invert or normalize"),
        };
        float lower = Argument(processor.Lower, bounds, path + ".lower");
        float upper = Argument(processor.Upper, bounds, path + ".upper");
        float x = Argument(processor.X, factors, path + ".x");
        float y = Argument(processor.Y, factors, path + ".y");
        return kind == ProcessorKind.Deadzone
            ? InputProcessor.Unchecked(kind, lower, upper)
            : InputProcessor.Unchecked(kind, x, y);
    }

    private static float Argument(JsonElement value, JsonValueKind expected, string path) => (expected, value.ValueKind) switch
    {
        (JsonValueKind.Undefined, JsonValueKind.Undefined) => 0f,
        (JsonValueKind.Undefined, _) => throw Problem(path, "not an argument of this kind of processor"),
        (JsonValueKind.Number, JsonValueKind.Number) when value.TryGetSingle(out float number) => number,
        (JsonValueKind.True, JsonValueKind.True) => 1f,
        (JsonValueKind.True, JsonValueKind.False) => 0f,
        _ => throw Problem(path, expected == JsonValueKind.Number ? "expected a number" : "expected true or false"),
    };

    /// <summary>Maps each item of a list, giving <paramref name="map"/> the item and its path.</summary>
    /// <returns>The mapped items, in a new array.</returns>
    /// <exception cref="JsonException">An item is <see langword="null"/>, or <paramref name="map"/> throws one.</exception>
    internal static T[] Map<TDocument, T>(TDocument[] documents, string path, Func<TDocument, string, T> map)
    {
        var items = new T[documents.Length];
        for (int i = 0; i < items.Length; i++)
        {
            // The serializer refuses a null property, but not a null item.
            string itemPath = Invariant($"{path}[{i}]");
            items[i] = documents[i] is { } document ? map(document, itemPath) : throw Problem(itemPath, "unexpected null");
        }

        return items;
    }

    /// <summary>The value of a property that has to be there, or a thrown <see cref="Problem"/> when the file leaves it out.</summary>
    internal static string Required(string? value, string path) => value ?? throw Problem(path, "missing");

    private static JsonException UnknownName(string? name, string path, string expected) =>
        Problem(path, name is null ? "missing, expected " + expected : $"'{InputMessageText.Quote(name)}', expected {expected}");

    /// <summary>A problem the serializer can't see. Without a position: the documents don't keep any.</summary>
    internal static JsonException Problem(string path, string problem) => new(problem, path, null, null);

    /// <summary>The message of a failure: its path, the problem and, from the serializer, the position.</summary>
    /// <param name="exception">What the serializer threw, or a <see cref="Problem"/>.</param>
    /// <param name="shape">What the serializer refuses in well-formed JSON.</param>
    /// <param name="maxQuotedChars">The most characters of the path to keep.</param>
    /// <returns>The message, without the name of the format before it.</returns>
    internal static string Describe(JsonException exception, string shape, int maxQuotedChars)
    {
        // The serializer's own messages name .NET types and quote the file at any length, so only their path and position
        // are kept. It wraps the JSON reader's exception, itself a JsonException, when the input isn't JSON or nests too deep.
        string path = exception.Path is ['$', .. string inRoot] ? inRoot.TrimStart('.') : exception.Path ?? "";
        string problem = exception switch
        {
            { LineNumber: null } => exception.Message,
            { InnerException: JsonException } => Invariant($"malformed JSON, or nested deeper than {MaxDepth} levels"),
            _ => shape,
        };
        string position = exception.LineNumber is { } line
            ? Invariant($" (line {line + 1}, column {exception.BytePositionInLine + 1})")
            : "";
        return (path.Length == 0 ? "" : InputMessageText.Quote(path, maxQuotedChars) + ": ") + problem + position;
    }

    private static EngineError Error(ErrorKind kind, string message) => new(kind, "input map JSON: " + message);

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
