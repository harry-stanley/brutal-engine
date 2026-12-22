using System;
using System.Text.Json;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// Reads the JSON form of an input map (docs/design/input.md, section 9) into a definition, for
/// <see cref="InputMap.FromJson"/>. The first problem is thrown as a <see cref="JsonException"/> with its JSON path, by
/// the serializer or by the mapping, and <see cref="Read"/> turns it into the error. Allocates; not used in a frame.
/// Stateless and thread-safe.
/// </summary>
internal static class InputMapJson
{
    /// <summary>The largest input <see cref="Read"/> takes, in bytes: 1 MiB.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>The deepest nesting <see cref="Read"/> takes, in objects and arrays, the root object included.</summary>
    public const int MaxDepth = 32;

    private const int FormatVersion = 1;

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
            return Error(ErrorKind.InvalidData, Describe(exception));
        }
    }

    // Reads the whole input, so malformed JSON is found here wherever it is.
    private static int ReadVersion(ReadOnlySpan<byte> utf8Json)
    {
        InputMapVersionDocument map = JsonSerializer.Deserialize(utf8Json, InputMapJsonContext.Default.InputMapVersionDocument)
            ?? throw Problem("", "null, expected an object");
        if (map.Version.ValueKind != JsonValueKind.Number || !map.Version.TryGetInt32(out int version) || version < FormatVersion)
        {
            string missing = map.Version.ValueKind == JsonValueKind.Undefined ? "missing, " : "";
            throw Problem("version", Invariant($"{missing}expected {FormatVersion}"));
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
        PassThrough = action.PassThrough,
        PressThreshold = action.PressThreshold,
        KeyRepeat = action.KeyRepeat,
    };

    private static InputBinding Binding(InputBindingDocument binding, string path) =>
        new() { Control = Control(Required(binding.Control, path + ".control"), path + ".control") };

    private static InputControl Control(string text, string path) =>
        InputControl.TryParse(text, out InputControl control)
            ? control
            : throw Problem(path, $"'{InputMessageText.Quote(text)}', expected a control such as key:Space");

    private static T[] Map<TDocument, T>(TDocument[] documents, string path, Func<TDocument, string, T> map)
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

    private static string Required(string? value, string path) => value ?? throw Problem(path, "missing");

    private static JsonException UnknownName(string? name, string path, string expected) =>
        Problem(path, name is null ? "missing, expected " + expected : $"'{InputMessageText.Quote(name)}', expected {expected}");

    // A problem the serializer can't see. Without a position: the documents don't keep any.
    private static JsonException Problem(string path, string problem) => new(problem, path, null, null);

    // The serializer's own messages name .NET types and quote the file at any length, so only their path and position are
    // kept. It wraps the JSON reader's exception, itself a JsonException, when the input isn't JSON or nests too deep.
    private static string Describe(JsonException exception)
    {
        string path = exception.Path is ['$', .. string inRoot] ? inRoot.TrimStart('.') : exception.Path ?? "";
        string problem = exception switch
        {
            { LineNumber: null } => exception.Message,
            { InnerException: JsonException } => Invariant($"malformed JSON, or nested deeper than {MaxDepth} levels"),
            _ => "an unknown or repeated property, or a value of the wrong type",
        };
        string position = exception.LineNumber is { } line
            ? Invariant($" (line {line + 1}, column {exception.BytePositionInLine + 1})")
            : "";
        return (path.Length == 0 ? "" : InputMessageText.Quote(path) + ": ") + problem + position;
    }

    private static EngineError Error(ErrorKind kind, string message) => new(kind, "input map JSON: " + message);

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
