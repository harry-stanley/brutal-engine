using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Core;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests;

// AudioMixerSetup.FromJson and ToJson: the format of their documentation. Expected messages, lines, columns and texts are
// written by hand from it. Columns count bytes from 1.
public sealed class AudioMixerSetupJsonTests
{
    private const int MaxBytes = 1024 * 1024;

    private const string Malformed = "malformed JSON, or nested deeper than 32 levels";

    private const string Shape = "an unknown or repeated property, or a value of the wrong type";

    private const string Kinds = "expected none, lowPass, highPass, reverb, compressor, limiter or custom";

    // Where InBus and InEffect put what they are given.
    private const string BusPath = "buses[1]";
    private const string EffectPath = BusPath + ".effects[1]";

    private static readonly AudioBusSetup _wind = new() { Name = "wind" };

    // Every setting of every kind of effect, a custom effect's name included.
    private static readonly string[] _settings =
    [
        "name", "cutoffHz", "q", "roomSize", "damping", "wet", "dry", "width", "thresholdDb", "ratio", "attackMs",
        "releaseMs", "makeupDb", "ceilingDb",
    ];

    [Fact]
    public void Example_ReadsAndWritesByteForByte()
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

        // As text first, for a readable difference.
        byte[] written = setup.ToJson();
        Assert.Equal(Example(), Encoding.UTF8.GetString(written));
        Assert.Equal(ExampleBytes(), written);
        Assert.Equal((byte)'}', written[^1]);
        Assert.DoesNotContain((byte)'\r', written);
    }

    // Like the lists of AudioMixerSetup.Default: a cast doesn't make them writable.
    [Fact]
    public void ReadSetup_HasReadOnlyLists()
    {
        AudioBusSetup master = AssertRead(Example()).Buses[0];
        var buses = (IList<AudioBusSetup>)AssertRead(Example()).Buses;
        var effects = (IList<AudioEffectSettings>)master.Effects;

        _ = Assert.Throws<NotSupportedException>(() => buses[0] = _wind);
        _ = Assert.Throws<NotSupportedException>(() => effects[0] = default);
        Assert.Equal("master", buses[0].Name);
        Assert.Equal(AudioEffectKind.Limiter, effects[0].Kind);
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

        // Written in the order of the settings.
        var written = JsonElement.Parse(new AudioMixerSetup { Buses = [_wind with { Effects = [expected] }] }.ToJson());
        Assert.Equal($"kind=\"{kind}\" {settings}".TrimEnd(), Text(written.GetProperty("buses")[0].GetProperty("effects")[0]));

        // Read in any order, the kind last included.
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

    // -0 equals 0, so equal effects must give the same text.
    [Fact]
    public void NegativeZero_IsWrittenAsZero()
    {
        AudioBusSetup bus = _wind with
        {
            Volume = -0f,
            Pan = -0f,
            Effects =
            [
                AudioEffectSettings.Reverb(new(-0f, -0f, -0f, -0f, -0f)),
                AudioEffectSettings.Compressor(new(ThresholdDb: -0f, Ratio: 1f, AttackMs: 100f, ReleaseMs: 10f, MakeupDb: -0f)),
                AudioEffectSettings.Limiter(new(CeilingDb: -0f, ReleaseMs: 10f)),
            ],
        };

        JsonElement written = JsonElement.Parse(new AudioMixerSetup { Buses = [bus] }.ToJson()).GetProperty("buses")[0];

        Assert.Equal("0", written.GetProperty("volume").GetRawText());
        Assert.False(written.TryGetProperty("pan", out _));
        Assert.Equal(
            [
                "kind=\"reverb\" roomSize=0 damping=0 wet=0 dry=0 width=0",
                "kind=\"compressor\" thresholdDb=0 ratio=1 attackMs=100 releaseMs=10 makeupDb=0",
                "kind=\"limiter\" ceilingDb=0 releaseMs=10",
            ],
            written.GetProperty("effects").EnumerateArray().Select(Text));
    }

    // A bus with every property set but the one given, which has its default.
    [Theory]
    [InlineData("none", """name="wind" parent="sfx" volume=0.1 pan=-0.25 mute=true solo=true effects=1""")]
    [InlineData("parent", """name="wind" volume=0.1 pan=-0.25 mute=true solo=true effects=1""")]
    [InlineData("volume", """name="wind" parent="sfx" pan=-0.25 mute=true solo=true effects=1""")]
    [InlineData("pan", """name="wind" parent="sfx" volume=0.1 mute=true solo=true effects=1""")]
    [InlineData("mute", """name="wind" parent="sfx" volume=0.1 pan=-0.25 solo=true effects=1""")]
    [InlineData("solo", """name="wind" parent="sfx" volume=0.1 pan=-0.25 mute=true effects=1""")]
    [InlineData("effects", """name="wind" parent="sfx" volume=0.1 pan=-0.25 mute=true solo=true""")]
    public void Defaults_AreLeftOut(string property, string expected)
    {
        AudioBusSetup bus = new()
        {
            Name = "wind",
            Parent = property == "parent" ? null : "sfx",
            Volume = property == "volume" ? 1f : 0.1f,
            Pan = property == "pan" ? 0f : -0.25f,
            Mute = property != "mute",
            Solo = property != "solo",
            Effects = property == "effects" ? [] : new AudioEffectSettings[1],
        };

        JsonElement written = JsonElement.Parse(new AudioMixerSetup { Buses = [bus] }.ToJson()).GetProperty("buses")[0];

        string text = string.Join(' ', written.EnumerateObject().Select(p =>
            $"{p.Name}={(p.Name == "effects" ? p.Value.GetArrayLength() : p.Value.GetRawText())}"));
        Assert.Equal(expected, text);
        Assert.Equal("{\n  \"version\": 1\n}", Encoding.UTF8.GetString(new AudioMixerSetup().ToJson()));
    }

    [Fact]
    public void ValuesBesideADefault_AreWritten()
    {
        AudioBusSetup[] buses =
        [
            new() { Name = "above", Volume = MathF.BitIncrement(1f), Pan = float.Epsilon },
            new() { Name = "below", Volume = MathF.BitDecrement(1f), Pan = -float.Epsilon },
        ];

        AssertSame(buses, AssertRead(Encoding.UTF8.GetString(new AudioMixerSetup { Buses = buses }.ToJson())).Buses);
    }

    // It means the same as no parent, but isn't the property's default.
    [Fact]
    public void ParentMaster_IsWritten()
    {
        byte[] written = new AudioMixerSetup { Buses = [_wind with { Parent = "master" }] }.ToJson();

        Assert.Equal("name=\"wind\" parent=\"master\"", Text(JsonElement.Parse(written).GetProperty("buses")[0]));
        Assert.Equal("master", AssertRead(Encoding.UTF8.GetString(written)).Buses[0].Parent);
    }

    [Theory]
    [InlineData("volume NaN", "bus 1 'wind': Volume is NaN, expected 0 to 4")]
    [InlineData("used name", "bus 1 'sfx': the name is already used by bus 0")]
    [InlineData("null name", "bus 1 (no name): the name must be 1 to 64 characters from a-z, 0-9, '.', '_' and '-'")]
    [InlineData("custom effect's name", "bus 1 'wind': effect 0 (Custom): CustomName isn't valid")]
    [InlineData("unknown parent", "bus 1 'wind': its parent 'rain' isn't a bus of the setup")]
    [InlineData("null bus", "bus 1 is null")]
    [InlineData("null list", "Buses is null")]
    public void ToJson_InvalidSetup_Throws(string rule, string problem)
    {
        AudioBusSetup bus = rule switch
        {
            "volume NaN" => _wind with { Volume = float.NaN },
            "used name" => _wind with { Name = "sfx" },
            "null name" => _wind with { Name = null! },
            "custom effect's name" => _wind with { Effects = [AudioEffectSettings.Custom(new string('a', 65))] },
            "unknown parent" => _wind with { Parent = "rain" },
            _ => null!,
        };
        AudioMixerSetup setup = new() { Buses = rule == "null list" ? null! : [new() { Name = "sfx" }, bus] };

        Assert.Equal("mixer setup: " + problem, Assert.Throws<InvalidOperationException>(setup.ToJson).Message);
    }

    [Fact]
    public void ToJson_WritesTheBusesItChecked()
    {
        ChangingList<AudioEffectSettings> effects = new([default], [AudioEffectSettings.Custom("Bad")]);
        ChangingList<AudioBusSetup> buses = new([_wind with { Effects = effects }], [_wind, _wind, _wind]);

        byte[] written = new AudioMixerSetup { Buses = buses }.ToJson();

        Assert.Equal(new AudioMixerSetup { Buses = [_wind with { Effects = [default] }] }.ToJson(), written);
    }

    [Fact]
    public void ToJson_NewArrayEachCall()
    {
        AudioMixerSetup setup = AudioMixerSetup.Default;
        byte[] first = setup.ToJson();
        byte[] copy = [.. first];

        Array.Clear(first);

        Assert.Equal(copy, setup.ToJson());
    }

    // The largest JSON the rules allow, far below the 1 MiB FromJson takes: every bus a setup may list, the longest names,
    // and 4 effects each of the kind with the longest text. Every number needs 9 digits, the most a float does, in the
    // longest form of its range. The size was worked out with another JSON writer in the same layout.
    [Fact]
    public void LargestSetup_IsReadBack()
    {
        var effect = AudioEffectSettings.Compressor(
            new(ThresholdDb: -1.42117315E-05f, Ratio: 12.0879135f, AttackMs: 0.118496455f, ReleaseMs: 126.870895f, MakeupDb: 1.42117315E-05f));
        string[] names =
        [
            .. Enumerable.Range(0, MixerSetups.MaxUserBuses).Select(i => $"{i}".PadLeft(64, 'a')), "master", "music", "sfx", "ui", "voice",
        ];

        // Every parent is a longest name, but for the first bus's, which leads to master, and master's.
        AudioBusSetup[] buses =
        [
            .. names.Select(name => new AudioBusSetup
            {
                Name = name,
                Parent = name == "master" ? null : name == names[0] ? "master" : names[0],
                Volume = 1.42117315E-05f,
                Pan = -1.42117315E-05f,
                Mute = true,
                Solo = true,
                Effects = [effect, effect, effect, effect],
            }),
        ];

        byte[] written = new AudioMixerSetup { Buses = buses }.ToJson();

        AssertSame(buses, AssertRead(Encoding.UTF8.GetString(written)).Buses);
        Assert.Equal(64, buses.Length);
        Assert.Equal(78_890, written.Length);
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

    [Theory]
    [InlineData("empty", "", 1, 1)]
    [InlineData("white space", "", 2, 2)]
    [InlineData("byte order mark", "", 1, 1)]
    [InlineData("trailing comma", "", 1, 15)]
    [InlineData("comment", "", 1, 15)]
    [InlineData("two roots", "", 1, 16)]
    // Before the version is judged: a newer setup that isn't JSON further on.
    [InlineData("newer version", "buses: ", 1, 26)]
    [InlineData("33 levels", "a: ", 1, 52)]
    public void BrokenInput_NeverThrows(string input, string path, int line, int column)
    {
        string json = input switch
        {
            "empty" => "",
            "white space" => "  \n ",
            "byte order mark" => "\uFEFF{\"version\": 1}",
            "trailing comma" => "{\"version\": 1,}",
            "comment" => "{\"version\": 1 // one",
            "two roots" => "{\"version\": 1} x",
            "newer version" => "{\"version\": 2, \"buses\": [}",
            _ => Nested(32),
        };

        AssertRefused(json, $"{path}{Malformed} (line {line}, column {column})");
    }

    [Fact]
    public void Limits_AreInclusive()
    {
        string example = Example();
        AssertSame(AssertRead(example).Buses, AssertRead(example + new string(' ', MaxBytes - example.Length)).Buses);

        // Not JSON at all past the limit, so this message says that nothing was parsed.
        AssertRefused(new string('x', MaxBytes), $"{Malformed} (line 1, column 1)");
        AssertRefused(new string('x', MaxBytes + 1), "1048577 bytes, expected at most 1048576");

        // The root object and 31 arrays. A newer setup, so that the property itself isn't unknown.
        AssertRefused(Nested(31), "version 2 is newer than 1, the newest this engine reads", ErrorKind.Unsupported);
    }

    [Fact]
    public void Example_CutOffAnywhere_GivesAPosition()
    {
        byte[] example = Encoding.UTF8.GetBytes(Example());
        for (int length = 0; length < example.Length; length++)
        {
            Assert.True(AudioMixerSetup.FromJson(example.AsSpan(0, length)).TryGetError(out EngineError error), $"read {length} bytes");
            Assert.Equal(ErrorKind.InvalidData, error.Kind);
            Assert.Matches(@"\Amixer setup JSON: ([a-zA-Z0-9.\[\]]+: )?" + Malformed + @" \(line \d+, column \d+\)\z", error.Message);
        }
    }

    // ÿ stands for the byte 0xFF, which UTF-8 never holds; the reader's own strings throw on it and on a lone surrogate.
    [Theory]
    [InlineData("""{"version": 1, "*": 1}""", "")]
    [InlineData("""{"version": 1, "buses": [{"*": 1}]}""", "buses[0]")]
    [InlineData("""{"version": 1, "buses": [{"name": "*"}]}""", "buses[0].name")]
    [InlineData("""{"version": 1, "buses": [{"parent": "*"}]}""", "buses[0].parent")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"kind": "*"}]}]}""", "buses[0].effects[0].kind")]
    [InlineData("""{"version": 1, "buses": [{"effects": [{"name": "*"}]}]}""", "buses[0].effects[0].name")]
    public void InvalidText_IsRefused(string json, string path)
    {
        foreach (string text in (string[])["\u00FF", "\\ud800"])
        {
            Assert.True(
                AudioMixerSetup.FromJson(Encoding.Latin1.GetBytes(json.Replace("*", text, StringComparison.Ordinal))).TryGetError(out EngineError error));
            Assert.Equal(ErrorKind.InvalidData, error.Kind);
            Assert.StartsWith($"mixer setup JSON: {path}", error.Message, StringComparison.Ordinal);
            Assert.Matches(@" \(line 1, column \d+\)\z", error.Message);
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

    [Fact]
    public void RandomMutations_NeverThrow()
    {
        const int Runs = 10_000;
        const ulong Seed = 849;
        byte[] valid = Encoding.UTF8.GetBytes(Example());
        byte[][] inserts = [.. ((string[])
        [
            "\\ud800", "\\u000a", "\"", "null", "{", "}", "[", "]", ",", ":", "\"kind\": ", "\"q\": 1, ", "e999", "-", "9", "true",
        ]).Select(Encoding.UTF8.GetBytes)];
        Gen<(int Edit, int At, int Length, byte Value)[]> edits =
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, valid.Length - 1], Gen.Int[1, 12], Gen.Byte).Array[1, 3];
        Dictionary<string, int> outcomes = new() { ["read"] = 0, [Malformed] = 0, [Shape] = 0, ["mapping"] = 0, ["rule"] = 0 };

        // One PCG stream of a fixed seed for each run, so every run of the test sees the same inputs.
        for (uint stream = 0; stream < Runs; stream++)
        {
            List<byte> json = [.. valid];
            foreach ((int edit, int at, int length, byte value) in edits.Generate(new PCG(stream, Seed), null, out _))
            {
                int index = Math.Min(at, json.Count - 1);
                switch (edit)
                {
                    case 0:
                        json[index] = value;
                        break;
                    case 1:
                        json.InsertRange(index, inserts[value % inserts.Length]);
                        break;
                    default:
                        json.RemoveRange(index, Math.Min(length, json.Count - index));
                        break;
                }
            }

            string message = AudioMixerSetup.FromJson(json.ToArray()).TryGetError(out EngineError error) ? error.Message : "";
            outcomes[message.Length == 0 ? "read"
                : message.Contains(Malformed, StringComparison.Ordinal) ? Malformed
                : message.Contains(Shape, StringComparison.Ordinal) ? Shape
                : message.StartsWith("mixer setup JSON: ", StringComparison.Ordinal) ? "mapping" : "rule"]++;
            AssertClean(message);
        }

        Assert.All(outcomes, outcome => Assert.True(outcome.Value >= 10, $"{outcome.Key}: {outcome.Value} runs"));
    }

    [Fact]
    public void RandomSetups_RoundTrip() =>
        MixerSetups.Valid.Sample(
            setup =>
            {
                byte[] written = setup.ToJson();

                AudioMixerSetup read = AssertRead(Encoding.UTF8.GetString(written));

                AssertSame(setup.Buses, read.Buses);
                Assert.Equal(written, read.ToJson());
            },
            iter: 2_000);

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

    // A newer setup with arrays in arrays.
    private static string Nested(int arrays) => $$"""{"version": 2, "a": {{new string('[', arrays)}}{{new string(']', arrays)}}}""";

    // An object's properties in order, each value as the JSON has it: name=value name=value.
    private static string Text(JsonElement json) =>
        string.Join(' ', json.EnumerateObject().Select(property => $"{property.Name}={property.Value.GetRawText()}"));

    private static string Example() => Encoding.UTF8.GetString(ExampleBytes());

    private static byte[] ExampleBytes()
    {
        using Stream stream = typeof(AudioMixerSetupJsonTests).Assembly.GetManifestResourceStream("Fixtures/example.audiomixer.json")!;
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        return bytes.ToArray();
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
