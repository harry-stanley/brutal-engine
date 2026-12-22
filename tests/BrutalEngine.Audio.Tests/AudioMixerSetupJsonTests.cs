using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests;

// AudioMixerSetup.FromJson: the format of its documentation. Expected messages, lines and columns are written by hand from
// it. Columns count bytes from 1.
public sealed class AudioMixerSetupJsonTests
{
    private const string Shape = "an unknown or repeated property, or a value of the wrong type";

    private const string Kinds = "expected none, lowPass, highPass, reverb, compressor, limiter or custom";

    // Where InBus and InEffect put what they are given.
    private const string BusPath = "buses[1]";
    private const string EffectPath = BusPath + ".effects[1]";

    // Every setting of every kind of effect, a custom effect's name included.
    private static readonly string[] _settings =
    [
        "name", "cutoffHz", "q", "roomSize", "damping", "wet", "dry", "width", "thresholdDb", "ratio", "attackMs",
        "releaseMs", "makeupDb", "ceilingDb",
    ];

    [Fact]
    public void Example_Reads()
    {
        AudioMixerSetup setup = AssertRead(Example());

        // Only the buses the file lists, without the built-in ones it leaves out.
        AssertSame(
            [
                new() { Name = "master", Effects = [AudioEffectSettings.Limiter(new(CeilingDb: -1f, ReleaseMs: 100f))] },
                new()
                {
                    Name = "cave",
                    Parent = "sfx",
                    Volume = 0.8f,
                    Effects = [AudioEffectSettings.LowPass(new(CutoffHz: 900f, Q: 0.7071f)), AudioEffectSettings.Custom("game.bitcrush")],
                },
            ],
            setup.Buses);
    }

    // Each property on a bus of its own, so a reader that swaps two of them fails, and none in declaration order.
    [Fact]
    public void BusProperties_AreRead()
    {
        const string Json = """
            {
              "buses": [
                { "solo": true, "name": "wind" },
                { "mute": true, "name": "rain" },
                { "effects": [], "pan": -0.25, "volume": 4, "parent": "wind", "name": "hail" },
                { "name": "snow", "solo": false, "mute": false, "pan": 1, "volume": 0 }
              ],
              "version": 1
            }
            """;

        AssertSame(
            [
                new() { Name = "wind", Solo = true },
                new() { Name = "rain", Mute = true },
                new() { Name = "hail", Parent = "wind", Volume = 4f, Pan = -0.25f },
                new() { Name = "snow", Volume = 0f, Pan = 1f },
            ],
            AssertRead(Json).Buses);
        Assert.Empty(AssertRead("""{"version": 1}""").Buses);
        Assert.Empty(AssertRead("""{"version": 1, "buses": []}""").Buses);
    }

    // A kind and all its settings, each with a value of its own.
    [Theory]
    [InlineData("none", "")]
    [InlineData("lowPass", "cutoffHz=900 q=0.7071")]
    [InlineData("highPass", "cutoffHz=20 q=10")]
    [InlineData("reverb", "roomSize=0.1 damping=0.2 wet=0.3 dry=0.4 width=0.5")]
    [InlineData("compressor", "thresholdDb=-20 ratio=4 attackMs=0.1 releaseMs=200 makeupDb=6")]
    [InlineData("limiter", "ceilingDb=-12 releaseMs=1000")]
    [InlineData("custom", "name=\"game.bitcrush\"")]
    public void EffectKinds_HaveTheirSettings(string kind, string settings)
    {
        AudioEffectSettings expected = kind switch
        {
            "none" => default,
            "lowPass" => AudioEffectSettings.LowPass(new(CutoffHz: 900f, Q: 0.7071f)),
            "highPass" => AudioEffectSettings.HighPass(new(CutoffHz: 20f, Q: 10f)),
            "reverb" => AudioEffectSettings.Reverb(new(RoomSize: 0.1f, Damping: 0.2f, Wet: 0.3f, Dry: 0.4f, Width: 0.5f)),
            "compressor" => AudioEffectSettings.Compressor(
                new(ThresholdDb: -20f, Ratio: 4f, AttackMs: 0.1f, ReleaseMs: 200f, MakeupDb: 6f)),
            "limiter" => AudioEffectSettings.Limiter(new(CeilingDb: -12f, ReleaseMs: 1_000f)),
            _ => AudioEffectSettings.Custom("game.bitcrush"),
        };
        string[] own = settings.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] names = [.. own.Select(setting => setting.Split('=')[0])];

        // In any order, the kind last included.
        Assert.Equal(expected, AssertRead(InEffect(Effect([$"kind=\"{kind}\"", .. own]))).Buses[1].Effects[1]);
        Assert.Equal(expected, AssertRead(InEffect(Effect([.. own.Reverse(), $"kind=\"{kind}\""]))).Buses[1].Effects[1]);

        foreach (string missing in names)
        {
            IEnumerable<string> others = own.Where(setting => !setting.StartsWith(missing + "=", StringComparison.Ordinal));
            AssertRefused(
                InEffect(Effect([$"kind=\"{kind}\"", .. others])),
                $"{EffectPath}.{missing}: missing{(missing == "name" ? "" : ", expected a number")}");
        }

        foreach (string foreign in _settings.Except(names))
        {
            // With a value it could have, and null, which isn't the same as leaving it out. The serializer refuses a null name.
            string path = $"{EffectPath}.{foreign}";
            AssertRefused(
                InEffect(Effect([$"kind=\"{kind}\"", .. own, foreign + (foreign == "name" ? "=\"a\"" : "=1")])),
                $"{path}: not a setting of this kind of effect");
            if (foreign != "name")
            {
                AssertRefused(
                    InEffect(Effect([$"kind=\"{kind}\"", .. own, foreign + "=null"])), $"{path}: not a setting of this kind of effect");
            }
        }

        foreach (string wrong in names.Where(name => name != "name"))
        {
            IEnumerable<string> others = own.Where(setting => !setting.StartsWith(wrong + "=", StringComparison.Ordinal));
            foreach ((string value, string problem) in (ReadOnlySpan<(string, string)>)
                [("\"1\"", "expected a number"), ("null", "expected a number"), ("1e39", "the number is too large"), ("-1e400", "the number is too large")])
            {
                AssertRefused(InEffect(Effect([$"kind=\"{kind}\"", .. others, $"{wrong}={value}"])), $"{EffectPath}.{wrong}: {problem}");
            }
        }
    }

    // What the mapping refuses, after the serializer has read the whole file: without a position.
    [Theory]
    [InlineData("null", "null, expected an object")]
    [InlineData("""{"version": 1, "buses": [{"name": "a"}, null]}""", "buses[1]: unexpected null")]
    [InlineData("""{"version": 1, "buses": [{"name": "a"}, {}]}""", "buses[1].name: missing")]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{"kind": "none"}, null]}]}""", "buses[0].effects[1]: unexpected null")]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{}]}]}""", "buses[0].effects[0].kind: missing, " + Kinds)]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{"kind": "echo"}]}]}""", "buses[0].effects[0].kind: 'echo', " + Kinds)]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{"kind": "LowPass"}]}]}""", "buses[0].effects[0].kind: 'LowPass', " + Kinds)]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{"kind": ""}]}]}""", "buses[0].effects[0].kind: '', " + Kinds)]
    [InlineData("""{"version": 1, "buses": [{"name": "a"}, {"name": "b", "volume": 1e39}]}""", "buses[1].volume: the number is too large")]
    [InlineData("""{"version": 1, "buses": [{"name": "a"}, {"name": "b", "pan": -1e400}]}""", "buses[1].pan: the number is too large")]
    // The first of two, in the order of the file.
    [InlineData("""{"version": 1, "buses": [{"name": "a", "effects": [{"kind": "x"}, {"kind": "y"}]}, {}]}""", "buses[0].effects[0].kind: 'x', " + Kinds)]
    // Before a rule of the setup that an earlier bus breaks.
    [InlineData("""{"version": 1, "buses": [{"name": "A"}, null]}""", "buses[1]: unexpected null")]
    public void BadContent_NamesThePath(string json, string error) => AssertRefused(json, error);

    // What the serializer refuses, with a position just past the last text of the JSON that is read: an unknown name with
    // its colon, or a value. Each object has a valid neighbour before it.
    [Theory]
    [InlineData("""{"version": 1, "colour": 1}""", "\"colour\":", "colour")]
    [InlineData("""{"version": 1, "Buses": []}""", "\"Buses\":", "Buses")]
    [InlineData("""{"version": 1, "buses": [{"name": "a"}, {"gain": 1}]}""", "\"gain\":", "buses[1].gain")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{}, {"mix": 1}]}]}""", "\"mix\":", "buses[0].effects[1].mix")]
    [InlineData("""{"version": 2, "version": 2}""", "2", "version")]
    [InlineData("""{"version": 1, "buses": [], "buses": []}""", "\"buses\": []", "buses")]
    [InlineData("""{"version": 1, "buses": [{"name": "a", "n\u0061me": "b"}]}""", "\"b\"", "buses[0].name")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"q": 1, "q": 2}]}]}""", "2", "buses[0].effects[0].q")]
    [InlineData("""{"version": 1, "buses": null}""", "null", "buses")]
    [InlineData("""{"version": 1, "buses": {}}""", "{", "buses")]
    [InlineData("""{"version": 1, "buses": [{"name": null}]}""", "null", "buses[0].name")]
    [InlineData("""{"version": 1, "buses": [{"name": 5}]}""", "5", "buses[0].name")]
    [InlineData("""{"version": 1, "buses": [{"parent": null}]}""", "null", "buses[0].parent")]
    [InlineData("""{"version": 1, "buses": [{"volume": "1"}]}""", "\"1\"", "buses[0].volume")]
    [InlineData("""{"version": 1, "buses": [{"pan": "0"}]}""", "\"0\"", "buses[0].pan")]
    [InlineData("""{"version": 1, "buses": [{"mute": 1}]}""", "1", "buses[0].mute")]
    [InlineData("""{"version": 1, "buses": [{"solo": "true"}]}""", "\"true\"", "buses[0].solo")]
    [InlineData("""{"version": 1, "buses": [{"effects": null}]}""", "null", "buses[0].effects")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"kind": null}]}]}""", "null", "buses[0].effects[0].kind")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"kind": 1}]}]}""", "1", "buses[0].effects[0].kind")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"name": null}]}]}""", "null", "buses[0].effects[0].name")]
    // Before what the mapping refuses, wherever it is.
    [InlineData("""{"version": 1, "buses": [{}, null, {"gain": 1}]}""", "\"gain\":", "buses[2].gain")]
    [InlineData("[]", "[", "")]
    [InlineData("5", "5", "")]
    public void BadShape_NamesThePathAndPosition(string json, string last, string path)
    {
        int column = json.LastIndexOf(last, StringComparison.Ordinal) + last.Length + 1;

        AssertRefused(json, $"{(path.Length == 0 ? "" : path + ": ")}{Shape} (line 1, column {column})");
    }

    // Just past the middle of two floats: rounded to a double first, it would be the middle, and give the lower one.
    [Fact]
    public void Numbers_AreTheNearestFloat()
    {
        const string Number = "0.50000002980232238769531250000001";

        AudioBusSetup bus = AssertRead(InBus($$"""
            "name": "wind", "volume": {{Number}}, "pan": -{{Number}}, "effects": [{"kind": "lowPass", "cutoffHz": 900, "q": {{Number}}}]
            """)).Buses[1];

        Assert.Equal((0.50000006f, -0.50000006f), (bus.Volume, bus.Pan));
        Assert.Equal(0.50000006f, bus.Effects[0].Filter.Q);
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData("2", "version 2 is newer than 1, the newest this engine reads")]
    [InlineData("2147483647", "version 2147483647 is newer than 1, the newest this engine reads")]
    [InlineData("0", "version: expected 1")]
    [InlineData("-1", "version: expected 1")]
    [InlineData("1.5", "version: expected 1")]
    [InlineData("1.0", "version: expected 1")]
    [InlineData("2147483648", "version: expected 1")]
    [InlineData("\"1\"", "version: expected 1")]
    [InlineData("null", "version: expected 1")]
    [InlineData("{}", "version: expected 1")]
    [InlineData("missing", "version: missing, expected 1")]
    public void Versions(string version, string? error)
    {
        // Every version but 1 comes with a property this version doesn't know and one of a wrong type, which aren't reached.
        string others = error is null ? "\"buses\": []" : "\"sends\": [], \"buses\": 5";
        string json = version == "missing" ? $"{{{others}}}" : $"{{{others}, \"version\": {version}}}";

        if (error is null)
        {
            Assert.Empty(AssertRead(json).Buses);
        }
        else
        {
            AssertRefused(json, error, error.StartsWith("version ", StringComparison.Ordinal) ? ErrorKind.Unsupported : ErrorKind.InvalidData);
        }
    }

    // The rules themselves have their tests in AudioMixerSetupTests.
    [Theory]
    [InlineData("""{"name": "wind", "volume": 5}""", "bus 1 'wind': Volume is 5, expected 0 to 4")]
    [InlineData("""{"name": "wind", "parent": "rain"}, {"name": "rain", "parent": "wind"}""", "bus 1 'wind': its parents form a cycle: wind -> rain -> wind")]
    [InlineData("""{"name": "wind", "parent": "rain"}""", "bus 1 'wind': its parent 'rain' isn't a bus of the setup")]
    [InlineData("""{"name": "sfx"}""", "bus 1 'sfx': the name is already used by bus 0")]
    [InlineData("""{"name": "wind", "effects": [{"kind": "limiter", "ceilingDb": 1, "releaseMs": 100}]}""", "bus 1 'wind': effect 0 (Limiter): CeilingDb isn't valid")]
    public void BusRules_AreChecked(string buses, string problem)
    {
        Assert.True(Read(InBuses(buses)).TryGetError(out EngineError error), "the setup was read");
        Assert.Equal(ErrorKind.InvalidData, error.Kind);
        Assert.Equal("mixer setup: " + problem, error.Message);
    }

    // Text from the file is cut and escaped wherever a message shows it: an unknown property's name, a kind and a name.
    [Theory]
    [InlineData("a\\nb", "a\\u000Ab")]
    [InlineData("\\u001b[31m\\u007f", "\\u001B[31m\\u007F")]
    [InlineData("caf\u00E9 \U0001F600", "caf\\u00E9 \\uD83D\\uDE00")]
    public void Messages_AreClean(string text, string shown)
    {
        // Longer than a message shows. A property's name counts with the path before it.
        string rest = new('x', 300);
        string property = InBus($"\"name\": \"a\", \"{text}\": 1");
        string longProperty = InBus($"\"name\": \"a\", \"{rest}{text}\": 1");

        AssertStarts(property, $"mixer setup JSON: {BusPath}['{shown}']: {Shape} (line 1, column ");
        AssertStarts(longProperty, $"mixer setup JSON: {BusPath}['{new string('x', 256 - BusPath.Length - 2)}...: {Shape} (line 1, column ");
        AssertStarts(InEffect(Effect([$"kind=\"{text}\""])), $"mixer setup JSON: {EffectPath}.kind: '{shown}', {Kinds}");
        AssertStarts(InEffect(Effect([$"kind=\"{text}{rest}\""])), $"mixer setup JSON: {EffectPath}.kind: '{shown}xxx");
        AssertStarts(InEffect(Effect([$"kind=\"{rest}{text}\""])), $"mixer setup JSON: {EffectPath}.kind: '{rest[..256]}...', {Kinds}");
        AssertStarts(InBus($"\"name\": \"{text}\""), $"mixer setup: bus 1 '{shown}': the name must be ");
        AssertStarts(InBus($"\"name\": \"{rest}{text}\""), $"mixer setup: bus 1 '{rest[..64]}...': the name must be ");
        AssertStarts(InBus($"\"name\": \"a\", \"parent\": \"{text}\""), $"mixer setup: bus 1 'a': its parent '{shown}' isn't ");

        static void AssertStarts(string json, string message)
        {
            Assert.True(Read(json).TryGetError(out EngineError error), $"The setup was read, expected: {message}");
            Assert.StartsWith(message, error.Message, StringComparison.Ordinal);
            AssertClean(error.Message);
        }
    }

    // A valid setup with the given buses, or properties of a bus, after a first one.
    private static string InBuses(string buses) => $$"""{"version": 1, "buses": [{"name": "sfx"}, {{buses}}]}""";

    private static string InBus(string properties) => InBuses($"{{{properties}}}");

    // A valid setup with the given effect after an empty slot.
    private static string InEffect(string effect) => InBus($$"""
        "name": "wind", "effects": [{"kind": "none"}, {{effect}}]
        """);

    // An effect from properties like kind="lowPass" and q=1.
    private static string Effect(IEnumerable<string> properties) =>
        $"{{{string.Join(", ", properties.Select(property => $"\"{property.Replace("=", "\": ", StringComparison.Ordinal)}"))}}}";

    private static string Example()
    {
        using Stream stream = typeof(AudioMixerSetupJsonTests).Assembly.GetManifestResourceStream("Fixtures/example.audiomixer.json")!;
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static Result<AudioMixerSetup> Read(string json) => AudioMixerSetup.FromJson(Encoding.UTF8.GetBytes(json));

    private static AudioMixerSetup AssertRead(string json)
    {
        Result<AudioMixerSetup> result = Read(json);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void AssertRefused(string json, string error, ErrorKind kind = ErrorKind.InvalidData)
    {
        Assert.True(Read(json).TryGetError(out EngineError actual), $"The setup was read, expected: {error}");
        Assert.Equal("mixer setup JSON: " + error, actual.Message);
        Assert.Equal(kind, actual.Kind);
    }

    // No type's name, no line break or other control character, and no more of the file than the longest text shown.
    private static void AssertClean(string message)
    {
        Assert.DoesNotMatch("System|BrutalEngine|Document|Json[A-Z]", message);
        Assert.DoesNotContain(message, char.IsControl);
        Assert.DoesNotContain(new string('x', 257), message, StringComparison.Ordinal);
        Assert.True(message.Length < 2_000, message);
    }

    // Record equality with the effects taken out, and then the effects.
    private static void AssertSame(IReadOnlyList<AudioBusSetup> expected, IReadOnlyList<AudioBusSetup> actual)
    {
        Assert.Equal(expected.Select(WithoutEffects), actual.Select(WithoutEffects));
        Assert.All(expected.Zip(actual), pair => Assert.Equal(pair.First.Effects, pair.Second.Effects));

        static AudioBusSetup WithoutEffects(AudioBusSetup bus) => bus with { Effects = Array.Empty<AudioEffectSettings>() };
    }
}
