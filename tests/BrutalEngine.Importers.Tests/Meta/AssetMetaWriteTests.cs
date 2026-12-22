using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using CsCheck;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>
/// Writing sidecars: <see cref="AssetMeta.ToJson"/>'s canonical form (docs/design/asset-pipeline.md section 1),
/// <see cref="AssetMeta.WithAssets"/> and <see cref="AssetMeta.WithSettings"/>. Expected bytes are written by hand.
/// </summary>
public sealed class AssetMetaWriteTests
{
    private const string CantWrite = "The sidecar can't be written: ";

    private const string CantWriteSettings = "The settings can't be written: ";

    private const string TooDeep = "the sidecar nests deeper than 32 objects or arrays";

    private const string NameRule =
        " must be an asset name: a lower-case ASCII letter or digit, then at most 63 lower-case ASCII letters, digits, '.', '_' or '-'";

    private const string IdRule =
        " must be an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero";

    private const string ImporterRule =
        "importer must be an importer id: a lower-case ASCII letter, then at most 31 lower-case ASCII letters, digits or '-'";

    private static readonly VfsPath _path = VfsPath.Parse("res://hero.png.meta");

    [Fact]
    public void AssetCompression_Values()
    {
        Assert.Equal(
            [("Auto", 0), ("None", 1), ("Deflate", 2), ("Brotli", 3)],
            Enum.GetValues<AssetCompression>().Select(value => (value.ToString(), (int)value)));
    }

    [Fact]
    public void NoteExample_RoundTripsBytes()
    {
        byte[] file = Encoding.UTF8.GetBytes(AssetMetaReadTests.NoteExample);

        Assert.Equal(AssetMetaReadTests.NoteExample, Text(Read(file)));
        Assert.Equal(file, Read(file).ToJson());

        // Records of settings and assets compare by reference, so the bytes are how two sidecars are compared.
        Assert.NotEqual(Read(file), Read(file));
    }

    [Fact]
    public void HandFormatted_RewrittenCanonical()
    {
        // Tabs, properties in another order, an escaped name, upper-case ids, compression at its default and no line
        // end at the end. The line ends become CRLF here, because the repository stores this file with LF.
        string handFormatted = """
            {	"assets": [
            		{"kind": "ATLS", "id": "0F8FAD5B-D9CB-469F-A165-70867728950E", "name": ""},
            		{ "n\u0061me" : "page-0",
            		  "id" : "7C9E6679-7425-40DE-944B-E07FC1F90AE7", "kind" : "TXTR" }
            	],
            	"compression": "auto", "settings": { "ignoreLayers":["guides" ,
            	"b\u00fchne"], "scale" : 1.50 , "tags":{ } },
                "settingsVersion": 3,

            	"importer":"aseprite", "version":1}
            """.ReplaceLineEndings("\r\n");
        const string Canonical = """
            {
              "version": 1,
              "importer": "aseprite",
              "settingsVersion": 3,
              "settings": {
                "ignoreLayers": [
                  "guides",
                  "bühne"
                ],
                "scale": 1.50,
                "tags": {}
              },
              "assets": [
                {
                  "name": "",
                  "id": "0f8fad5b-d9cb-469f-a165-70867728950e",
                  "kind": "ATLS"
                },
                {
                  "name": "page-0",
                  "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
                  "kind": "TXTR"
                }
              ]
            }

            """;

        Assert.Contains("\r\n", handFormatted, StringComparison.Ordinal);
        Assert.Equal(Canonical, Text(Read(Encoding.UTF8.GetBytes(handFormatted))));
    }

    [Theory]
    [InlineData(AssetCompression.Auto, "")]
    [InlineData(AssetCompression.None, "\n  \"compression\": \"none\",")]
    [InlineData(AssetCompression.Deflate, "\n  \"compression\": \"deflate\",")]
    [InlineData(AssetCompression.Brotli, "\n  \"compression\": \"brotli\",")]
    public void Compression_WrittenUnlessAuto(AssetCompression compression, string line)
    {
        AssetMeta meta = Meta() with { Compression = compression };

        Assert.Equal(Canonical("{}", line), Text(meta));
        Assert.Equal(compression, Read(meta.ToJson()).Compression);
    }

    [Fact]
    public void ToJson_NewArrayEachCall()
    {
        AssetMeta meta = Meta();
        byte[] first = meta.ToJson();
        byte[] second = meta.ToJson();

        Assert.NotSame(first, second);
        Assert.Equal(first, second);
        first.AsSpan().Clear();
        Assert.Equal(second, meta.ToJson());
    }

    /// <summary>Settings as an instance holds them, and as the canonical file writes them, one level down.</summary>
    public static TheoryData<string, string> RewrittenSettings => new()
    {
        { "\r\n { \t} \n", "{}" },
        { """{"a":[ ],"b":{ },"c":[[],{}]}""", "{\n    \"a\": [],\n    \"b\": {},\n    \"c\": [\n      [],\n      {}\n    ]\n  }" },

        // The order stays, and so do a number's digits.
        { """{"z":true,"a":false,"Z":null}""", "{\n    \"z\": true,\n    \"a\": false,\n    \"Z\": null\n  }" },
        {
            """{"n":[1.0,1e2,-0,1234567890123456789012345678901234567890,true],"m":1E+2}""",
            "{\n    \"n\": [\n      1.0,\n      1e2,\n      -0,\n      1234567890123456789012345678901234567890,\n      true\n    ],\n    \"m\": 1E+2\n  }"
        },

        // Text is written as it is where the encoder allows, and a character above U+FFFF as two escapes.
        { """{"\u00e9":"日本 \u00e9"}""", "{\n    \"é\": \"日本 é\"\n  }" },
        { """{"😀":"\ud83d\ude00"}""", """{§    "\uD83D\uDE00": "\uD83D\uDE00"§  }""".Replace('§', '\n') },
        { """{"\u003ch\u003e":"<b>&'+\u0026\u0027\u002b\/"}""", "{\n    \"<h>\": \"<b>&'+&'+/\"\n  }" },
        { """{"e":"\u0022\"\\\u000a\n\u0009\u001b"}""", """{§    "e": "\"\"\\\n\n\t\u001B"§  }""".Replace('§', '\n') },
    };

    [Theory]
    [MemberData(nameof(RewrittenSettings))]
    public void ToJson_Settings_RewrittenTokenByToken(string settings, string expected)
    {
        byte[] json = Meta(settings).ToJson();

        Assert.Equal(Canonical(expected), Encoding.UTF8.GetString(json));
        Assert.Equal(json, Read(json).ToJson());
    }

    /// <summary>What an object initialiser can hold and a sidecar can't, and the reason <c>ToJson</c> gives.</summary>
    public static TheoryData<Func<AssetMeta, AssetMeta>, string> InvalidValues => new()
    {
        { meta => meta with { Importer = "Png" }, CantWrite + ImporterRule },
        { meta => meta with { Importer = null! }, CantWrite + ImporterRule + ", found null" },
        { meta => meta with { Importer = "png\ud800" }, CantWrite + ImporterRule },
        { meta => meta with { Importer = new string('a', 1024) }, CantWrite + ImporterRule },
        { meta => meta with { Importer = new string('a', 1025) }, CantWrite + "importer holds a string of 1025 characters, more than the limit of 1024 bytes" },
        { meta => meta with { SettingsVersion = 0 }, CantWrite + "settingsVersion must be a whole number from 1 to 2147483647" },
        { meta => meta with { Compression = (AssetCompression)4 }, CantWrite + "compression must be \"auto\", \"none\", \"deflate\" or \"brotli\"" },
        { meta => meta with { Compression = (AssetCompression)(-1) }, CantWrite + "compression must be \"auto\", \"none\", \"deflate\" or \"brotli\"" },
        { meta => meta with { Settings = default }, CantWriteSettings + "malformed JSON (line 1, column 1)" },
        { _ => Meta("""{"a": 1"""), CantWriteSettings + "malformed JSON (line 1, column 8)" },
        { _ => Meta("{} {}"), CantWriteSettings + "malformed JSON (line 1, column 4)" },
        { _ => Meta("""{"a": "\ud800"}"""), CantWriteSettings + "settings holds a string that isn't valid Unicode text (line 1, column 7)" },
        { meta => meta with { Settings = Encoding.Latin1.GetBytes("""{"a": "ÿ"}""") }, CantWriteSettings + "settings holds a string that isn't valid Unicode text (line 1, column 7)" },
        { _ => Meta("""{"\ud800": 1}"""), CantWriteSettings + "a property name isn't valid Unicode text (line 1, column 2)" },
        { _ => Meta($$"""{"a": "{{new string('s', 1025)}}"}"""), CantWriteSettings + "a holds a string of 1025 bytes, more than the limit of 1024 bytes (line 1, column 7)" },
        { _ => Meta($$"""{"{{new string('n', 1025)}}": 1}"""), CantWriteSettings + "a property name is 1025 bytes, more than the limit of 1024 bytes (line 1, column 2)" },
        { _ => Meta("[1]"), CantWrite + "settings must be an object, found an array" },
        { _ => Meta("""{"a": 1, "a": 2}"""), CantWrite + "a appears more than once" },
        { _ => Meta(Nested(32)), CantWrite + TooDeep },

        // Too deep for the reader that copies them too: the 32nd '{' is after 31 of 6 bytes.
        { _ => Meta(Nested(100)), CantWriteSettings + TooDeep + " (line 1, column 187)" },
        { meta => meta with { Assets = null! }, CantWrite + "assets must have 1 to 1024 entries, found none" },
        { meta => meta with { Assets = [] }, CantWrite + "assets must have 1 to 1024 entries, found none" },
        { meta => meta with { Assets = Entries(1025) }, CantWrite + "assets must have 1 to 1024 entries, found more" },
        { meta => meta with { Assets = [Entry("", 1), Entry(null!, 2)] }, CantWrite + "assets[1].name must be a string, found null" },
        { meta => meta with { Assets = [Entry("", 1), Entry("B\n", 2)] }, CantWrite + "assets[1].name" + NameRule },
        { meta => meta with { Assets = [Entry("", 1), Entry(new string('b', 1025), 2)] }, CantWrite + "name holds a string of 1025 characters, more than the limit of 1024 bytes" },
        { meta => meta with { Assets = [Entry("", 1), Entry("b", 2) with { Id = default }] }, CantWrite + "assets[1].id" + IdRule },
        { meta => meta with { Assets = [Entry("", 1), Entry("b", 2) with { Kind = default }] }, CantWrite + "assets[1].kind must be an asset kind: four ASCII letters or digits" },
    };

    [Theory]
    [MemberData(nameof(InvalidValues))]
    public void ToJson_InvalidInitialiserValue_Throws(Func<AssetMeta, AssetMeta> change, string message)
    {
        AssertCantWrite(change(Meta()), message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ToJson_SettingsTooLongOnceIndented_Throws(int above)
    {
        // Minified, a number of the list takes 2 bytes, so the file is far below 1 MiB; indented, it takes 9. The string
        // brings the canonical form to exactly the limit, or to one byte above it.
        int room = AssetMeta.MaxBytes - Read(Minified(0)).ToJson().Length;
        AssetMeta meta = Read(Minified(room + above));

        Assert.InRange(room, 1, 1000);
        if (above == 0)
        {
            Assert.Equal(1024 * 1024, meta.ToJson().Length);
        }
        else
        {
            AssertCantWrite(meta, CantWrite + "the sidecar is 1048577 bytes, more than the limit of 1048576 bytes");
        }

        static byte[] Minified(int length) => Encoding.UTF8.GetBytes(Canonical(
            $$"""{"n":[{{string.Join(',', Enumerable.Repeat('1', 116_430))}}],"s":"{{new string('s', length)}}"}"""));
    }

    // '@' stands for 85 emoji: 340 bytes in the file as read, and 1,020 once each is written as two escapes.
    [Theory]
    [InlineData("""{"a":"@1234"}""", null)]
    [InlineData("""{"a":["@12345"]}""", "a holds a string of 1025 bytes, more than the limit of 1024 bytes")]
    [InlineData("""{"@1234":1}""", null)]
    [InlineData("""{"@12345":1}""", "a property name is 1025 bytes, more than the limit of 1024 bytes")]
    public void ToJson_TextTooLongOnceEscaped_Throws(string settings, string? message)
    {
        settings = settings.Replace("@", string.Concat(Enumerable.Repeat("😀", 85)), StringComparison.Ordinal);
        AssetMeta meta = Read(Encoding.UTF8.GetBytes(Canonical(settings)));

        if (message is null)
        {
            Assert.Equal(meta.ToJson(), Read(meta.ToJson()).ToJson());
        }
        else
        {
            AssertCantWrite(meta, CantWrite + message);
        }
    }

    [Fact]
    public void ToJson_TextWithinTheLimitOnceWritten_IsAccepted()
    {
        // Only the output counts: 1,026 bytes of escapes are 171 letters.
        AssetMeta meta = Meta($$"""{"a":"{{string.Concat(Enumerable.Repeat(@"\u0061", 171))}}"}""");

        Assert.Equal(Canonical($"{{\n    \"a\": \"{new string('a', 171)}\"\n  }}"), Text(meta));

        AssetMeta longest = Meta($$"""{"{{new string('n', 1024)}}":"{{new string('s', 1024)}}"}""");
        Assert.Equal(longest.ToJson(), Read(longest.ToJson()).ToJson());
    }

    [Fact]
    public void RandomSidecars_RoundTrip()
    {
        RandomSidecar.Sample(
            meta =>
            {
                byte[] json = meta.ToJson();
                AssetMeta read = Read(json);

                Assert.Equal(json, read.ToJson());
                Assert.Equal((meta.Importer, meta.SettingsVersion, meta.Compression), (read.Importer, read.SettingsVersion, read.Compression));
                Assert.Equal(meta.Assets, read.Assets);
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(meta.Settings.Span), JsonNode.Parse(read.Settings.Span)));
            },
            iter: 1000);
    }

    /// <summary>The entry rules, and the exception's text without its parameter's name.</summary>
    public static TheoryData<AssetMetaEntry[], string> EntryRules => new()
    {
        { [], "assets must have 1 to 1024 entries, found 0" },
        { Entries(1025), "assets must have 1 to 1024 entries, found 1025" },
        { [default, .. Entries(1024)], "assets must have 1 to 1024 entries, found 1025" },
        { [Entry("a", 1)], "assets[0].name must be \"\": the first entry is the main asset" },
        { [default], "assets[0].name must be a string" },
        { [Entry("", 1), Entry("", 2)], "assets[1].name" + NameRule },
        { [Entry("", 1), Entry("B", 2)], "assets[1].name" + NameRule },
        { [Entry("", 1), Entry("b", 2), Entry("a", 3)], "assets[2].name must be after \"b\", the name of assets[1], in ordinal order" },
        { [Entry("", 1), Entry("b", 2), Entry("b", 3)], "assets[2].name must be unique, but \"b\" is a duplicate name: assets[1] has it" },
        { [Entry("", 1), Entry("b", 2), Entry("c", 1)], "assets[2].id must be unique, but assets[0] has the same id" },
        { [Entry("", 1), Entry("b", 2) with { Id = default }], "assets[1].id" + IdRule },
        { [Entry("", 1), Entry("b", 2) with { Kind = default }], "assets[1].kind must be an asset kind: four ASCII letters or digits" },
        { [Entry("", 1), Entry("b", 2) with { Kind = default }, Entry("a", 1)], "assets[1].kind must be an asset kind: four ASCII letters or digits" },
        { [Entry("", 1), Entry("B", 1)], "assets[1].name" + NameRule },
        { [Entry("", 1), Entry("b", 2) with { Id = default, Kind = default }], "assets[1].id" + IdRule },
    };

    [Theory]
    [MemberData(nameof(EntryRules))]
    public void WithAssets_Rules(AssetMetaEntry[] assets, string message)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => Meta().WithAssets(assets));

        Assert.Equal("assets", exception.ParamName);
        Assert.Equal(message + " (Parameter 'assets')", exception.Message);
    }

    [Fact]
    public void WithAssets_Null_Throws()
    {
        Assert.Equal("assets", Assert.Throws<ArgumentNullException>(() => Meta().WithAssets(null!)).ParamName);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public void WithAssets_EntryCountLimits_Accepted(int count)
    {
        AssetMeta meta = Meta().WithAssets(Entries(count));

        Assert.Equal(Entries(count), Read(meta.ToJson()).Assets);
    }

    [Fact]
    public void WithAssets_NoteExample_ReplacesOnlyTheAssets()
    {
        AssetMeta before = Meta("""{"a": 1}""") with { Importer = "aseprite", SettingsVersion = 7, Compression = AssetCompression.Brotli };
        IReadOnlyList<AssetMetaEntry> example = Read(Encoding.UTF8.GetBytes(AssetMetaReadTests.NoteExample)).Assets;

        AssetMeta after = before.WithAssets(example);

        Assert.Equal(["", "page-0"], after.Assets.Select(entry => entry.Name));
        Assert.Equal(before, after with { Assets = before.Assets });
        Assert.Equal([Entry("", 1)], before.Assets);
    }

    [Fact]
    public void WithAssets_CopiesTheList()
    {
        List<AssetMetaEntry> list = [Entry("", 1), Entry("b", 2)];
        AssetMeta meta = Meta().WithAssets(list);

        list[1] = default;
        list.RemoveAt(0);

        Assert.Equal([Entry("", 1), Entry("b", 2)], meta.Assets);

        // Nor can the copy be written through a cast.
        Assert.Throws<NotSupportedException>(() => ((IList<AssetMetaEntry>)meta.Assets)[0] = default);
        Assert.Equal(Entry("", 1), meta.Assets[0]);
    }

    // The rows are encoded as Latin-1, so ÿ is the byte FF and ï»¿ a byte-order mark. '@' stands for 1,025 letters.
    [Theory]
    [InlineData("", "malformed JSON (line 1, column 1)")]
    [InlineData("ï»¿{}", "malformed JSON (line 1, column 1)")]
    [InlineData("""{"a": 1""", "malformed JSON (line 1, column 8)")]
    [InlineData("""{"a": 1,}""", "malformed JSON (line 1, column 9)")]
    [InlineData("{} {}", "malformed JSON (line 1, column 4)")]
    [InlineData("""{}, "importer": "x" """, "malformed JSON (line 1, column 3)")]
    [InlineData("[1]", "settings must be an object, found an array (line 1, column 1)")]
    [InlineData(" null", "settings must be an object, found null (line 1, column 2)")]
    [InlineData("{\"a\": 1,\n \"a\": 2}", "a appears more than once (line 2, column 7)")]
    [InlineData("""{"a": {"b": 1, "\u0062": 2}}""", @"\u0062 appears more than once (line 1, column 26)")]
    [InlineData("""{"\ud800": 1}""", "a property name isn't valid Unicode text (line 1, column 2)")]
    [InlineData("""{"a": ["\ud800"]}""", "settings holds a string that isn't valid Unicode text (line 1, column 8)")]
    [InlineData("""{"a": "ÿ"}""", "settings holds a string that isn't valid Unicode text (line 1, column 7)")]
    [InlineData("""{"a": "@"}""", "a holds a string of 1025 bytes, more than the limit of 1024 bytes (line 1, column 7)")]
    [InlineData("""{"@": 1}""", "a property name is 1025 bytes, more than the limit of 1024 bytes (line 1, column 2)")]
    public void WithSettings_Rules(string settings, string message)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(settings.Replace("@", new string('s', 1025), StringComparison.Ordinal));

        ArgumentException exception = Assert.Throws<ArgumentException>(() => Meta().WithSettings(1, bytes));

        Assert.Equal("settings", exception.ParamName);
        Assert.Equal(message + " (Parameter 'settings')", exception.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WithSettings_Rules_VersionBelowOne(int settingsVersion)
    {
        // The version is checked before the settings, which are malformed here.
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => Meta().WithSettings(settingsVersion, default));

        Assert.Equal("settingsVersion", exception.ParamName);
    }

    [Fact]
    public void WithSettings_Rules_DepthIsTheFiles()
    {
        // The settings are at level 2 of the file, so 31 levels of them reach level 32. The 32nd '{' is after 31 of 6 bytes.
        AssetMeta deepest = Meta().WithSettings(1, Encoding.UTF8.GetBytes(Nested(31)));
        ArgumentException exception = Assert.Throws<ArgumentException>(() => Meta().WithSettings(1, Encoding.UTF8.GetBytes(Nested(32))));

        Assert.Equal(deepest.ToJson(), Read(deepest.ToJson()).ToJson());
        Assert.Equal(TooDeep + " (line 1, column 187) (Parameter 'settings')", exception.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData(" {\"a\": 1}\r\n")]
    [InlineData("""{"version": "2", "importer": null, "settings": {"version": 0}}""")]
    public void WithSettings_ReplacesOnlyTheSettings(string settings)
    {
        AssetMeta before = Meta("""{"b": 1}""") with { Importer = "aseprite", Compression = AssetCompression.None };

        AssetMeta after = before.WithSettings(int.MaxValue, Encoding.UTF8.GetBytes(settings));

        Assert.Equal(settings, Encoding.UTF8.GetString(after.Settings.Span));
        Assert.Equal(int.MaxValue, after.SettingsVersion);
        Assert.Equal(before, after with { Settings = before.Settings, SettingsVersion = 1 });
        Assert.Equal("""{"b": 1}""", Encoding.UTF8.GetString(before.Settings.Span));
        Assert.Equal(after.ToJson(), Read(after.ToJson()).ToJson());
    }

    [Fact]
    public void WithSettings_SizeLimit_IsLeftToToJson()
    {
        // 1 MiB of spaces around an empty object, which the canonical form leaves out.
        AssetMeta meta = Meta().WithSettings(1, Encoding.UTF8.GetBytes("{" + new string(' ', AssetMeta.MaxBytes) + "}"));

        Assert.Equal(Canonical("{}"), Text(meta));
    }

    [Fact]
    public void WithSettings_StringLimitOnceEscaped_IsLeftToToJson()
    {
        // 100 emoji are 400 bytes as text, and 1,200 once ToJson writes each as two escapes.
        string emoji = string.Concat(Enumerable.Repeat("😀", 100));
        AssetMeta meta = Meta().WithSettings(1, Encoding.UTF8.GetBytes($$"""{"a": "{{emoji}}"}"""));

        AssertCantWrite(meta, CantWrite + "a holds a string of 1200 bytes, more than the limit of 1024 bytes");
    }

    [Fact]
    public void WithSettings_CopiesTheBytes()
    {
        byte[] settings = Encoding.UTF8.GetBytes("""{"a": 1}""");
        AssetMeta meta = Meta().WithSettings(1, settings);

        settings.AsSpan().Fill((byte)' ');

        Assert.Equal("""{"a": 1}""", Encoding.UTF8.GetString(meta.Settings.Span));
    }

    private static Gen<AssetMeta> RandomSidecar
    {
        get
        {
            const string NameCharacters = "abcdefghijklmnopqrstuvwxyz0123456789._-";
            string[] importers = ["a", "png", "aseprite", "x-9-"];
            var name = Gen.Select(
                Gen.Int[0, 35],
                Gen.Int[0, NameCharacters.Length - 1].Array[0, 4],
                (first, rest) => NameCharacters[first] + string.Concat(rest.Select(i => NameCharacters[i])));
            var assets = Gen.Select(name.Array[0, 40], Gen.Int, (names, seed) => names
                .Append(string.Empty)
                .Distinct()
                .Order(StringComparer.Ordinal)
                .Select((text, i) => new AssetMetaEntry(
                    text,
                    AssetId.FromGuid(new Guid(seed, (short)i, 1, 0xAB, 0, 0, 0, 0, 0, 0, 0xCD)),
                    i % 2 == 0 ? AssetKind.Texture : AssetKind.FromCode("ab12")))
                .ToArray());
            return Gen.Select(
                Gen.Int[0, importers.Length - 1],
                Gen.Int[1, int.MaxValue],
                RandomObject(4),
                Gen.Int[0, 3],
                assets,
                (importer, version, settings, compression, entries) => new AssetMeta
                {
                    Importer = importers[importer],
                    SettingsVersion = version,
                    Settings = Encoding.UTF8.GetBytes(settings),
                    Compression = (AssetCompression)compression,
                    Assets = entries,
                });
        }
    }

    /// <summary>A random JSON object, <paramref name="levels"/> levels deep at most, with whitespace no canonical form has.</summary>
    private static Gen<string> RandomObject(int levels) =>
        Gen.Select(RandomText, RandomValue(levels - 1)).Array[0, 4].Select(properties =>
            "{ " + string.Join("\r\n,", properties.Select((property, i) => $"\"{i}{property.Item1}\" :\t{property.Item2}")) + "}");

    private static Gen<string> RandomValue(int levels)
    {
        string[] scalars = ["0", "-0", "1.0", "1e2", "1E+2", "-12.50", "123456789012345678901234567890", "true", "false", "null"];
        Gen<string> scalar = Gen.Int[0, scalars.Length - 1].Select(i => scalars[i]);
        Gen<string> text = RandomText.Select(value => $"\"{value}\"");
        return levels == 0
            ? Gen.OneOf(scalar, text)
            : Gen.OneOf(scalar, text, RandomObject(levels), RandomValue(levels - 1).Array[0, 4].Select(items => $"[{string.Join(" ,\n", items)} ]"));
    }

    /// <summary>The inside of a JSON string: letters, characters of 2 to 4 bytes, ones an encoder may escape, and escapes.</summary>
    private static Gen<string> RandomText
    {
        get
        {
            string[] parts = ["a", "é", "日", "😀", "<&'+>", "\u007f", "\u00a0", "\u2028", "\u202e", "/", @"\/", @"\n", @"\""", @"\\", @"\u0041", @"\ud83d\ude00", @"\u0000"];
            return Gen.Int[0, parts.Length - 1].Array[0, 6].Select(items => string.Concat(items.Select(i => parts[i])));
        }
    }

    /// <summary>An instance made with an object initialiser, which checks nothing.</summary>
    private static AssetMeta Meta(string settings = "{}") => new()
    {
        Importer = "png",
        SettingsVersion = 1,
        Settings = Encoding.UTF8.GetBytes(settings),
        Assets = [Entry("", 1)],
    };

    /// <summary>What <c>Meta(...)</c> is in canonical form, given its settings and compression line in that form.</summary>
    private static string Canonical(string settings, string compression = "") => $$"""
        {
          "version": 1,
          "importer": "png",
          "settingsVersion": 1,
          "settings": {{settings}},{{compression}}
          "assets": [
            {
              "name": "",
              "id": "00000000-0000-0000-0000-000000000001",
              "kind": "TXTR"
            }
          ]
        }

        """;

    private static AssetMetaEntry Entry(string name, int id) =>
        new(name, AssetId.Parse($"00000000-0000-0000-0000-{id:x12}"), AssetKind.Texture);

    /// <summary><paramref name="count"/> valid entries: "", then n0001, n0002 and so on.</summary>
    private static AssetMetaEntry[] Entries(int count) =>
        [.. Enumerable.Range(0, count).Select(i => Entry(i == 0 ? "" : $"n{i:0000}", i + 1))];

    /// <summary>An object of <paramref name="levels"/> levels, the innermost empty.</summary>
    private static string Nested(int levels) =>
        new StringBuilder().Insert(0, "{\"a\": ", levels - 1).Append("{}").Append('}', levels - 1).ToString();

    private static string Text(AssetMeta meta) => Encoding.UTF8.GetString(meta.ToJson());

    private static AssetMeta Read(byte[] json)
    {
        Result<AssetMeta> result = AssetMeta.Read(json, _path);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void AssertCantWrite(AssetMeta meta, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(meta.ToJson).Message);
}
