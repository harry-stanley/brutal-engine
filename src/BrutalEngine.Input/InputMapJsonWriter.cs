using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace BrutalEngine.Input;

/// <summary>
/// Writes a checked definition as the canonical JSON of an input map (docs/design/input.md, section 9), for
/// <see cref="InputMap.ToJson"/>: the form <see cref="InputMapJson"/> reads, with one text for each content. Changing
/// what it writes changes every map's <see cref="InputMap.ContentHash"/>. Allocates; not used in a frame. Stateless and
/// thread-safe.
/// </summary>
internal static class InputMapJsonWriter
{
    /// <summary>Writes a definition.</summary>
    /// <param name="map">The definition of a map, which has passed the rules of <see cref="InputMap.Create"/>.</param>
    /// <returns>The JSON as UTF-8, in a new array.</returns>
    public static byte[] Write(InputMapDefinition map)
    {
        ArrayBufferWriter<byte> buffer = new();
        JsonWriterOptions options = new()
        {
            Indented = true,
            IndentSize = 2,
            NewLine = "\n", // not the platform's
            Encoder = JavaScriptEncoder.Default,
        };
        using (Utf8JsonWriter json = new(buffer, options))
        {
            json.WriteStartObject();
            json.WriteNumber("version", InputMapJson.FormatVersion);
            json.WriteString("name", map.Name);
            WriteList(json, "contexts", map.Contexts, WriteContext);
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteContext(Utf8JsonWriter json, InputContextDefinition context)
    {
        json.WriteStartObject();
        json.WriteString("name", context.Name);
        WriteList(json, "actions", context.Actions, WriteAction);
        WriteFlag(json, "textEntry", context.TextEntry);
        WriteFlag(json, "blocksLowerContexts", context.BlocksLowerContexts);
        json.WriteEndObject();
    }

    private static void WriteAction(Utf8JsonWriter json, InputActionDefinition action)
    {
        json.WriteStartObject();
        json.WriteString("name", action.Name);
        json.WriteString("kind", action.Kind switch
        {
            ActionKind.Button => "button",
            ActionKind.Axis1D => "axis1d",
            _ => "axis2d", // Axis2D: the rules refuse an undefined kind
        });
        WriteList(json, "bindings", action.Bindings, WriteBinding);
        WriteList(json, "processors", action.Processors, WriteProcessor);
        WriteFlag(json, "passThrough", action.PassThrough);
        if (action.PressThreshold != InputActionDefinition.DefaultPressThreshold)
        {
            json.WriteNumber("pressThreshold", action.PressThreshold);
        }

        WriteFlag(json, "keyRepeat", action.KeyRepeat);
        json.WriteEndObject();
    }

    private static void WriteBinding(Utf8JsonWriter json, InputBinding binding)
    {
        json.WriteStartObject();
        if (binding.Composite == CompositeKind.None)
        {
            json.WriteString("control", binding.Control.ToString());
        }
        else
        {
            json.WriteString("composite", binding.Composite switch
            {
                CompositeKind.Axis1D => "axis1d",
                CompositeKind.Axis2D => "axis2d",
                _ => "vector2", // Vector2: no action kind takes an undefined composite
            });
            foreach (CompositeControl part in binding.Parts.OrderBy(static part => part.Part))
            {
                json.WriteString(PartName(part.Part), part.Control.ToString());
            }
        }

        WriteList(json, "modifiers", binding.Modifiers, static (json, control) => json.WriteStringValue(control.ToString()));
        WriteList(json, "processors", binding.Processors, WriteProcessor);
        json.WriteEndObject();
    }

    private static string PartName(CompositePart part) => part switch
    {
        CompositePart.Negative => "negative",
        CompositePart.Positive => "positive",
        CompositePart.Up => "up",
        CompositePart.Down => "down",
        CompositePart.Left => "left",
        CompositePart.Right => "right",
        CompositePart.X => "x",
        _ => "y", // Y: a composite has only the parts of its kind
    };

    // Every argument of the kind, at any value: the reader requires them all.
    private static void WriteProcessor(Utf8JsonWriter json, InputProcessor processor)
    {
        json.WriteStartObject();
        switch (processor.Kind)
        {
            case ProcessorKind.Deadzone:
                json.WriteString("kind", "deadzone");
                WriteArgument(json, "lower", processor.X);
                WriteArgument(json, "upper", processor.Y);
                break;

            case ProcessorKind.Scale:
                json.WriteString("kind", "scale");
                WriteArgument(json, "x", processor.X);
                WriteArgument(json, "y", processor.Y);
                break;

            case ProcessorKind.Invert:
                json.WriteString("kind", "invert");
                json.WriteBoolean("x", processor.X != 0f);
                json.WriteBoolean("y", processor.Y != 0f);
                break;

            default: // Normalize: the rules refuse None and an undefined kind
                json.WriteString("kind", "normalize");
                break;
        }

        json.WriteEndObject();
    }

    // -0 equals 0 but has a text of its own, which would give two equal maps different JSON.
    private static void WriteArgument(Utf8JsonWriter json, string name, float value) =>
        json.WriteNumber(name, value == 0f ? 0f : value);

    private static void WriteFlag(Utf8JsonWriter json, string name, bool value)
    {
        if (value)
        {
            json.WriteBoolean(name, value);
        }
    }

    private static void WriteList<T>(Utf8JsonWriter json, string name, IReadOnlyList<T> items, Action<Utf8JsonWriter, T> write)
    {
        if (items.Count == 0)
        {
            return;
        }

        json.WriteStartArray(name);
        foreach (T item in items)
        {
            write(json, item);
        }

        json.WriteEndArray();
    }
}
