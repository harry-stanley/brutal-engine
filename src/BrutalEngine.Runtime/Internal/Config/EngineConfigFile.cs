using System;
using System.Collections.Generic;
using System.Text.Json;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Internal.Config;

/// <summary>
/// The player's config file, <c>user://engine.json</c> (docs/design/runtime.md section 1, "Config file"): one JSON
/// object of the dotted keys in <see cref="ConfigKeys"/>, read with <see cref="Utf8JsonReader"/> (no reflection, so
/// NativeAOT-safe). Each property holds a key's value, or <see langword="null"/> when the file doesn't set it validly.
/// </summary>
/// <remarks>
/// <para>
/// The file belongs to the player, so nothing in it stops the game. Invalid JSON (an empty file included) or a root that
/// isn't an object is one <see cref="Core.Logging.LogLevel.Warning"/> naming the file, and the whole file is ignored. An
/// unknown key, a repeated key (the later value), a value of the wrong JSON type and a bad value are one warning each,
/// naming the key, and only that key is ignored; their warnings are kept only when the document is valid JSON. A UTF-8
/// byte order mark is skipped. The warnings are kept in <see cref="Warnings"/> for the host, which logs them once it has
/// applied the file's <see cref="LogLevel"/>.
/// </para>
/// <para>Immutable and thread-safe once read. Reading allocates (start-up only).</para>
/// </remarks>
internal sealed class EngineConfigFile
{
    /// <summary>The file's path, as warnings name it.</summary>
    public const string Path = "user://engine.json";

    /// <summary>The window's content size from <see cref="ConfigKeys.WindowSize"/>.</summary>
    public WindowSize? WindowSize { get; private set; }

    /// <summary>The window's mode from <see cref="ConfigKeys.WindowMode"/>.</summary>
    public WindowMode? WindowMode { get; private set; }

    /// <summary>The adapter selection from <see cref="ConfigKeys.GraphicsAdapter"/>.</summary>
    public AdapterSelection? Adapter { get; private set; }

    /// <summary>The present mode from <see cref="ConfigKeys.GraphicsPresentMode"/>.</summary>
    public PresentMode? PresentMode { get; private set; }

    /// <summary>Graphics validation from <see cref="ConfigKeys.GraphicsValidation"/>.</summary>
    public bool? Validation { get; private set; }

    /// <summary>The logger's minimum level from <see cref="ConfigKeys.LogLevel"/>.</summary>
    public LogLevel? LogLevel { get; private set; }

    /// <summary>One <see cref="Core.Logging.LogLevel.Warning"/> line for each thing the file had that is ignored, in file order.</summary>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    /// <summary>Reads the file's bytes, keeping a warning for each thing it ignores.</summary>
    /// <param name="utf8">The file's contents.</param>
    /// <returns>The keys the file sets validly, with the warnings; no keys and one warning when the whole file is ignored.</returns>
    public static EngineConfigFile Read(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> byteOrderMark = [0xEF, 0xBB, 0xBF];
        EngineConfigFile file = new();
        List<string> warnings = [];
        try
        {
            if (!file.TryReadRoot(utf8.StartsWith(byteOrderMark) ? utf8[byteOrderMark.Length..] : utf8, warnings))
            {
                return new EngineConfigFile { Warnings = [$"The config file '{Path}' must hold one JSON object, so it is ignored."] };
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that isn't valid UTF-8, found when it is read.
            return new EngineConfigFile { Warnings = [$"The config file '{Path}' isn't valid JSON, so it is ignored: {exception.Message}"] };
        }

        file.Warnings = warnings;
        return file;
    }

    /// <summary>Applies the keys the file sets over <paramref name="options"/>; <see cref="LogLevel"/> isn't an option.</summary>
    /// <param name="options">The options to change.</param>
    /// <returns>The options with the file's values: the same instance when the file sets no option.</returns>
    public EngineOptions ApplyTo(EngineOptions options)
    {
        WindowOptions window = options.Window;
        window = WindowSize is { } size ? window with { ContentSize = size } : window;
        window = WindowMode is { } mode ? window with { Mode = mode } : window;
        GraphicsSettings graphics = options.Graphics;
        graphics = Adapter is { } adapter ? graphics with { Adapter = adapter } : graphics;
        graphics = PresentMode is { } present ? graphics with { PresentMode = present } : graphics;
        graphics = Validation is { } validation ? graphics with { Validation = validation } : graphics;
        return ReferenceEquals(window, options.Window) && ReferenceEquals(graphics, options.Graphics)
            ? options
            : options with { Window = window, Graphics = graphics };
    }

    // Each key's bit in the set of keys seen, so a repeat is found without a collection; 0 for an unknown key.
    private static int KeyBit(string key) => key switch
    {
        ConfigKeys.WindowSize => 1 << 0,
        ConfigKeys.WindowMode => 1 << 1,
        ConfigKeys.GraphicsAdapter => 1 << 2,
        ConfigKeys.GraphicsPresentMode => 1 << 3,
        ConfigKeys.GraphicsValidation => 1 << 4,
        ConfigKeys.LogLevel => 1 << 5,
        _ => 0,
    };

    // Reads the document into this instance, collecting a warning per ignored key; false when the root isn't an object.
    // The reader's default options allow no comments, no trailing commas and nothing after the root, and it throws
    // JsonException for invalid JSON, so a document whose end is broken throws even after its keys were read.
    private bool TryReadRoot(ReadOnlySpan<byte> utf8, List<string> warnings)
    {
        Utf8JsonReader reader = new(utf8);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            _ = reader.Read();
            return false;
        }

        int seen = 0;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string key = reader.GetString()!;
            _ = reader.Read();
            int bit = KeyBit(key);
            string? warning = bit == 0 ? $"In '{Path}', the unknown key '{key}' is ignored."
                : (seen & bit) != 0 ? $"In '{Path}', the key '{key}' appears more than once, so the later value is ignored."
                : ReadValue(key, ref reader);
            seen |= bit;
            if (warning is not null)
            {
                warnings.Add(warning);
            }

            reader.Skip();
        }

        _ = reader.Read();
        return true;
    }

    // Reads a known key's value at the reader; the warning when its JSON type or its value is wrong, else null.
    private string? ReadValue(string key, ref Utf8JsonReader reader)
    {
        if (key == ConfigKeys.GraphicsValidation)
        {
            if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
            {
                return $"In '{Path}', the key '{key}' must be true or false, so it is ignored.";
            }

            Validation = reader.GetBoolean();
            return null;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            return $"In '{Path}', the key '{key}' must be a string, so it is ignored.";
        }

        string value = reader.GetString()!;
        switch (key)
        {
            case ConfigKeys.WindowSize when ConfigKeys.TryParseSize(value, out WindowSize size):
                WindowSize = size;
                return null;
            case ConfigKeys.WindowMode when ConfigKeys.TryParseWindowMode(value, out WindowMode mode):
                WindowMode = mode;
                return null;
            case ConfigKeys.GraphicsAdapter when AdapterSelection.TryParse(value, out AdapterSelection adapter):
                Adapter = adapter;
                return null;
            case ConfigKeys.GraphicsPresentMode when ConfigKeys.TryParsePresentMode(value, out PresentMode present):
                PresentMode = present;
                return null;
            case ConfigKeys.LogLevel when ConfigKeys.TryParseLogLevel(value, out LogLevel level):
                LogLevel = level;
                return null;
            default:
                return $"In '{Path}', the key '{key}' has the bad value '{value}' (expected {ConfigKeys.Expected(key)}), so it is ignored.";
        }
    }
}
