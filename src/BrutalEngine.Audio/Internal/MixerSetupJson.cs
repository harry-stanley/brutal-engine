using System;
using System.Collections.Generic;
using System.Text.Json;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// Reads the JSON form of a mixer setup, for <see cref="AudioMixerSetup.FromJson"/>. The first problem is thrown as a
/// <see cref="JsonException"/> with its JSON path, by the serializer or by the mapping, and <see cref="Read"/> turns it
/// into the error. Allocates; not used in a frame. Stateless and safe to use from any thread.
/// </summary>
internal static class MixerSetupJson
{
    /// <summary>The largest input <see cref="Read"/> takes, in bytes: 1 MiB.</summary>
    internal const int MaxBytes = 1024 * 1024;

    /// <summary>The deepest nesting <see cref="Read"/> takes, in objects and arrays, the root object included.</summary>
    internal const int MaxDepth = 32;

    /// <summary>The version of the format that <see cref="Read"/> reads and <see cref="MixerSetupJsonWriter"/> writes.</summary>
    internal const int FormatVersion = 1;

    // The most characters of a path or a value from the file that a message shows.
    private const int MaxShownChars = 256;

    /// <summary>Reads a setup, checking everything about it but the rules of <see cref="AudioMixerSetup.Resolve"/>.</summary>
    /// <param name="utf8">The mixer setup's bytes.</param>
    /// <returns>
    /// The setup, with the buses the file lists and no null in it, or the first failure as
    /// <see cref="AudioMixerSetup.FromJson"/> documents.
    /// </returns>
    internal static Result<AudioMixerSetup> Read(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes)
        {
            return Error(ErrorKind.InvalidData, Invariant($"{utf8.Length} bytes, expected at most {MaxBytes}"));
        }

        try
        {
            // On its own first, so that a newer setup with properties this version doesn't know is reported as newer.
            int version = ReadVersion(utf8);
            if (version > FormatVersion)
            {
                return Error(
                    ErrorKind.Unsupported, Invariant($"version {version} is newer than {FormatVersion}, the newest this engine reads"));
            }

            // Not null: the version was read from an object.
            MixerSetupDocument setup = JsonSerializer.Deserialize(utf8, MixerSetupJsonContext.Default.MixerSetupDocument)!;
            return new AudioMixerSetup { Buses = Map(setup.Buses, "buses", Bus) };
        }
        catch (JsonException exception)
        {
            return Error(ErrorKind.InvalidData, Describe(exception));
        }
    }

    // Reads the whole input, so malformed JSON is found here wherever it is.
    private static int ReadVersion(ReadOnlySpan<byte> utf8)
    {
        MixerSetupVersionDocument setup = JsonSerializer.Deserialize(utf8, MixerSetupJsonContext.Default.MixerSetupVersionDocument)
            ?? throw Problem("", "null, expected an object");
        if (setup.Version.ValueKind != JsonValueKind.Number || !setup.Version.TryGetInt32(out int version) || version < FormatVersion)
        {
            string missing = setup.Version.ValueKind == JsonValueKind.Undefined ? "missing, " : "";
            throw Problem("version", Invariant($"{missing}expected {FormatVersion}"));
        }

        return version;
    }

    private static AudioBusSetup Bus(BusDocument bus, string path) => new()
    {
        Name = bus.Name ?? throw Problem(path + ".name", "missing"),
        Parent = bus.Parent,
        Volume = Finite(bus.Volume, path + ".volume"),
        Pan = Finite(bus.Pan, path + ".pan"),
        Mute = bus.Mute,
        Solo = bus.Solo,
        Effects = Map(bus.Effects, path + ".effects", Effect),
    };

    private static AudioEffectSettings Effect(EffectDocument effect, string path)
    {
        AudioEffectKind kind = effect.Kind switch
        {
            "none" => AudioEffectKind.None,
            "lowPass" => AudioEffectKind.LowPass,
            "highPass" => AudioEffectKind.HighPass,
            "reverb" => AudioEffectKind.Reverb,
            "compressor" => AudioEffectKind.Compressor,
            "limiter" => AudioEffectKind.Limiter,
            "custom" => AudioEffectKind.Custom,
            _ => throw Problem(
                path + ".kind",
                (effect.Kind is null ? "missing" : $"'{AudioMixerSetup.Printable(effect.Kind, MaxShownChars)}'")
                    + ", expected none, lowPass, highPass, reverb, compressor, limiter or custom"),
        };
        bool isFilter = kind is AudioEffectKind.LowPass or AudioEffectKind.HighPass;
        bool isReverb = kind == AudioEffectKind.Reverb;
        bool isCompressor = kind == AudioEffectKind.Compressor;
        bool isLimiter = kind == AudioEffectKind.Limiter;
        if (effect.Name is null == (kind == AudioEffectKind.Custom))
        {
            throw Problem(path + ".name", effect.Name is null ? "missing" : "not a setting of this kind of effect");
        }

        // The settings of every kind, because one that isn't of the effect's kind must not be there.
        FilterSettings filter = new(
            Setting(effect.CutoffHz, isFilter, path + ".cutoffHz"),
            Setting(effect.Q, isFilter, path + ".q"));
        ReverbSettings reverb = new(
            Setting(effect.RoomSize, isReverb, path + ".roomSize"),
            Setting(effect.Damping, isReverb, path + ".damping"),
            Setting(effect.Wet, isReverb, path + ".wet"),
            Setting(effect.Dry, isReverb, path + ".dry"),
            Setting(effect.Width, isReverb, path + ".width"));
        CompressorSettings compressor = new(
            Setting(effect.ThresholdDb, isCompressor, path + ".thresholdDb"),
            Setting(effect.Ratio, isCompressor, path + ".ratio"),
            Setting(effect.AttackMs, isCompressor, path + ".attackMs"),
            Setting(effect.ReleaseMs, isCompressor || isLimiter, path + ".releaseMs"),
            Setting(effect.MakeupDb, isCompressor, path + ".makeupDb"));
        LimiterSettings limiter = new(Setting(effect.CeilingDb, isLimiter, path + ".ceilingDb"), compressor.ReleaseMs);
        return kind switch
        {
            AudioEffectKind.LowPass => AudioEffectSettings.LowPass(filter),
            AudioEffectKind.HighPass => AudioEffectSettings.HighPass(filter),
            AudioEffectKind.Reverb => AudioEffectSettings.Reverb(reverb),
            AudioEffectKind.Compressor => AudioEffectSettings.Compressor(compressor),
            AudioEffectKind.Limiter => AudioEffectSettings.Limiter(limiter),
            AudioEffectKind.Custom => AudioEffectSettings.Custom(effect.Name!),
            _ => default,
        };
    }

    /// <summary>Reads a setting that must be there when it is one of the effect's kind, and must not be otherwise.</summary>
    private static float Setting(JsonElement value, bool isOfKind, string path) => (isOfKind, value.ValueKind) switch
    {
        (false, JsonValueKind.Undefined) => 0f,
        (false, _) => throw Problem(path, "not a setting of this kind of effect"),
        (true, JsonValueKind.Number) when value.TryGetSingle(out float number) => Finite(number, path),
        (true, JsonValueKind.Undefined) => throw Problem(path, "missing, expected a number"),
        _ => throw Problem(path, "expected a number"),
    };

    // A number too large for a float is read as an infinity.
    private static float Finite(float number, string path) =>
        float.IsFinite(number) ? number : throw Problem(path, "the number is too large");

    private static IReadOnlyList<T> Map<TDocument, T>(TDocument[] documents, string path, Func<TDocument, string, T> map)
    {
        var items = new T[documents.Length];
        for (int i = 0; i < items.Length; i++)
        {
            // The serializer refuses a null property, but not a null item.
            string itemPath = Invariant($"{path}[{i}]");
            items[i] = documents[i] is { } document ? map(document, itemPath) : throw Problem(itemPath, "unexpected null");
        }

        // Not the array itself, which a cast of the setup's list would make writable.
        return [.. items];
    }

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
        return (path.Length == 0 ? "" : AudioMixerSetup.Printable(path, MaxShownChars) + ": ") + problem + position;
    }

    private static EngineError Error(ErrorKind kind, string message) => new(kind, "mixer setup JSON: " + message);

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}
