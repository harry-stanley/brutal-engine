using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>
/// <see cref="AssetMeta.Read(ReadOnlySpan{byte}, VfsPath)"/>: the format version and the reading limits of docs/design/asset-pipeline.md section 1.
/// Expected positions are worked by hand from the inputs: lines and columns are 1-based, columns count bytes.
/// </summary>
public sealed class AssetMetaReadTests
{
    private const string PathText = "res://hero.png.meta";

    // The example of the note's section 1, byte for byte (LF line endings).
    internal const string NoteExample = """
        {
          "version": 1,
          "importer": "aseprite",
          "settingsVersion": 1,
          "settings": {
            "ignoreLayers": [
              "guides"
            ]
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

    // A valid assets property, for inputs that test something else.
    private const string Assets = "\"assets\": [{\"name\": \"\", \"id\": \"0f8fad5b-d9cb-469f-a165-70867728950e\", \"kind\": \"TXTR\"}]";

    private static readonly VfsPath _path = VfsPath.Parse(PathText);

    [Fact]
    public void NoteExample_ReadsEveryProperty()
    {
        AssetMeta meta = ReadSuccess(NoteExample);

        Assert.Equal("aseprite", meta.Importer);
        Assert.Equal(1, meta.SettingsVersion);
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(meta.Settings.Span), JsonNode.Parse("""{"ignoreLayers":["guides"]}""")),
            Encoding.UTF8.GetString(meta.Settings.Span));
        Assert.Equal(
            [
                new AssetMetaEntry("", AssetId.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), AssetKind.FromCode("ATLS")),
                new AssetMetaEntry("page-0", AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), AssetKind.Texture),
            ],
            meta.Assets);
    }

    [Fact]
    public void Settings_AreTheBytesAsRead()
    {
        AssetMeta meta = ReadSuccess(NoteExample);

        Assert.Equal("{\n    \"ignoreLayers\": [\n      \"guides\"\n    ]\n  }", Encoding.UTF8.GetString(meta.Settings.Span));
    }

    [Fact]
    public void SettingsVersion_ReadAsWritten()
    {
        AssetMeta meta = ReadSuccess($$"""{"version": 1, "importer": "png", "settingsVersion": 7, "settings": {}, {{Assets}}}""");

        Assert.Equal(7, meta.SettingsVersion);
        Assert.Equal("png", meta.Importer);
        Assert.Equal("{}", Encoding.UTF8.GetString(meta.Settings.Span));
        Assert.Single(meta.Assets);
    }

    [Fact]
    public void Compression_IsAKnownProperty()
    {
        AssetMeta meta = ReadSuccess($$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {}, "compression": "deflate", {{Assets}}}""");

        Assert.Equal("png", meta.Importer);
    }

    [Fact]
    public void Entries_IdAndKind_AcceptedAsTheirParsersAccept()
    {
        AssetMeta meta = ReadSuccess("""
            {"version": 1, "importer": "png", "settingsVersion": 1, "settings": {}, "assets": [{"name": "", "id": "7C9E6679-7425-40DE-944B-E07FC1F90AE7", "kind": "ab12"}]}
            """);

        AssetMetaEntry entry = Assert.Single(meta.Assets);
        Assert.Equal(AssetId.Parse("7c9e6679-7425-40de-944b-e07fc1f90ae7"), entry.Id);
        Assert.Equal(AssetKind.FromCode("ab12"), entry.Kind);
        Assert.Equal("", entry.Name);
    }

    [Fact]
    public void Assets_CannotBeChangedThroughTheList()
    {
        AssetMeta meta = ReadSuccess(NoteExample);
        var list = (IList<AssetMetaEntry>)meta.Assets;

        Assert.Throws<NotSupportedException>(() => list[0] = default);
        Assert.Equal("", meta.Assets[0].Name);
    }

    [Theory]
    [InlineData(AssetMeta.MaxBytes, true)]
    [InlineData(AssetMeta.MaxBytes + 1, false)]
    public void Size_Limit(int size, bool accepted)
    {
        byte[] json = Padded($$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {}, {{Assets}}}""", size);

        Result<AssetMeta> result = AssetMeta.Read(json, _path);

        if (accepted)
        {
            Assert.Equal("png", result.Value.Importer);
        }
        else
        {
            AssertFailure(result, ErrorKind.InvalidData, $"{PathText}: the sidecar is 1048577 bytes, more than the limit of 1048576 bytes");
        }
    }

    [Fact]
    public void Size_AboveLimit_FailsBeforeParsing()
    {
        // A newer version would be Unsupported if the payload were parsed; above the limit it never is.
        byte[] json = Padded("""{"version": 2}""", AssetMeta.MaxBytes + 1);

        AssertFailure(AssetMeta.Read(json, _path), ErrorKind.InvalidData, "more than the limit of 1048576 bytes");
    }

    [Fact]
    public void Size_AtLimit_IsParsed()
    {
        byte[] json = Padded("""{"version": 2}""", AssetMeta.MaxBytes);

        AssertFailure(AssetMeta.Read(json, _path), ErrorKind.Unsupported, "version 2 is newer than this reader");
    }

    /// <summary>
    /// A name or string between its quotes, and whether it is within the limit of 1,024 bytes as the file writes them:
    /// an escape counts all its bytes, and a character all of its UTF-8 bytes (3 for a euro sign).
    /// </summary>
    public static TheoryData<string, int, bool> LongTexts => new()
    {
        { new string('s', 1024), 1024, true },
        { new string('s', 1025), 1025, false },
        { string.Concat(Enumerable.Repeat(@"\n", 512)), 1024, true },
        { string.Concat(Enumerable.Repeat(@"\n", 512)) + "s", 1025, false },
        { string.Concat(Enumerable.Repeat(@"\u0073", 171)), 1026, false },
        { new string('\u20ac', 341) + "s", 1024, true },
        { new string('\u20ac', 342), 1026, false },
    };

    [Theory]
    [MemberData(nameof(LongTexts))]
    public void StringLength_Limit(string text, int bytes, bool accepted)
    {
        // "settings" opens at byte 69: a name in it is at byte 70, the value of "a" at 75 and one in an array at 76.
        AssertLimit($$"""{"{{text}}": 1}""", $"a property name is {bytes} bytes", 70);
        AssertLimit($$"""{"a": "{{text}}"}""", $"a holds a string of {bytes} bytes", 75);
        AssertLimit($$"""{"a": ["{{text}}"]}""", $"a holds a string of {bytes} bytes", 76);

        void AssertLimit(string settings, string problem, int column)
        {
            string json = $$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {{settings}}, {{Assets}}}""";
            Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

            if (accepted)
            {
                Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
                Assert.Equal(settings, Encoding.UTF8.GetString(result.Value.Settings.Span));
            }
            else
            {
                AssertFailure(result, ErrorKind.InvalidData, problem);
                Assert.Equal($"{PathText}: {problem}, more than the limit of 1024 bytes (line 1, column {column})", result.Error.Message);
            }
        }
    }

    [Theory]
    [InlineData(1024, 1024, null, 0)]
    [InlineData(1025, 1, "a property name is 1025 bytes, more than the limit of 1024 bytes", 250)]
    [InlineData(1, 1025, "s holds a string of 1025 bytes, more than the limit of 1024 bytes", 255)]
    public void StringLength_Limit_AtTheDeepestLevel(int nameLength, int stringLength, string? message, int column)
    {
        // The root is level 1, "settings" 2, and the 30 objects in it end at level 32. "settings" opens at byte 69 and
        // each object above the last takes 6 bytes, so the last opens at byte 249: its name is at byte 250 and, after a
        // one-byte name, its value at 255.
        string deepest = $$"""{"{{new string('s', nameLength)}}": "{{new string('t', stringLength)}}"}""";
        string settings = new StringBuilder().Insert(0, "{\"a\": ", 30).Append(deepest).Append('}', 30).ToString();
        string json = $$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {{settings}}, {{Assets}}}""";

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        if (message is null)
        {
            Assert.Equal(settings, Encoding.UTF8.GetString(result.Value.Settings.Span));
        }
        else
        {
            AssertFailure(result, ErrorKind.InvalidData, message);
            Assert.Equal($"{PathText}: {message} (line 1, column {column})", result.Error.Message);
        }
    }

    // '@' stands for 1,025 letters. The string is a property's value, or in an array the property holds, whatever was
    // opened and closed in between; the name is quoted as every message quotes one.
    [Theory]
    [InlineData("""{"a": {"b": "@"}}""", "b")]
    [InlineData("""{"a": {"b": 1}, "c": "@"}""", "c")]
    [InlineData("""{"a": [1, "@"], "b": 1}""", "a")]
    [InlineData("""{"b": 1, "a": [[], [["@"]]]}""", "a")]
    [InlineData("""{"a": [{"b": [{"c": 1}]}, "@"]}""", "a")]
    [InlineData("""{"a": [{"b": "@"}]}""", "b")]
    [InlineData("""{"": "@"}""", "\"\"")]
    [InlineData("""{"a\nb": ["@"]}""", "a\\nb")]
    [InlineData("""{"abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz012": "@"}""", "abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz01...")]
    public void StringLength_Limit_NamesTheProperty(string settings, string property)
    {
        // "settings" opens at byte 69, as in StringLength_Limit.
        int column = 69 + settings.IndexOf("\"@", StringComparison.Ordinal);
        string json = $$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {{settings}}, {{Assets}}}"""
            .Replace("@", new string('s', 1025), StringComparison.Ordinal);

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        Assert.True(result.IsFailure, "Read succeeded.");
        Assert.Equal(
            $"{PathText}: {property} holds a string of 1025 bytes, more than the limit of 1024 bytes (line 1, column {column})",
            result.Error.Message);
    }

    [Fact]
    public void StringLength_Limit_DoesNotApplyToNumbers()
    {
        string settings = $$"""{"a": {{new string('1', 1025)}}}""";

        AssetMeta meta = ReadSuccess($$"""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {{settings}}, {{Assets}}}""");

        Assert.Equal(settings, Encoding.UTF8.GetString(meta.Settings.Span));
    }

    // '@' stands for 1,025 letters. The first problem in the text is reported, before a newer version and the property
    // rules; at one token, a name's length comes before its other checks and a string's after them.
    [Theory]
    [InlineData("""{"version": 2, "future": "@"}""", "future holds a string of 1025 bytes, more than the limit of 1024 bytes", 26)]
    [InlineData("""{"version": 2, "@": 1}""", "a property name is 1025 bytes, more than the limit of 1024 bytes", 16)]
    [InlineData("""{"importer": "@", "version": 0}""", "importer holds a string of 1025 bytes, more than the limit of 1024 bytes", 14)]
    [InlineData("""{"a": "@", "a": 1,}""", "a holds a string of 1025 bytes, more than the limit of 1024 bytes", 7)]
    [InlineData("""{"a": 1, "a": "@"}""", "a appears more than once", 15)]
    [InlineData("""{"version": "@"}""", "version must be a whole number from 1 to 2147483647, found a string", 13)]
    [InlineData("""{"version": 1, "a": "\ud800@"}""", "a holds a string of 1031 bytes, more than the limit of 1024 bytes", 21)]
    [InlineData("""{"version": 1, "\ud800@": 1}""", "a property name is 1031 bytes, more than the limit of 1024 bytes", 16)]
    public void StringLength_CheckedInDocumentOrder(string json, string message, int column)
    {
        json = json.Replace("@", new string('s', 1025), StringComparison.Ordinal);

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        AssertFailure(result, ErrorKind.InvalidData, message);
        Assert.Equal($"{PathText}: {message} (line 1, column {column})", result.Error.Message);
    }

    [Fact]
    public void ByteOrderMark_InvalidData()
    {
        byte[] json = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("""{"version": 1}""")];

        AssertFailure(
            AssetMeta.Read(json, _path),
            ErrorKind.InvalidData,
            $"{PathText}: the sidecar starts with a UTF-8 byte-order mark (line 1, column 1)");
    }

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void Depth_Limit(int depth, bool accepted)
    {
        // The root object is depth 1, the settings object 2, and each nested object one more.
        int nested = depth - 2;
        string settings = new StringBuilder().Insert(0, "{\"a\": ", nested).Append("{}").Append('}', nested).ToString();
        string json = $$"""{"version": 1, "settings": {{settings}}, "importer": "png", "settingsVersion": 1, {{Assets}}}""";

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        if (accepted)
        {
            Assert.Equal(settings, Encoding.UTF8.GetString(result.Value.Settings.Span));
        }
        else
        {
            // The settings object opens at byte 27 (0-based) and each "{\"a\": " is 6 bytes, so the 33rd '{' is at
            // byte 27 + 6 * 31 = 213 of the only line: column 214.
            AssertFailure(result, ErrorKind.InvalidData, "the sidecar nests deeper than 32 objects or arrays");
            AssertFailure(result, ErrorKind.InvalidData, "(line 1, column 214)");
        }
    }

    [Fact]
    public void Depth_AboveLimitWithNewerVersion_InvalidData()
    {
        // Malformed JSON outranks a newer version: the version pass itself enforces the depth limit. "version": 2 has
        // the length of "version": 1, so the 33rd '{' is at byte 213 (0-based) as in Depth_Limit: column 214.
        string settings = new StringBuilder().Insert(0, "{\"a\": ", 31).Append("{}").Append('}', 31).ToString();
        string json = $$"""{"version": 2, "settings": {{settings}}}""";

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        AssertFailure(result, ErrorKind.InvalidData, $"{PathText}: the sidecar nests deeper than 32 objects or arrays");
        Assert.EndsWith(" (line 1, column 214)", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TrailingContentWithNewerVersion_InvalidData()
    {
        // The version pass reads to the end of the input, so content after the root object is refused before a newer
        // version is reported. The 'x' is byte 15 (0-based) of the only line: column 16.
        AssertFailure(
            AssetMeta.Read("""{"version": 2} x"""u8, _path),
            ErrorKind.InvalidData,
            $"{PathText}: malformed JSON (line 1, column 16)");
    }

    [Theory]
    [InlineData(null, ErrorKind.InvalidData, "version is missing (line 1, column 1)")]
    [InlineData("0", ErrorKind.InvalidData, "version 0 isn't a sidecar version; the first is 1 (line 2, column 14)")]
    [InlineData("1", null, null)]
    [InlineData("2", ErrorKind.Unsupported, "version 2 is newer than this reader (line 2, column 14)")]
    public void Version_Rules(string? version, ErrorKind? expected, string? message)
    {
        const string Rest = "  \"importer\": \"aseprite\",\n  \"settingsVersion\": 1,\n  \"settings\": {},\n  " + Assets + "\n}\n";
        string json = version is null
            ? "{\n" + Rest
            : $"{{\n  \"version\": {version},\n{Rest}";

        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        if (expected is null)
        {
            Assert.Equal("aseprite", result.Value.Importer);
        }
        else
        {
            // The note's example message, exactly: the path, the property and the position of its value.
            AssertFailure(result, expected.Value, $"{PathText}: {message}");
            Assert.Equal($"{PathText}: {message}", result.Error.Message);
        }
    }

    [Theory]
    [InlineData("-1", "version -1 isn't a sidecar version; the first is 1")]
    [InlineData("\"1\"", "version must be a whole number from 1 to 2147483647, found a string")]
    [InlineData("1.5", "version must be a whole number from 1 to 2147483647")]
    [InlineData("2147483648", "version must be a whole number from 1 to 2147483647")]
    [InlineData("-2147483649", "version must be a whole number from 1 to 2147483647")]
    [InlineData("null", "version must be a whole number from 1 to 2147483647, found null")]
    public void Version_NotAPositiveWholeNumber_InvalidData(string version, string message)
    {
        string json = $"{{\n  \"version\": {version}\n}}";

        AssertFailure(AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path), ErrorKind.InvalidData, $"{PathText}: {message} (line 2, column 14)");
    }

    [Fact]
    public void Version_Missing_PositionIsTheRootObject()
    {
        AssertFailure(
            AssetMeta.Read("\n {\"importer\": \"a\"}"u8, _path),
            ErrorKind.InvalidData,
            $"{PathText}: version is missing (line 2, column 2)");
    }

    [Fact]
    public void Version_CrLfLineEndings_CountedAsOneLineEach()
    {
        AssertFailure(
            AssetMeta.Read("{\r\n  \"importer\": \"a\",\r\n  \"version\": 2\r\n}\r\n"u8, _path),
            ErrorKind.Unsupported,
            $"{PathText}: version 2 is newer than this reader (line 3, column 14)");
    }

    [Fact]
    public void Settings_DoNotShareTheInput()
    {
        byte[] json = Encoding.UTF8.GetBytes($$"""{"version": 1, "settings": {"a": 1}, "importer": "png", "settingsVersion": 1, {{Assets}}}""");
        AssetMeta meta = AssetMeta.Read(json, _path).Value;

        json.AsSpan().Fill((byte)' ');

        Assert.Equal("""{"a": 1}""", Encoding.UTF8.GetString(meta.Settings.Span));
    }

    [Fact]
    public void Version_Twice_InvalidData()
    {
        AssertFailure(
            AssetMeta.Read("{\n  \"version\": 1,\n  \"version\": 1\n}"u8, _path),
            ErrorKind.InvalidData,
            $"{PathText}: version appears more than once (line 3, column 14)");
    }

    [Fact]
    public void Version_NewerWithUnknownProperties_Unsupported()
    {
        AssertFailure(
            AssetMeta.Read("""{"future": {"x": 1}, "version": 2}"""u8, _path),
            ErrorKind.Unsupported,
            "version 2 is newer than this reader (line 1, column 33)");
    }

    public static TheoryData<string, string, int, int> MalformedJson => new()
    {
        // Truncated: the input ends after the importer's value, 24 bytes into line 3.
        { "{\n  \"version\": 1,\n  \"importer\": \"aseprite\"", "malformed JSON", 3, 25 },

        // A trailing comma: the '}' that follows it is the first byte of line 3.
        { "{\n  \"version\": 1,\n}", "malformed JSON", 3, 1 },

        // A duplicate property: it is refused at the repeated value, 14 bytes into line 4.
        { "{\n  \"version\": 1,\n  \"importer\": \"a\",\n  \"importer\": \"b\"\n}", "importer appears more than once", 4, 15 },

        // An unknown top-level property: it is refused at its name, 2 bytes into line 3.
        { "{\n  \"version\": 1,\n  \"importr\": \"a\"\n}", "importr isn't a sidecar property", 3, 3 },
    };

    [Theory]
    [MemberData(nameof(MalformedJson))]
    public void MalformedJson_InvalidDataWithPosition(string json, string fragment, int line, int column)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        TestContext.Current.TestOutputHelper?.WriteLine(result.IsFailure ? result.Error.Message : "(success)");
        AssertFailure(result, ErrorKind.InvalidData, fragment);
        Assert.StartsWith($"{PathText}: ", result.Error.Message, StringComparison.Ordinal);
        Assert.EndsWith($" (line {line}, column {column})", result.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "(line 1, column 1)")]
    [InlineData("[1]", "the sidecar must be a JSON object (line 1, column 1)")]
    [InlineData("{\"version\": 1} x", "(line 1, column 16)")]
    [InlineData("{\"version\": 1, \"importer\": 5}", "importer must be an importer id")]
    [InlineData("{\"version\": 1, \"Importer\": \"a\"}", "Importer isn't a sidecar property")]
    [InlineData("{\"version\": 1, \"settings\": {\"a\": 1, \"a\": 2}}", "a appears more than once")]
    [InlineData("{\"version\": 1, \"assets\": [null]}", "assets[0] must be an object, found null")]
    [InlineData("{\"version\": 1, \"assets\": [{\"id\": \"7c9e6679-7425-40de-944b-e07fc1f90ae7\", \"kind\": \"TXTR\"}]}", "assets[0].name is missing")]
    [InlineData("{\"version\": 1, \"assets\": [{\"name\": null, \"id\": \"7c9e6679-7425-40de-944b-e07fc1f90ae7\", \"kind\": \"TXTR\"}]}", "assets[0].name must be a string, found null")]
    [InlineData("{\"version\": 1, \"assets\": [{\"name\": \"\", \"kind\": \"TXTR\"}]}", "assets[0].id is missing")]
    [InlineData("{\"version\": 1, \"assets\": [{\"name\": \"\", \"id\": \"7c9e6679-7425-40de-944b-e07fc1f90ae7\"}]}", "assets[0].kind is missing")]
    public void OtherMalformedJson_InvalidData(string json, string fragment)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);

        TestContext.Current.TestOutputHelper?.WriteLine(result.IsFailure ? result.Error.Message : "(success)");
        AssertFailure(result, ErrorKind.InvalidData, fragment);
        Assert.StartsWith($"{PathText}: ", result.Error.Message, StringComparison.Ordinal);
        Assert.Matches(@" \(line \d+, column \d+\)$", result.Error.Message);
    }

    [Theory]
    [InlineData("\"nope\"", "assets[1].id must be an asset id")]
    [InlineData("\"00000000-0000-0000-0000-000000000000\"", "assets[1].id must be an asset id")]
    [InlineData("\"{7c9e6679-7425-40de-944b-e07fc1f90ae7}\"", "assets[1].id must be an asset id")]
    [InlineData("5", "assets[1].id must be an asset id")]
    public void Entries_MalformedId_InvalidData(string id, string fragment)
    {
        string json = $$"""
            {"version": 1, "assets": [{"name": "", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "kind": "ATLS"}, {"name": "b", "id": {{id}}, "kind": "TXTR"}]}
            """;

        AssertFailure(AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path), ErrorKind.InvalidData, $"{PathText}: {fragment}");
    }

    [Theory]
    [InlineData("\"TXT\"")]
    [InlineData("\"TXTRS\"")]
    [InlineData("\"TX-R\"")]
    [InlineData("1")]
    public void Entries_MalformedKind_InvalidData(string kind)
    {
        string json = $$"""
            {"version": 1, "assets": [{"name": "", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "kind": "ATLS"}, {"name": "b", "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7", "kind": {{kind}}}]}
            """;

        AssertFailure(AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path), ErrorKind.InvalidData, $"{PathText}: assets[1].kind must be an asset kind");
    }

    [Fact]
    public void Read_DefaultPath_Throws()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => AssetMeta.Read("""{"version": 1}"""u8, default));

        Assert.Equal("path", exception.ParamName);
    }

    private static AssetMeta ReadSuccess(string json)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void AssertFailure(Result<AssetMeta> result, ErrorKind kind, string fragment)
    {
        Assert.True(result.IsFailure, "Read succeeded.");
        Assert.Equal(kind, result.Error.Kind);
        Assert.Contains(fragment, result.Error.Message, StringComparison.Ordinal);
    }

    private static byte[] Padded(string json, int size)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] padded = new byte[size];
        bytes.CopyTo(padded, 0);
        padded.AsSpan(bytes.Length).Fill((byte)' ');
        return padded;
    }
}
