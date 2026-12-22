using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>
/// <see cref="AssetMeta.Read(ReadOnlySpan{byte}, VfsPath)"/>'s property rules (docs/design/asset-pipeline.md section 1: <c>importer</c>,
/// <c>settingsVersion</c>, <c>settings</c>, <c>compression</c>, the JSON types and the required properties) and the
/// <c>BEC1002</c> diagnostic every failure carries. Expected lines and columns are counted by hand from the literal
/// JSON: 1-based, columns in bytes.
/// </summary>
public sealed class AssetMetaPropertyTests
{
    private const string PathText = "res://hero.png.meta";

    private const string ImporterRule =
        "importer must be an importer id: a lower-case ASCII letter, then at most 31 lower-case ASCII letters, digits or '-'";

    private const string SettingsVersionRule = "settingsVersion must be a whole number from 1 to 2147483647";

    private const string CompressionRule = "compression must be \"auto\", \"none\", \"deflate\" or \"brotli\"";

    private const string UnknownProperty =
        " isn't a sidecar property; the properties are version, importer, settingsVersion, settings, compression and assets";

    private const string NameNotText = "a property name isn't valid Unicode text";

    private const string FoundNotText = ", found text that isn't valid Unicode";

    private const string SettingsNotText = "settings holds a string that isn't valid Unicode text";

    private const string NameRule = "assets[0].name must be a string";

    private const string IdRule =
        "assets[0].id must be an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero";

    private const string KindRule = "assets[0].kind must be an asset kind: four ASCII letters or digits";

    private const string OneEntry = """[{"name": "", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "kind": "TXTR"}]""";

    private static readonly VfsPath _path = VfsPath.Parse(PathText);

    // Sidecar() puts each property on its own line, in this order: version (line 2), importer (3), settingsVersion
    // (4), settings (5), compression (6, when given), assets. A value starts after two spaces, the quoted name, a colon
    // and a space: column 15 for importer and settings, 22 for settingsVersion, 18 for compression.
    [Theory]
    [InlineData("a")]
    [InlineData("abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("a0-9")]
    [InlineData("z-")]
    [InlineData("png")]
    public void Importer_Grammar(string importer)
    {
        AssetMeta meta = ReadSuccess(Sidecar(importer: Quoted(importer)));

        Assert.Equal(importer, meta.Importer);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    [InlineData("0abc")]
    [InlineData("-abc")]
    [InlineData("Png")]
    [InlineData("pnG")]
    [InlineData("a_b")]
    [InlineData("\u00e9a")]
    [InlineData("a\u00e9")]
    [InlineData("a b")]
    public void Importer_Grammar_Refused(string importer)
    {
        AssertFailure(Sidecar(importer: Quoted(importer)), $"{ImporterRule} (line 3, column 15)");
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2147483647", int.MaxValue)]
    public void SettingsVersion_Rules(string settingsVersion, int expected)
    {
        AssetMeta meta = ReadSuccess(Sidecar(settingsVersion: settingsVersion));

        Assert.Equal(expected, meta.SettingsVersion);
    }

    [Theory]
    [InlineData("0", "")]
    [InlineData("-1", "")]
    [InlineData("1.5", "")]
    [InlineData("1.0", "")]
    [InlineData("1e0", "")]
    [InlineData("2147483648", "")]
    [InlineData("\"1\"", ", found a string")]
    [InlineData("null", ", found null")]
    public void SettingsVersion_Rules_Refused(string settingsVersion, string found)
    {
        AssertFailure(Sidecar(settingsVersion: settingsVersion), $"{SettingsVersionRule}{found} (line 4, column 22)");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"a": {"b": [1, {"c": null}]}, "d": "e"}""")]
    [InlineData("""{"version": 2, "importer": 5, "assets": null}""")]
    [InlineData("""{"a": 1, "A": 2}""")]
    public void Settings_MustBeObject(string settings)
    {
        AssetMeta meta = ReadSuccess(Sidecar(settings: settings));

        Assert.Equal(settings, Encoding.UTF8.GetString(meta.Settings.Span));
    }

    [Theory]
    [InlineData("[]", "an array")]
    [InlineData("\"{}\"", "a string")]
    [InlineData("1", "a number")]
    [InlineData("false", "a boolean")]
    [InlineData("null", "null")]
    public void Settings_MustBeObject_Refused(string settings, string found)
    {
        AssertFailure(Sidecar(settings: settings), $"settings must be an object, found {found} (line 5, column 15)");
    }

    [Theory]
    [InlineData(null, AssetCompression.Auto)]
    [InlineData("auto", AssetCompression.Auto)]
    [InlineData("none", AssetCompression.None)]
    [InlineData("deflate", AssetCompression.Deflate)]
    [InlineData("brotli", AssetCompression.Brotli)]
    public void Compression_Values(string? compression, AssetCompression expected)
    {
        AssetMeta meta = ReadSuccess(Sidecar(compression: compression is null ? null : Quoted(compression)));

        Assert.Equal(expected, meta.Compression);
    }

    [Theory]
    [InlineData("\"Auto\"", "")]
    [InlineData("\"zstd\"", "")]
    [InlineData("\"\"", "")]
    [InlineData("\"deflate \"", "")]
    [InlineData("null", ", found null")]
    [InlineData("0", ", found a number")]
    public void Compression_Values_Refused(string compression, string found)
    {
        AssertFailure(Sidecar(compression: compression), $"{CompressionRule}{found} (line 6, column 18)");
    }

    [Theory]
    [InlineData("version")]
    [InlineData("importer")]
    [InlineData("settingsVersion")]
    [InlineData("settings")]
    [InlineData("assets")]
    public void RequiredProperty_Missing(string property)
    {
        string json = Sidecar(
            version: property != "version",
            importer: property == "importer" ? null : "\"png\"",
            settingsVersion: property == "settingsVersion" ? null : "1",
            settings: property == "settings" ? null : "{}",
            assets: property == "assets" ? null : OneEntry);

        // The position of a missing property is the root object's '{'.
        AssertFailure(json, $"{property} is missing (line 1, column 1)");
    }

    [Theory]
    [InlineData("{\"assets\": " + OneEntry + ", \"version\": 1, \"settings\": {}}", "importer")]
    [InlineData("{\"assets\": " + OneEntry + ", \"version\": 1, \"importer\": \"png\"}", "settingsVersion")]
    [InlineData("""{"version": 1, "importer": "png", "settingsVersion": 1}""", "settings")]
    public void RequiredProperty_SeveralMissing_TheFirstInTableOrderIsNamed(string json, string property)
    {
        AssertFailure(json, $"{property} is missing (line 1, column 1)");
    }

    [Theory]
    [InlineData("{}", "name")]
    [InlineData("{\"kind\": \"TXTR\"}", "name")]
    [InlineData("{\"name\": \"\"}", "id")]
    [InlineData("{\"kind\": \"TXTR\", \"name\": \"\"}", "id")]
    public void Entry_SeveralMissing_TheFirstIsNamed(string entry, string property)
    {
        // "{\"version\": 1, \"assets\": [" is 26 bytes, so the entry's '{' is byte 27.
        AssertFailure($$"""{"version": 1, "assets": [{{entry}}]}""", $"assets[0].{property} is missing (line 1, column 27)");
    }

    [Fact]
    public void Properties_CheckedInDocumentOrder_BeforeMissingOnes()
    {
        // compression comes before the importer in the text, so its error is reported, not the importer's.
        AssertFailure("""{"version": 1, "compression": "zip", "importer": "A"}""", $"{CompressionRule} (line 1, column 31)");
    }

    /// <summary>One row per rule: the input, the message, and the hand-counted line and column of the offending token.</summary>
    public static TheoryData<string, string, int, int> Failures => new()
    {
        // importer: its grammar, then its type. Line 3 is "  \"importer\": \"a_b\"": the value's quote is byte 15.
        { "{\n  \"version\": 1,\n  \"importer\": \"a_b\"\n}", ImporterRule, 3, 15 },
        { "{\"version\": 1,\n\"importer\": true}", $"{ImporterRule}, found a boolean", 2, 13 },

        // settingsVersion: "{\"version\": 1, " is 15 bytes, the quoted name 17, then ": ": the 0 is byte 35.
        { "{\"version\": 1, \"settingsVersion\": 0}", SettingsVersionRule, 1, 35 },
        { "{\"version\": 1,\n  \"settingsVersion\": \"1\"}", $"{SettingsVersionRule}, found a string", 2, 22 },

        // settings: a tab is one byte, so the 1 after "\t\"settings\": " is byte 14.
        { "{\"version\": 1,\n  \"settings\": []}", "settings must be an object, found an array", 2, 15 },
        { "{\"version\": 1,\n\t\"settings\": 1}", "settings must be an object, found a number", 2, 14 },

        // compression: a wrong value, and null (byte 31 of "{\"version\": 1, \"compression\": null}").
        { "{\"version\": 1,\n  \"compression\": \"Auto\"}", CompressionRule, 2, 18 },
        { "{\"version\": 1, \"compression\": null}", $"{CompressionRule}, found null", 1, 31 },

        // A missing property is reported at the root's '{', here after two blank lines and two spaces.
        { "\n\n  {\"version\": 1, \"importer\": \"png\"}", "settingsVersion is missing", 3, 3 },
        { "{\"version\": 1, \"importer\": \"png\", \"settingsVersion\": 1, \"settings\": {}}", "assets is missing", 1, 1 },
        { "{}", "version is missing", 1, 1 },

        // An unknown property is reported at its name.
        { "{\n  \"version\": 1,\n  \"importr\": \"png\"\n}", "importr isn't a sidecar property; the properties are version, importer, settingsVersion, settings, compression and assets", 3, 3 },

        // assets and its entries: "{\"version\": 1, \"assets\": " is 25 bytes, so the value starts at byte 26.
        { "{\"version\": 1, \"assets\": {}}", "assets must be an array, found an object", 1, 26 },
        { "{\"version\": 1, \"assets\": [\n  null\n]}", "assets[0] must be an object, found null", 2, 3 },
        { "{\"version\": 1, \"assets\": [{\"name\": null}]}", "assets[0].name must be a string, found null", 1, 36 },
        { "{\"version\": 1, \"assets\": [{\"name\": \"\", \"id\": \"nope\", \"kind\": \"TXTR\"}]}", "assets[0].id must be an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero", 1, 46 },
        { "{\"version\": 1, \"assets\": [{\"name\": \"\", \"id\": \"0f8fad5b-d9cb-469f-a165-70867728950e\", \"kind\": 5}]}", "assets[0].kind must be an asset kind: four ASCII letters or digits, found a number", 1, 94 },
        {
            "{\"version\": 1, \"assets\": [\n  {\"name\": \"\", \"id\": \"0f8fad5b-d9cb-469f-a165-70867728950e\", \"kind\": \"ATLS\"},\n  {\"name\": \"b\", \"id\": \"7c9e6679-7425-40de-944b-e07fc1f90ae7\"}\n]}",
            "assets[1].kind is missing", 3, 3
        },

        // A repeated property, at the repeated value: line 3 is "  \"settings\": {\"a\": 1, \"a\": 2}", the 2 is byte 29.
        { "{\n  \"version\": 1,\n  \"settings\": {\"a\": 1, \"a\": 2}\n}", "a appears more than once", 3, 29 },

        // Repeated names are compared as text and quoted as written: the 2 is byte 47. Case makes a different name.
        { """{"version": 1, "settings": {"a": 1, "\u0061": 2}}""", "\\u0061 appears more than once", 1, 47 },
        { """{"version": 1, "Version": 1}""", $"Version{UnknownProperty}", 1, 16 },

        // At one token, a repeated name comes before the rule of its value: the version's, and the nesting depth (31
        // objects of 6 bytes to the first value, then "{\"b\": 1, \"b\": " in the 32nd, so the 33rd '{' is byte 201).
        { """{"version": 1, "version": "x"}""", "version appears more than once", 1, 27 },
        { string.Concat(Enumerable.Repeat("{\"a\": ", 31)) + "{\"b\": 1, \"b\": {}}" + new string('}', 31), "b appears more than once", 1, 201 },

        // Columns are bytes, not characters: the 5 is byte 54 and character 51, because é is 2 bytes and € is 3.
        { """{"version": 1, "settings": {"é€": 1}, "importer": 5}""", $"{ImporterRule}, found a number", 1, 54 },

        // The version is judged before the other properties, wherever it is; as a type error, even before the rest is read.
        { """{"importer": "A"}""", "version is missing", 1, 1 },
        { """{"importer": "A", "version": 0}""", "version 0 isn't a sidecar version; the first is 1", 1, 30 },
        { """{"version": "1", "importer": "A",}""", "version must be a whole number from 1 to 2147483647, found a string", 1, 13 },

        // Malformed JSON: the '}' after the trailing comma is the first byte of line 3.
        { "{\n  \"version\": 1,\n}", "malformed JSON", 3, 1 },

        // Nesting: the settings array opens at byte 28 of "{\"version\": 1, \"settings\": [[[...", and the 32nd '[' (depth
        // 33 with the root object) is byte 59.
        { "{\"version\": 1, \"settings\": " + new string('[', 32) + new string(']', 32) + "}", "the sidecar nests deeper than 32 objects or arrays", 1, 59 },

        // The root, the byte-order mark (U+FEFF encodes as EF BB BF) and the version's own rules.
        { "\n[1]", "the sidecar must be a JSON object", 2, 1 },
        { "\uFEFF{\"version\": 1}", "the sidecar starts with a UTF-8 byte-order mark", 1, 1 },
        { "{\"version\": \"1\"}", "version must be a whole number from 1 to 2147483647, found a string", 1, 13 },
        { "{\"version\": 0}", "version 0 isn't a sidecar version; the first is 1", 1, 13 },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Failure_DiagnosticPositionAndCode(string json, string message, int line, int column)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path, out ImportDiagnostic diagnostic);

        Assert.True(result.IsFailure, "Read succeeded.");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("BEC1002", diagnostic.Code);
        Assert.Equal(_path, diagnostic.File);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(line, diagnostic.Line);
        Assert.Equal(column, diagnostic.Column);
        Assert.Equal(-1, diagnostic.Offset);

        // The public error is the diagnostic as text, in the importer's own words.
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal($"{PathText}: {message} (line {line}, column {column})", result.Error.Message);
        Assert.DoesNotContain("BrutalEngine.", result.Error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(".NET", result.Error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Strings that JSON allows but that aren't text: an escaped lone surrogate, and a byte that is never UTF-8. The rows
    /// are encoded as Latin-1, so a ÿ is the byte FF. The columns are the names' own, or those of the values.
    /// </summary>
    [Theory]
    [InlineData("""{"version": 1, "\ud800": 1}""", NameNotText, 16)]
    [InlineData("""{"version": 1, "ÿ": 1}""", NameNotText, 16)]
    [InlineData("""{"version": 2, "\ud800": 1}""", NameNotText, 16)]
    [InlineData("""{"version": 1, "settings": {"\ud800": 1}}""", NameNotText, 29)]
    [InlineData("""{"version": 1, "settings": {"ÿ": 1}}""", NameNotText, 29)]
    [InlineData("""{"version": 1, "assets": [{"\udc00": 1}]}""", NameNotText, 28)]
    [InlineData("""{"version": 1, "settings": {"a": "\ud800"}}""", SettingsNotText, 34)]
    [InlineData("""{"version": 1, "settings": {"a": "ÿ"}}""", SettingsNotText, 34)]
    [InlineData("""{"version": 1, "settings": {"a": [{"b": "\udc00"}]}}""", SettingsNotText, 41)]
    [InlineData("""{"version": 1, "settings": {"a": {}, "b": "\ud800"}}""", SettingsNotText, 43)]
    [InlineData("""{"version": 1, "importer": "\ud800"}""", ImporterRule + FoundNotText, 28)]
    [InlineData("""{"version": 1, "importer": "ÿ"}""", ImporterRule + FoundNotText, 28)]
    [InlineData("""{"version": 1, "compression": "\ud800"}""", CompressionRule + FoundNotText, 31)]
    [InlineData("""{"version": 1, "compression": "ÿ"}""", CompressionRule + FoundNotText, 31)]
    [InlineData("""{"version": 1, "assets": [{"name": "", "id": "\ud800"}]}""", IdRule + FoundNotText, 46)]
    [InlineData("""{"version": 1, "assets": [{"name": "", "id": "ÿ"}]}""", IdRule + FoundNotText, 46)]
    [InlineData("""{"version": 1, "assets": [{"name": "", "kind": "\ud800"}]}""", KindRule + FoundNotText, 48)]
    [InlineData("""{"version": 1, "assets": [{"name": "", "kind": "ÿ"}]}""", KindRule + FoundNotText, 48)]
    [InlineData("""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {}, "assets": [{"name": "\ud800", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "kind": "TXTR"}]}""", NameRule + FoundNotText, 93)]
    [InlineData("""{"version": 1, "importer": "png", "settingsVersion": 1, "settings": {}, "assets": [{"name": "ÿ", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "kind": "TXTR"}]}""", NameRule + FoundNotText, 93)]
    public void Read_TextNotUnicode_InvalidDataAtTheToken(string json, string message, int column)
    {
        AssertFailure(Encoding.Latin1.GetBytes(json), $"{message} (line 1, column {column})");
    }

    /// <summary>A property name between its quotes in the file, and what a message shows of it: at most 64 bytes, then "...".</summary>
    public static TheoryData<string, string> QuotedNames => new()
    {
        { new string('n', 64), new string('n', 64) },
        { new string('n', 65), new string('n', 64) + "..." },
        { new string('n', 1000), new string('n', 64) + "..." },

        // An emoji is 4 bytes: whole when it ends at byte 64, left out when it starts at byte 63.
        { new string('n', 60) + "😀n", new string('n', 60) + "😀..." },
        { new string('n', 62) + "😀", new string('n', 62) + "..." },

        // Still escaped, so neither a line break nor an escape character reaches the message.
        { @"a\nb\u001b[31m", @"a\nb\u001b[31m" },

        // An empty name, which would leave a gap in the message.
        { "", "\"\"" },

        // The characters JSON allows raw that break a line or reorder the text around them: U+007F to U+009F, U+2028,
        // U+2029, U+202A to U+202E and U+2066 to U+2069, with the neighbours of each range kept.
        { "~\u007f\u0080\u0085\u009f\u00a0", "~\\u007F\\u0080\\u0085\\u009F\u00a0" },
        { "\u2027\u2028\u2029\u202a\u202c\u202e\u202f", "\u2027\\u2028\\u2029\\u202A\\u202C\\u202E\u202f" },
        { "\u2065\u2066\u2067\u2069\u206a", "\u2065\\u2066\\u2067\\u2069\u206a" },

        // The cut counts the 3 bytes the file has for U+202E, not the 6 characters the message shows.
        { new string('n', 61) + "\u202e", new string('n', 61) + "\\u202E" },
        { new string('n', 61) + "\u202en", new string('n', 61) + "\\u202E..." },
        { new string('n', 62) + "\u202e", new string('n', 62) + "..." },
    };

    [Theory]
    [MemberData(nameof(QuotedNames))]
    public void Failure_PropertyName_QuotedAsWrittenAndCut(string name, string quoted)
    {
        AssertFailure($$"""{"version": 1, "{{name}}": 1}""", $"{quoted}{UnknownProperty} (line 1, column 16)");

        // The repeated value is on line 3, after the name, its two quotes, a colon and a space.
        int column = Encoding.UTF8.GetByteCount(name) + 5;
        AssertFailure($"{{\"settings\": {{\n\"{name}\": 1,\n\"{name}\": 2}}}}", $"{quoted} appears more than once (line 3, column {column})");
    }

    [Fact]
    public void Failure_NewerVersion_IsUnsupportedWithItsOwnCode()
    {
        Result<AssetMeta> result = AssetMeta.Read("{\"version\": 2}"u8, _path, out ImportDiagnostic diagnostic);

        Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("BEC1006", diagnostic.Code);
        Assert.Equal(_path, diagnostic.File);
        Assert.Equal("version 2 is newer than this reader", diagnostic.Message);
        Assert.Equal((1, 13), (diagnostic.Line, diagnostic.Column));
        Assert.Equal($"{PathText}: version 2 is newer than this reader (line 1, column 13)", result.Error.Message);
    }

    [Fact]
    public void Failure_NewerVersion_ComesBeforeSettingsTextThatIsNotUnicode()
    {
        Result<AssetMeta> result = AssetMeta.Read("""{"settings": {"a": "\ud800"}, "version": 2}"""u8, _path);

        Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
    }

    [Fact]
    public void Failure_SizeLimit_HasNoPosition()
    {
        byte[] json = new byte[AssetMeta.MaxBytes + 1];
        json.AsSpan().Fill((byte)' ');

        Result<AssetMeta> result = AssetMeta.Read(json, _path, out ImportDiagnostic diagnostic);

        Assert.Equal("BEC1002", diagnostic.Code);
        Assert.Equal(_path, diagnostic.File);
        Assert.Equal("the sidecar is 1048577 bytes, more than the limit of 1048576 bytes", diagnostic.Message);
        Assert.Equal((0, 0, -1L), (diagnostic.Line, diagnostic.Column, diagnostic.Offset));
        Assert.Equal($"{PathText}: the sidecar is 1048577 bytes, more than the limit of 1048576 bytes", result.Error.Message);
    }

    [Fact]
    public void Success_DiagnosticIsDefault()
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(Sidecar()), _path, out ImportDiagnostic diagnostic);

        Assert.True(result.IsSuccess);
        Assert.Equal(default, diagnostic);
    }

    /// <summary>
    /// The coordinator's clarification on the issue: one literal message per source System.Text.Json used to word
    /// (an unknown property, a null where a value is required, malformed JSON), none naming a .NET type.
    /// </summary>
    [Theory]
    [InlineData("{\"version\": 1, \"importr\": \"a\"}", "importr isn't a sidecar property; the properties are version, importer, settingsVersion, settings, compression and assets (line 1, column 16)")]
    [InlineData("{\"version\": 1, \"assets\": [{\"name\": null, \"id\": \"7c9e6679-7425-40de-944b-e07fc1f90ae7\", \"kind\": \"TXTR\"}]}", "assets[0].name must be a string, found null (line 1, column 36)")]
    [InlineData("{\"version\": 1, \"importer\": null}", ImporterRule + ", found null (line 1, column 28)")]
    [InlineData("{\"version\": 1,}", "malformed JSON (line 1, column 15)")]
    public void Failure_MessageInOwnWords(string json, string message)
    {
        AssertFailure(json, message);
    }

    private static string Sidecar(
        bool version = true,
        string? importer = "\"png\"",
        string? settingsVersion = "1",
        string? settings = "{}",
        string? compression = null,
        string? assets = OneEntry)
    {
        List<string> lines = [];
        if (version)
        {
            lines.Add("  \"version\": 1");
        }

        Add(lines, "importer", importer);
        Add(lines, "settingsVersion", settingsVersion);
        Add(lines, "settings", settings);
        Add(lines, "compression", compression);
        Add(lines, "assets", assets);
        return "{\n" + string.Join(",\n", lines) + "\n}\n";

        static void Add(List<string> lines, string name, string? value)
        {
            if (value is not null)
            {
                lines.Add($"  \"{name}\": {value}");
            }
        }
    }

    private static string Quoted(string text) => "\"" + text + "\"";

    private static AssetMeta ReadSuccess(string json)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    /// <summary>Asserts an <see cref="ErrorKind.InvalidData"/> failure whose message is exactly the path, then <paramref name="message"/>.</summary>
    private static void AssertFailure(string json, string message) => AssertFailure(Encoding.UTF8.GetBytes(json), message);

    private static void AssertFailure(byte[] json, string message)
    {
        Result<AssetMeta> result = AssetMeta.Read(json, _path);

        Assert.True(result.IsFailure, "Read succeeded.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal($"{PathText}: {message}", result.Error.Message);
    }
}
