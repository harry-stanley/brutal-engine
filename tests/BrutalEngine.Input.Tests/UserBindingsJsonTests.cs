using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

// UserBindings.FromJson and ToJson: the user-bindings file of docs/design/input.md, section 5. Expected messages, lines and columns
// are written by hand from its documentation. Columns count bytes from 1.
public sealed class UserBindingsJsonTests
{
    private const int MaxBytes = 1024 * 1024;

    private const string Malformed = "malformed JSON, or nested deeper than 32 levels";
    private const string Shape = "a repeated property, or a value of the wrong type";
    private const string Newer = "written by a newer version of the game";
    private const string NameRule = "doesn't match [a-z0-9][a-z0-9._-]{0,63}";
    private const string PartRule = "expected Negative, Positive, Up, Down, Left, Right, X or Y";

    // The example of the design note.
    private const string Example = """
        {
          "version": 1,
          "map": "player",
          "overrides": [
            { "action": "jump", "binding": 0, "control": "key:Space" },
            { "action": "move", "binding": 0, "part": "Up", "control": "key:Up" },
            { "action": "fire", "binding": 1, "control": null }
          ]
        }
        """;

    // Everything a file can hold: every property, unknown ones, an unknown control and a part of each kind.
    private const string Odd = """
        {"note": [{"a": 1, "a": 2}], "overrides": [
          {"control": "key:Space", "binding": 0, "action": "jump", "since": "\ud800"},
          {"action": "move", "binding": 1, "part": "Left", "control": "mouse-wheel:Y+"},
          {"action": "fire", "binding": 2, "control": "midi:\u00e9\\7"},
          {"action": "look", "binding": -1, "part": "X", "control": null}
        ], "map": "player-1.a_b", "version": 1}
        """;

    private static readonly string[] _pieces = ["7", "é", "+", "'", "<", "\"", "\\", " ", "\n", "\0", "\u007f", "\u2028", "\U0001F600", "\uFEFF"];

    private static readonly InputControl[] _controls =
    [
        .. Enum.GetValues<Scancode>().Where(InputControl.IsKeyScancode).Select(InputControl.ForKey),
        .. Enum.GetValues<AxisComponent>().SelectMany(axis => (InputControl[])
        [
            InputControl.ForMouseDelta(axis), InputControl.ForMouseWheel(axis), InputControl.ForMousePosition(axis),
            InputControl.ForMouseWheelStep(axis, negative: false), InputControl.ForMouseWheelStep(axis, negative: true),
        ]),
    ];

    // Known controls of every kind, none included, and texts that no version knows: "midi:" and any of the pieces.
    private static readonly Gen<(InputControl Control, string? Unknown)> _control = Gen.OneOf(
        Gen.Const(default(InputControl)),
        Gen.Int[1, 5].Select(button => InputControl.ForMouseButton((MouseButton)button)),
        Gen.UInt[1, uint.MaxValue].Select(code => InputControl.ForKeycode(new Keycode(code))),
        Gen.UInt[0x21, 0x2FF].Select(code => InputControl.ForKeycode(new Keycode(code))),
        Gen.Int[0, _controls.Length - 1].Select(i => _controls[i])).Select(control => (control, (string?)null));

    private static readonly Gen<(InputControl Control, string? Unknown)> _unknown =
        Gen.Int[0, _pieces.Length - 1].Array[0, 6].Select(pieces =>
            (default(InputControl), (string?)("midi:" + string.Concat(pieces.Select(i => _pieces[i])))));

    private static readonly Gen<string> _name = Gen.Char["abz019._-"].Array[0, 63].Select(end => "a" + new string(end));

    private static readonly Gen<UserBindingsEntry> _entry = Gen.Select(
        _name,
        Gen.OneOf(Gen.Int, Gen.Int[0, 15]),
        Gen.Enum<CompositePart>(),
        Gen.OneOf(_control, _control, _unknown),
        (action, binding, part, control) => new UserBindingsEntry(new(action, binding, part, control.Control), control.Unknown));

    [Fact]
    public void Example_RoundTrips()
    {
        UserBindings bindings = AssertRead(Example);

        Assert.Equal("player", bindings.MapName);
        Assert.Equal(
            [
                new("jump", 0, CompositePart.None, InputControl.ForKey(Scancode.Space)),
                new("move", 0, CompositePart.Up, InputControl.ForKey(Scancode.Up)),
                new("fire", 1, CompositePart.None, default),
            ],
            bindings.Overrides);
        Assert.Equal(Example, Text(bindings));
        Assert.Equal(Encoding.UTF8.GetBytes(Example), bindings.ToJson());
        Assert.DoesNotContain((byte)'\r', bindings.ToJson());
    }

    [Fact]
    public void RandomBindings_RoundTrip() =>
        Gen.Select(_name, _entry.Array[0, 8]).Sample(
            (map, entries) =>
            {
                UserBindings bindings = new(map, entries);
                byte[] json = bindings.ToJson();

                UserBindings read = AssertRead(Encoding.UTF8.GetString(json));

                Assert.Equal(map, read.MapName);
                Assert.Equal(entries, read.Entries.ToArray());
                Assert.Equal(entries.Where(entry => entry.UnknownControl is null).Select(entry => entry.Override), read.Overrides);
                Assert.Equal(json, read.ToJson());
            },
            iter: 2000);

    [Fact]
    public void UnknownControls_KeepTheirPlacesAndTexts()
    {
        UserBindings bindings = AssertRead(Odd);

        Assert.Equal("jump 0 None key:Space, move 1 Left mouse-wheel:Y+, look -1 X none", Show(bindings));
        Assert.Equal(
            """
            {
              "version": 1,
              "map": "player-1.a_b",
              "overrides": [
                { "action": "jump", "binding": 0, "control": "key:Space" },
                { "action": "move", "binding": 1, "part": "Left", "control": "mouse-wheel:Y+" },
                { "action": "fire", "binding": 2, "control": "midi:é\\7" },
                { "action": "look", "binding": -1, "part": "X", "control": null }
              ]
            }
            """,
            Text(bindings));
    }

    [Fact]
    public void NoOverrides_WrittenAsAnEmptyList() =>
        Assert.Equal(
            "{\n  \"version\": 1,\n  \"map\": \"player\",\n  \"overrides\": []\n}",
            Text(AssertRead("""{"version": 1, "map": "player"}""")));

    // As the file has it, and as it is written. The last ones aren't controls: an entry keeps their text.
    [Theory]
    [InlineData("key:space", "key:Space")]
    [InlineData("keycode:é", "keycode:é")]
    [InlineData("""keycode:\u0027""", "keycode:'")]
    [InlineData("keycode:<", "keycode:<")]
    [InlineData("keycode:\\\"", "keycode:\\\"")]
    [InlineData("""keycode:\\""", """keycode:\\""")]
    [InlineData("keycode:\U0001F600", """keycode:\uD83D\uDE00""")]
    [InlineData("KEY:Space", "KEY:Space")]
    [InlineData("", "")]
    [InlineData("none", "none")]
    [InlineData("""\u0001\n\u2028&+""", """\u0001\n\u2028&+""")]
    public void ControlText_IsWrittenReadable(string text, string expected)
    {
        UserBindings bindings = AssertRead(InFile($$"""{"action": "jump", "binding": 0, "control": "{{text}}"}"""));

        Assert.Contains($"\"control\": \"{expected}\" }}\n", Text(bindings), StringComparison.Ordinal);
    }

    [Fact]
    public void ToJson_InAnyCulture()
    {
        // A culture whose minus isn't the one of JSON.
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
        try
        {
            Assert.Equal("\u22121", (-1).ToString(CultureInfo.CurrentCulture));
            Assert.Contains("\"binding\": -1,", Text(AssertRead(Odd)), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ToJson_OverTheReadLimit_OnlyWithLongUnknownControls()
    {
        // The longest known entries, and as many as a file takes.
        string control = Enum.GetValues<Scancode>().Where(InputControl.IsKeyScancode).Select(key => InputControl.ForKey(key).ToString())
            .Append("keycode:\U0001F600").MaxBy(text => text.Length)!;
        string entry = $$"""{"action": "{{new string('a', 64)}}", "binding": -2147483648, "part": "Negative", "control": "{{control}}"}""";
        byte[] known = AssertRead(InFile([.. Enumerable.Repeat(entry, 4096)])).ToJson();
        Assert.Equal(4096, UserBindings.FromJson(known).Value.Overrides.Count);

        // 4 bytes each in this file, and 12 when written.
        byte[] unknown = AssertRead(InFile(entry.Replace(control, string.Concat(Enumerable.Repeat("\U0001F600", 100_000))))).ToJson();
        Assert.Equal(
            FormattableString.Invariant($"user bindings JSON: {unknown.Length} bytes, expected at most 1048576"),
            UserBindings.FromJson(unknown).Error.Message);
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData("2", "version 2, " + Newer)]
    [InlineData("2147483647", "version 2147483647, " + Newer)]
    [InlineData("0", "version: expected 1")]
    [InlineData("-1", "version: expected 1")]
    [InlineData("1.0", "version: expected 1")]
    [InlineData("2147483648", "version: expected 1")]
    [InlineData("\"1\"", "version: expected 1")]
    [InlineData("null", "version: expected 1")]
    [InlineData("missing", "version: missing, expected 1")]
    public void Version_Rules(string version, string? error)
    {
        string property = version == "missing" ? "" : $", \"version\": {version}";
        if (error is null)
        {
            Assert.Equal("player", AssertRead($$"""{"map": "player"{{property}}}""").MapName);
            return;
        }

        // The version is judged before the rest of the file, whose types may have changed.
        ErrorKind kind = error.EndsWith(Newer, StringComparison.Ordinal) ? ErrorKind.Unsupported : ErrorKind.InvalidData;
        AssertRefused($$"""{"map": 5, "overrides": null{{property}}}""", error, kind);
        AssertRefused($$"""{"map": 5, "overrides": {"jump": [0]}{{property}}}""", error, kind);
    }

    // With `last`, the parser's position follows the error: just past the last occurrence of that text in the file.
    [Theory]
    [InlineData("", Malformed, "")]
    [InlineData("null", "null, expected an object")]
    [InlineData("[]", Shape, "[")]
    [InlineData("\"player\"", Shape, "\"player\"")]
    [InlineData("""{"version": 1, "map": "player"} x""", Malformed, "} ")]
    [InlineData("""{"version": 1, "map": "player",}""", Malformed, ",")]
    [InlineData("""{"version": 1, "map": "player" /* me */}""", Malformed, "\"player\" ")]
    [InlineData("""{"version": 1, "map": "player", "overrides": [{},]}""", "overrides: " + Malformed, "{},")]
    [InlineData("""{"version": 1, "map": "player", "overrides": [{"action": jump}]}""", "overrides: " + Malformed, "\"action\": ")]
    // Broken further on than a newer version.
    [InlineData("""{"version": 2, "map": "player"]""", Malformed, "\"player\"")]
    // After a byte-order mark, which isn't counted, and a second one.
    [InlineData("\uFEFF{\"version\": 1,}", Malformed, ",")]
    [InlineData("\uFEFF\uFEFF{\"version\": 1}", Malformed, "")]
    [InlineData("""{"version": 1}""", "map: missing")]
    [InlineData("""{"version": 1, "Map": "player"}""", "map: missing")]
    [InlineData("""{"version": 1, "map": null}""", "map: " + Shape, "null")]
    [InlineData("""{"version": 1, "map": 5}""", "map: " + Shape, "5")]
    [InlineData("""{"version": 1, "map": "\ud800"}""", "map: " + Shape, "\"\\ud800\"")]
    [InlineData("""{"version": 1, "map": "Player"}""", "map: 'Player' " + NameRule)]
    [InlineData("""{"version": 1, "map": ""}""", "map: '' " + NameRule)]
    [InlineData("""{"version": 1, "map": "player", "overrides": null}""", "overrides: " + Shape, "null")]
    [InlineData("""{"version": 1, "map": "player", "overrides": {"a": 1}}""", "overrides: " + Shape, "\"overrides\": {")]
    [InlineData("""{"version": 1, "map": "player", "overrides": 1}""", "overrides: " + Shape, "1")]
    // Twice, the second time with an escape in the name.
    [InlineData("""{"version": 1, "version": 1, "map": "player"}""", "version: " + Shape, "1")]
    [InlineData("""{"version": 1, "map": "player", "m\u0061p": "player"}""", "map: " + Shape, "\"player\"")]
    [InlineData("""{"version": 1, "map": "player", "overrides": [], "overrides": []}""", "overrides: " + Shape, "\"overrides\": []")]
    // A property's name that isn't text.
    [InlineData("""{"version": 1, "map": "player", "\ud800": 1}""", Shape, "\"\\ud800\":")]
    public void BrokenFile_IsRefused(string json, string error, string? last = null) =>
        AssertRefused(json, error + (last is null ? "" : PositionAfter(json, last)));

    // As BrokenFile_IsRefused, for the second entry of a file.
    [Theory]
    [InlineData("null", ": unexpected null")]
    [InlineData("[]", ": " + Shape, "[")]
    [InlineData("""{"binding": 0, "control": null}""", ".action: missing")]
    [InlineData("""{"Action": "jump", "binding": 0, "control": null}""", ".action: missing")]
    [InlineData("""{"action": "jump", "control": null}""", ".binding: missing or null, expected a whole number")]
    [InlineData("""{"action": "jump", "binding": null, "control": null}""", ".binding: missing or null, expected a whole number")]
    [InlineData("""{"action": "jump", "binding": 0}""", ".control: missing, expected a control or null")]
    [InlineData("""{"action": null, "binding": 0, "control": null}""", ".action: " + Shape, "\"action\": null")]
    [InlineData("""{"action": 5, "binding": 0, "control": null}""", ".action: " + Shape, "5")]
    [InlineData("""{"action": "\udc00", "binding": 0, "control": null}""", ".action: " + Shape, "\"\\udc00\"")]
    [InlineData("""{"action": "Jump", "binding": 0, "control": null}""", ".action: 'Jump' " + NameRule)]
    [InlineData("""{"action": "", "binding": 0, "control": null}""", ".action: '' " + NameRule)]
    [InlineData("""{"action": "a\n", "binding": 0, "control": null}""", ".action: 'a\\u000A' " + NameRule)]
    [InlineData("""{"action": "jump", "binding": 1.0, "control": null}""", ".binding: " + Shape, "1.0")]
    [InlineData("""{"action": "jump", "binding": "1", "control": null}""", ".binding: " + Shape, "\"1\"")]
    [InlineData("""{"action": "jump", "binding": 2147483648, "control": null}""", ".binding: " + Shape, "2147483648")]
    [InlineData("""{"action": "jump", "binding": 0, "part": null, "control": null}""", ".part: " + Shape, "\"part\": null")]
    [InlineData("""{"action": "jump", "binding": 0, "part": 3, "control": null}""", ".part: " + Shape, "3")]
    [InlineData("""{"action": "jump", "binding": 0, "part": "", "control": null}""", ".part: '', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "up", "control": null}""", ".part: 'up', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "None", "control": null}""", ".part: 'None', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "Top", "control": null}""", ".part: 'Top', " + PartRule)]
    // What Enum.TryParse takes for a part.
    [InlineData("""{"action": "jump", "binding": 0, "part": "3", "control": null}""", ".part: '3', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "9", "control": null}""", ".part: '9', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "Up ", "control": null}""", ".part: 'Up ', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "part": "Up,Up", "control": null}""", ".part: 'Up,Up', " + PartRule)]
    [InlineData("""{"action": "jump", "binding": 0, "control": 5}""", ".control: " + Shape, "5")]
    [InlineData("""{"action": "jump", "binding": 0, "control": {}}""", ".control: " + Shape, "\"control\": {")]
    [InlineData("""{"action": "jump", "binding": 0, "control": "\ud800"}""", ".control: " + Shape, "\"\\ud800\"")]
    [InlineData("""{"action": "jump", "binding": 0, "control": null, "\ud800": 1}""", ": " + Shape, "\"\\ud800\":")]
    // Twice.
    [InlineData("""{"action": "jump", "\u0061ction": "fire", "binding": 0, "control": null}""", ".action: " + Shape, "\"fire\"")]
    [InlineData("""{"action": "jump", "binding": 0, "binding": 7, "control": null}""", ".binding: " + Shape, "7")]
    [InlineData("""{"action": "jump", "binding": 0, "part": "Up", "part": "X", "control": null}""", ".part: " + Shape, "\"X\"")]
    [InlineData("""{"action": "jump", "binding": 0, "control": null, "control": "key:A"}""", ".control: " + Shape, "\"key:A\"")]
    public void BrokenEntry_IsRefused(string entry, string error, string? last = null)
    {
        string json = InFile("""{"action": "ok", "binding": 0, "control": null}""", entry);

        AssertRefused(json, "overrides[1]" + error + (last is null ? "" : PositionAfter(json, last)));
    }

    [Theory]
    // The first problem in the order of the file, with the map's name before the entries wherever it is.
    [InlineData("""{"version": 1, "overrides": [{}], "map": "Player"}""", "map: 'Player' " + NameRule)]
    [InlineData("""{"version": 1, "map": "player", "overrides": [{"action": "A"}, {}]}""", "overrides[0].action: 'A' " + NameRule)]
    // Types before names.
    [InlineData("""{"version": 1, "map": "Player", "overrides": [{"action": 5}]}""", "overrides[0].action: " + Shape, "5")]
    public void SeveralProblems_TheFirstIsReported(string json, string error, string? last = null) =>
        BrokenFile_IsRefused(json, error, last);

    // A text from the file at the limit of 128 characters, past it, and in the path of malformed JSON.
    [Theory]
    [InlineData("""{"version": 1, "map": "TEXT"}""", 128, "map: 'TEXT' " + NameRule)]
    [InlineData("""{"version": 1, "map": "TEXT"}""", 129, "map: 'TEXT...' " + NameRule)]
    [InlineData("""{"version": 1, "map": "TEXT"}""", 100_000, "map: 'TEXT...' " + NameRule)]
    [InlineData("""{"version": 1, "map": "a", "overrides": [{"action": "TEXT"}]}""", 129, "overrides[0].action: 'TEXT...' " + NameRule)]
    [InlineData(
        """{"version": 1, "map": "a", "overrides": [{"action": "a", "binding": 0, "part": "TEXT"}]}""",
        129,
        "overrides[0].part: 'TEXT...', " + PartRule)]
    [InlineData("""{"version": 1, "TEXT": x}""", 100_000, "TEXT...: " + Malformed, "\": ")]
    public void HostileText_IsCut(string json, int length, string error, string? last = null)
    {
        string file = json.Replace("TEXT", string.Concat(Enumerable.Repeat("\\u0001", length)));
        string shown = error.Replace("TEXT", string.Concat(Enumerable.Repeat("\\u0001", 128)));

        AssertRefused(file, shown + (last is null ? "" : PositionAfter(file, last)));
    }

    [Theory]
    [InlineData("""{"version": 1, "map": "player"}""", "")]
    [InlineData("""{"version": 1, "map": "player", "overrides": []}""", "")]
    [InlineData("\uFEFF{\"version\": 1, \"map\": \"player\"}", "")]
    // Properties the format doesn't have, twice as well, whatever is in them.
    [InlineData("""{"x": {"y": [1, 2]}, "x": "\ud800", "version": 1, "Map": 5, "map": "player"}""", "")]
    [InlineData("""{"action": "jump", "x": 1, "binding": 0, "x": {"control": 5}, "Part": "Up", "control": "key:A"}""", "jump 0 None key:A")]
    // Places no map has, and one place twice.
    [InlineData("""{"action": "jump", "binding": -1, "control": null}""", "jump -1 None none")]
    [InlineData("""{"action": "jump", "binding": 2147483647, "control": null}""", "jump 2147483647 None none")]
    [InlineData("""{"action": "jump", "binding": 16, "part": "Y", "control": "key:A"}""", "jump 16 Y key:A")]
    [InlineData(
        """{"action": "jump", "binding": 0, "control": "key:A"}, {"action": "jump", "binding": 0, "control": "key:B"}""",
        "jump 0 None key:A, jump 0 None key:B")]
    // Controls that this version doesn't know, alone and between others.
    [InlineData("""{"action": "jump", "binding": 0, "control": "midi:7"}""", "")]
    [InlineData("""{"action": "jump", "binding": 0, "control": ""}""", "")]
    [InlineData("""{"action": "jump", "binding": 0, "control": "none"}""", "")]
    [InlineData(
        """{"action": "a", "binding": 0, "control": null}, {"action": "b", "binding": 0, "control": "key:Nope"}, {"action": "c", "binding": 0, "control": "key:C"}""",
        "a 0 None none, c 0 None key:C")]
    // A control in another spelling.
    [InlineData("""{"action": "jump", "binding": 0, "control": "keycode:A"}""", "jump 0 None keycode:a")]
    public void OddFile_IsRead(string json, string overrides)
    {
        UserBindings bindings = AssertRead(json.Contains("version", StringComparison.Ordinal) ? json : InFile(json));

        Assert.Equal("player", bindings.MapName);
        Assert.Equal(overrides, Show(bindings));
    }

    [Fact]
    public void NameWithBytesThatAreNotUtf8_IsDropped() =>
        Assert.Equal("jump 0 None none", Show(UserBindings.FromJson(Encoding.Latin1.GetBytes(
            """{"ÿ": 1, "version": 1, "map": "player", "overrides": [{"ÿ": 1, "action": "jump", "binding": 0, "control": null}]}""")).Value));

    [Fact]
    public void Parts_ByTheirNames()
    {
        CompositePart[] parts = [.. Enum.GetValues<CompositePart>().Except([CompositePart.None])];

        UserBindings bindings = AssertRead(InFile([.. parts.Select(part => $$"""{"action": "a", "binding": 0, "part": "{{part}}", "control": null}""")]));

        Assert.Equal(8, parts.Length);
        Assert.Equal(parts, bindings.Overrides.Select(item => item.Part));
    }

    [Theory]
    [InlineData("bytes", MaxBytes, null)]
    [InlineData("bytes", MaxBytes + 1, "1048577 bytes, expected at most 1048576")]
    // The byte-order mark counts.
    [InlineData("bytes after a mark", MaxBytes, null)]
    [InlineData("bytes after a mark", MaxBytes + 1, "1048577 bytes, expected at most 1048576")]
    // Not JSON, so nothing was parsed.
    [InlineData("bytes of nothing", MaxBytes, Malformed + " (line 1, column 1)")]
    [InlineData("bytes of nothing", MaxBytes + 1, "1048577 bytes, expected at most 1048576")]
    [InlineData("overrides", 4096, null)]
    [InlineData("overrides", 4097, "4097 overrides, expected at most 4096")]
    [InlineData("unknown controls", 4096, null)]
    [InlineData("unknown controls", 4097, "4097 overrides, expected at most 4096")]
    // Before what is wrong with the entries or beside them, and after the version.
    [InlineData("nulls", 4097, "4097 overrides, expected at most 4096")]
    [InlineData("overrides of a newer version", 4097, "version 2, " + Newer)]
    [InlineData("levels", 32, null)]
    [InlineData("levels", 33, "x: " + Malformed + " (line 1, column 69)")]
    [InlineData("characters of a name", 64, null)]
    [InlineData("characters of a name", 65, "map: 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa' " + NameRule)]
    public void Limits(string what, int count, string? error)
    {
        string json = what switch
        {
            "bytes" => Example.PadRight(count),
            "bytes after a mark" => "\uFEFF" + Example.PadRight(count - 3),
            "bytes of nothing" => new string('x', count),
            "unknown controls" => InFile([.. Enumerable.Repeat("""{"action": "a", "binding": 0, "control": "midi:7"}""", count)]),
            "nulls" => InFile([.. Enumerable.Repeat("null", count)]).Replace("\"player\"", "5"),
            "levels" => $$"""{"version": 1, "map": "player", "x": {{new string('[', count - 1)}}{{new string(']', count - 1)}}}""",
            "characters of a name" => $$"""{"version": 1, "map": "{{new string('a', count)}}"}""",
            _ => InFile([.. Enumerable.Repeat("""{"action": "a", "binding": 0, "control": null}""", count)]),
        };
        if (what == "overrides of a newer version")
        {
            json = json.Replace("\"version\": 1", "\"version\": 2");
        }

        if (error is null)
        {
            Assert.Equal(what == "overrides" ? count : what.StartsWith("bytes", StringComparison.Ordinal) ? 3 : 0, AssertRead(json).Overrides.Count);
        }
        else
        {
            AssertRefused(json, error, error.EndsWith(Newer, StringComparison.Ordinal) ? ErrorKind.Unsupported : ErrorKind.InvalidData);
        }
    }

    [Fact]
    public void TooManyOverrides_RefusedBeforeTheyAreObjects()
    {
        // The most entries that fit in a file.
        byte[] json = Encoding.UTF8.GetBytes(InFile([.. Enumerable.Repeat("{}", 340_000)]).Replace(", ", ","));
        Assert.InRange(json.Length, 1_000_000, MaxBytes);
        _ = UserBindings.FromJson(json);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<UserBindings> result = UserBindings.FromJson(json);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("user bindings JSON: 340000 overrides, expected at most 4096", result.Error.Message);
        Assert.InRange(allocated, 0, 10_000);
    }

    // Whatever is read is also written, as something that reads the same.
    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[] valid = Encoding.UTF8.GetBytes(Odd);
        byte[][] inserts = [.. ((string[])
        [
            "\\ud800", "\\u0001", "\"", "null", "{", "}", "[", "]", ",", ":", "\"control\": ", "\"map\": \"A\", ", "e9", "-", "9", "\uFEFF",
        ]).Select(Encoding.UTF8.GetBytes)];
        Dictionary<string, int> outcomes = new() { ["read"] = 0, [Malformed] = 0, [Shape] = 0, ["other"] = 0 };
        Random random = new(981);

        for (int run = 0; run < 20_000; run++)
        {
            // Every tenth run random bytes, the others one to three changes to a file that holds everything.
            List<byte> json = [.. valid];
            if (run % 10 == 0)
            {
                byte[] noise = new byte[random.Next(64)];
                random.NextBytes(noise);
                json = [.. noise];
            }

            for (int edits = run % 10 == 0 ? 0 : random.Next(1, 4); edits > 0; edits--)
            {
                int at = random.Next(json.Count);
                switch (random.Next(3))
                {
                    case 0:
                        json[at] = (byte)random.Next(256);
                        break;
                    case 1:
                        json.InsertRange(at, inserts[random.Next(inserts.Length)]);
                        break;
                    default:
                        json.RemoveRange(at, Math.Min(random.Next(1, 13), json.Count - at));
                        break;
                }
            }

            Result<UserBindings> result = UserBindings.FromJson(json.ToArray());

            string message = result.IsSuccess ? "" : result.Error.Message;
            string outcome = result.IsSuccess ? "read" : outcomes.Keys.FirstOrDefault(key => message.Contains(key, StringComparison.Ordinal), "other");
            outcomes[outcome]++;
            Assert.True(result.IsSuccess || result.Error.Kind is ErrorKind.InvalidData or ErrorKind.Unsupported, message);
            Assert.True(message.Length < 1024 && !message.Any(char.IsControl), message);
            if (result.IsSuccess)
            {
                byte[] written = result.Value.ToJson();
                Assert.Equal(written, UserBindings.FromJson(written).Value.ToJson());
            }
        }

        // Every stage was reached, or the changes prove little.
        Assert.All(outcomes, outcome => Assert.True(outcome.Value >= 100, $"{outcome.Key}: {outcome.Value} runs"));
    }

    private static string InFile(params string[] entries) =>
        $$"""{"version": 1, "map": "player", "overrides": [{{string.Join(", ", entries)}}]}""";

    // The position just past the last occurrence of the text, on the one line of the file.
    private static string PositionAfter(string json, string last)
    {
        string read = json.StartsWith('\uFEFF') ? json[1..] : json;
        int column = last.Length == 0 ? 1 : read.LastIndexOf(last, StringComparison.Ordinal) + last.Length + 1;
        return FormattableString.Invariant($" (line 1, column {column})");
    }

    private static string Text(UserBindings bindings) => Encoding.UTF8.GetString(bindings.ToJson());

    private static string Show(UserBindings bindings) =>
        string.Join(", ", bindings.Overrides.Select(item => FormattableString.Invariant($"{item.Action} {item.Binding} {item.Part} {item.Control}")));

    internal static UserBindings AssertRead(string json)
    {
        Result<UserBindings> result = UserBindings.FromJson(Encoding.UTF8.GetBytes(json));
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void AssertRefused(string json, string error, ErrorKind kind = ErrorKind.InvalidData)
    {
        Result<UserBindings> result = UserBindings.FromJson(Encoding.UTF8.GetBytes(json));
        Assert.True(result.IsFailure, $"The file was read, expected: {error}");
        Assert.Equal("user bindings JSON: " + error, result.Error.Message);
        Assert.Equal(kind, result.Error.Kind);
        Assert.True(result.Error.Message.Length < 1024, $"{result.Error.Message.Length} characters");
    }
}
