using System;
using System.Buffers;
using System.Text.Json;
using BrutalEngine.Audio.Effects;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// Writes the JSON form of a mixer setup, which <see cref="MixerSetupJson"/> reads, for
/// <see cref="AudioMixerSetup.ToJson"/>. Allocates; not used in a frame. Stateless and safe to use from any thread.
/// </summary>
internal static class MixerSetupJsonWriter
{
    /// <summary>Writes buses in the order given.</summary>
    /// <param name="buses">
    /// Buses that <see cref="AudioMixerSetup.Resolve"/> has checked. At most 64 of them with short names and 4 effects each,
    /// so the JSON is far smaller than the 1 MiB <see cref="MixerSetupJson.Read"/> takes.
    /// </param>
    /// <returns>The JSON as UTF-8, in a new array.</returns>
    internal static byte[] Write(ReadOnlySpan<ResolvedBus> buses)
    {
        ArrayBufferWriter<byte> buffer = new();
        JsonWriterOptions options = new()
        {
            Indented = true,
            IndentSize = 2,
            NewLine = "\n", // not the platform's
        };
        using (Utf8JsonWriter json = new(buffer, options))
        {
            json.WriteStartObject();
            json.WriteNumber("version", MixerSetupJson.FormatVersion);
            if (!buses.IsEmpty)
            {
                json.WriteStartArray("buses");
                foreach (ResolvedBus bus in buses)
                {
                    WriteBus(json, bus.Bus);
                }

                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteBus(Utf8JsonWriter json, AudioBusSetup bus)
    {
        json.WriteStartObject();
        json.WriteString("name", bus.Name);
        if (bus.Parent is not null)
        {
            json.WriteString("parent", bus.Parent);
        }

        if (bus.Volume != 1f)
        {
            WriteNumber(json, "volume", bus.Volume);
        }

        if (bus.Pan != 0f)
        {
            WriteNumber(json, "pan", bus.Pan);
        }

        WriteFlag(json, "mute", bus.Mute);
        WriteFlag(json, "solo", bus.Solo);
        if (bus.Effects.Count > 0)
        {
            json.WriteStartArray("effects");
            foreach (AudioEffectSettings effect in bus.Effects)
            {
                WriteEffect(json, effect);
            }

            json.WriteEndArray();
        }

        json.WriteEndObject();
    }

    // Every setting of the kind, at any value: the reader requires them all.
    private static void WriteEffect(Utf8JsonWriter json, AudioEffectSettings effect)
    {
        json.WriteStartObject();
        switch (effect.Kind)
        {
            case AudioEffectKind.LowPass:
                WriteFilter(json, "lowPass", effect.Filter);
                break;

            case AudioEffectKind.HighPass:
                WriteFilter(json, "highPass", effect.Filter);
                break;

            case AudioEffectKind.Reverb:
                ReverbSettings reverb = effect.ReverbParameters;
                json.WriteString("kind", "reverb");
                WriteNumber(json, "roomSize", reverb.RoomSize);
                WriteNumber(json, "damping", reverb.Damping);
                WriteNumber(json, "wet", reverb.Wet);
                WriteNumber(json, "dry", reverb.Dry);
                WriteNumber(json, "width", reverb.Width);
                break;

            case AudioEffectKind.Compressor:
                CompressorSettings compressor = effect.CompressorParameters;
                json.WriteString("kind", "compressor");
                WriteNumber(json, "thresholdDb", compressor.ThresholdDb);
                WriteNumber(json, "ratio", compressor.Ratio);
                WriteNumber(json, "attackMs", compressor.AttackMs);
                WriteNumber(json, "releaseMs", compressor.ReleaseMs);
                WriteNumber(json, "makeupDb", compressor.MakeupDb);
                break;

            case AudioEffectKind.Limiter:
                json.WriteString("kind", "limiter");
                WriteNumber(json, "ceilingDb", effect.LimiterParameters.CeilingDb);
                WriteNumber(json, "releaseMs", effect.LimiterParameters.ReleaseMs);
                break;

            case AudioEffectKind.Custom:
                json.WriteString("kind", "custom");
                json.WriteString("name", effect.CustomName);
                break;

            default: // None: the factories make no other kind
                json.WriteString("kind", "none");
                break;
        }

        json.WriteEndObject();
    }

    private static void WriteFilter(Utf8JsonWriter json, string kind, FilterSettings filter)
    {
        json.WriteString("kind", kind);
        WriteNumber(json, "cutoffHz", filter.CutoffHz);
        WriteNumber(json, "q", filter.Q);
    }

    // -0 equals 0 but has a text of its own, which would give two equal setups different JSON.
    private static void WriteNumber(Utf8JsonWriter json, string name, float value) =>
        json.WriteNumber(name, value == 0f ? 0f : value);

    private static void WriteFlag(Utf8JsonWriter json, string name, bool value)
    {
        if (value)
        {
            json.WriteBoolean(name, value);
        }
    }
}
