using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Importers.Meta;
using BrutalEngine.Platform.Vfs;
using Xunit;

namespace BrutalEngine.Importers.Tests.Meta;

/// <summary>
/// <see cref="AssetMeta.Read(ReadOnlySpan{byte}, VfsPath)"/>'s rules for the <c>assets</c> list (docs/design/asset-pipeline.md
/// section 1): the count, the main entry, and the names and their order.
/// </summary>
/// <remarks>
/// Expected positions are counted by hand. <c>Sidecar</c> puts entry i alone on line i + 2, from column 1, and
/// <c>Entry</c> writes <c>{"name": "a", "id": "...", "kind": "TXTR"}</c>: the name's value is at column 10, the
/// id's at column 20 plus the name's length, and the kind's 48 columns after the id's.
/// </remarks>
public sealed class AssetMetaEntryTests
{
    private const string PathText = "res://hero.png.meta";

    private const string CountRule = "assets must have 1 to 1024 entries";

    private const string MainRule = "assets[0].name must be \"\": the first entry is the main asset";

    // What follows "assets[i].name" when a later entry's name breaks the grammar.
    private const string NameRule =
        " must be an asset name: a lower-case ASCII letter or digit, then at most 63 lower-case ASCII letters, digits, '.', '_' or '-'";

    private const string IdRule =
        " must be an asset id: 32 hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero";

    private const string KindRule = " must be an asset kind: four ASCII letters or digits";

    private const string Letters64 = "abcdefghijklmnopqrstuvwxyz0123456789abcdefghijklmnopqrstuvwxyz01";

    private static readonly VfsPath _path = VfsPath.Parse(PathText);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1024)]
    public void EntryCount_Limits(int count)
    {
        AssetMeta meta = ReadSuccess(Sidecar([.. Entries(count)]));

        Assert.Equal(count, meta.Assets.Count);
        Assert.Equal(AssetId.Parse(IdText(count - 1)), meta.Assets[count - 1].Id);
    }

    [Fact]
    public void EntryCount_Limits_NoneRefused()
    {
        // The '[' is byte 83 of the first line.
        AssertFailure(Sidecar(), CountRule + ", found none", 1, 83);
    }

    [Theory]
    [InlineData(1025)]
    [InlineData(1026)]
    [InlineData(3000)]
    public void EntryCount_Limits_MoreRefusedAtTheFirstEntryAbove(int count)
    {
        // Entry 1024, the 1,025th, is on line 1026.
        AssertFailure(Sidecar([.. Entries(count)]), CountRule + ", found more", 1026, 1);
    }

    [Fact]
    public void EntryCount_CheckedAfterTheEntriesBeforeAndBeforeTheOneAbove()
    {
        // The 1,025th entry isn't looked at: it would be refused for not being an object.
        AssertFailure(Sidecar([.. Entries(1024), "5"]), CountRule + ", found more", 1026, 1);

        // The 1,024th is: entry 1023, on line 1025, is refused before the entry above the limit is reached.
        AssertFailure(Sidecar([.. Entries(1023), "5", "5"]), "assets[1023] must be an object, found a number", 1025, 1);
    }

    [Theory]
    [InlineData("a", MainRule, 2)]
    [InlineData("A", MainRule, 2)]
    [InlineData("a,", MainRule, 2)]
    [InlineData(",", "assets[1].name" + NameRule, 3)]
    [InlineData(",a,", "assets[2].name" + NameRule, 4)]
    public void MainEntry_Rules(string names, string message, int line)
    {
        // The names are split at the commas, so "" is one empty name and "," is two.
        AssertFailure(SidecarOf(names), message, line, 10);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("z")]
    [InlineData("0")]
    [InlineData("9")]
    [InlineData("a.")]
    [InlineData("a_")]
    [InlineData("a-")]
    [InlineData("0az9.__--..z")]
    [InlineData(Letters64)]
    public void Name_Grammar(string name)
    {
        AssetMeta meta = ReadSuccess(SidecarOf("," + name));

        Assert.Equal(["", name], meta.Assets.Select(entry => entry.Name));
    }

    [Theory]
    [InlineData(Letters64 + "2")]
    [InlineData("A")]
    [InlineData("aB")]
    [InlineData("Z9")]
    [InlineData(".a")]
    [InlineData("_a")]
    [InlineData("-a")]
    [InlineData(" ")]
    [InlineData(" a")]
    [InlineData("a b")]
    [InlineData("a ")]
    [InlineData("a\\n")]
    [InlineData("a/b")]
    [InlineData("a:")]
    [InlineData("a`")]
    [InlineData("a{")]
    [InlineData("/a")]
    [InlineData(":a")]
    [InlineData("`a")]
    [InlineData("{a")]
    [InlineData("\u00e9")]
    [InlineData("a\u00e9")]
    [InlineData("a\u0663")]
    public void Name_Grammar_Refused(string name)
    {
        AssertFailure(SidecarOf("," + name), "assets[1].name" + NameRule, 3, 10);
    }

    [Theory]
    [InlineData("a,b")]
    [InlineData("0,9,a,z")]
    [InlineData("a,a-,a.,a0,a_,aa")]
    [InlineData("a-b,a.b,a_b")]
    [InlineData("page-0,page-1,page-10,page-2")]
    public void Names_OrdinalOrder(string names)
    {
        AssetMeta meta = ReadSuccess(SidecarOf("," + names));

        Assert.Equal(names.Split(','), meta.Assets.Skip(1).Select(entry => entry.Name));
    }

    // Each row's last name is the bad one. The one it is compared with is the previous entry's.
    [Theory]
    [InlineData("b,a", "assets[2].name must be after \"b\", the name of assets[1], in ordinal order")]
    [InlineData("a.b,a-b", "assets[2].name must be after \"a.b\", the name of assets[1], in ordinal order")]
    [InlineData("a_b,a-b", "assets[2].name must be after \"a_b\", the name of assets[1], in ordinal order")]
    [InlineData("page-2,page-10", "assets[2].name must be after \"page-2\", the name of assets[1], in ordinal order")]
    [InlineData("aa,a", "assets[2].name must be after \"aa\", the name of assets[1], in ordinal order")]
    [InlineData("a,c,b", "assets[3].name must be after \"c\", the name of assets[2], in ordinal order")]
    [InlineData("a,b,a", "assets[3].name must be after \"b\", the name of assets[2], in ordinal order")]
    [InlineData("a,a", "assets[2].name must be unique, but \"a\" is a duplicate name: assets[1] has it")]
    [InlineData("a,b,b", "assets[3].name must be unique, but \"b\" is a duplicate name: assets[2] has it")]
    [InlineData("a,\\u0061", "assets[2].name must be unique, but \"a\" is a duplicate name: assets[1] has it")]
    public void Names_OrdinalOrder_Refused(string names, string message)
    {
        AssertFailure(SidecarOf("," + names), message, names.Split(',').Length + 2, 10);
    }

    [Fact]
    public void NoteExample_Passes()
    {
        AssetMeta meta = ReadSuccess(AssetMetaReadTests.NoteExample);

        Assert.Equal(["", "page-0"], meta.Assets.Select(entry => entry.Name));
        Assert.Equal(["ATLS", "TXTR"], meta.Assets.Select(entry => entry.Kind.ToString()));
    }

    /// <summary>One row per rule, broken in an entry after the main one where the rule allows it: the bad entry, the message, and the column.</summary>
    public static TheoryData<string, string, int> Failures => new()
    {
        { "null", "assets[2] must be an object, found null", 1 },
        { """{"name": 5}""", "assets[2].name must be a string, found a number", 10 },
        { """{"name": ""}""", "assets[2].name" + NameRule, 10 },
        { """{"name": "B"}""", "assets[2].name" + NameRule, 10 },
        { """{"name": "a"}""", "assets[2].name must be after \"b\", the name of assets[1], in ordinal order", 10 },
        { """{"name": "b"}""", "assets[2].name must be unique, but \"b\" is a duplicate name: assets[1] has it", 10 },
        { """{"id": "nope"}""", "assets[2].id" + IdRule, 8 },
        { """{"id": null}""", "assets[2].id" + IdRule + ", found null", 8 },
        { """{"kind": "TXT"}""", "assets[2].kind" + KindRule, 10 },
        { """{}""", "assets[2].name is missing", 1 },
        { """{"name": "c", "kind": "TXTR"}""", "assets[2].id is missing", 1 },
        { """{"name": "c", "id": "00000000-0000-0000-0000-000000000003"}""", "assets[2].kind is missing", 1 },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public void Failure_DiagnosticNamesEntry(string entry, string message, int column)
    {
        AssertFailure(Sidecar(Entry("", 0), Entry("b", 1), entry), message, 4, column);
    }

    /// <summary>
    /// Entries that break two rules: the first in document order is reported, one entry whole before the next, and a
    /// missing property only after the entry's others.
    /// </summary>
    public static TheoryData<string[], string, int, int> TwoProblems => new()
    {
        // Inside one entry, in either order of its properties.
        { [Entry("", 0), """{"kind": "TXT", "name": "B"}"""], "assets[1].kind" + KindRule, 3, 10 },
        { [Entry("", 0), """{"name": "B", "kind": "TXT"}"""], "assets[1].name" + NameRule, 3, 10 },

        // The grammar comes before the order: "A" is before "b", and refused for its letter.
        { [Entry("", 0), Entry("b", 1), Entry("A", 2)], "assets[2].name" + NameRule, 4, 10 },

        // Across entries: a missing property before a later entry's name.
        { [Entry("", 0), """{"name": "b"}""", Entry("a", 2)], "assets[1].id is missing", 3, 1 },
        { [Entry("", 0), Entry("b", 1), Entry("a", 0)], "assets[2].name must be after \"b\", the name of assets[1], in ordinal order", 4, 10 },
        { [Entry("a", 0), "null"], MainRule, 2, 10 },
    };

    [Theory]
    [MemberData(nameof(TwoProblems))]
    public void TwoProblems_TheFirstInDocumentOrderIsReported(string[] entries, string message, int line, int column)
    {
        AssertFailure(Sidecar(entries), message, line, column);
    }

    [Fact]
    public void Entries_CheckedInTheirPlaceAmongTheProperties()
    {
        // An empty list is refused before the properties after it and the missing ones, but after a bad one before it.
        AssertFailure("""{"version": 1, "assets": [], "importer": "A"}""", CountRule + ", found none", 1, 26);
        AssertFailure("""{"version": 1, "settings": 1, "assets": []}""", "settings must be an object, found a number", 1, 28);
    }

    [Theory]
    [InlineData(1024, "assets[1].name" + NameRule)]
    [InlineData(1025, "a string is 1025 bytes, more than the limit of 1024 bytes")]
    public void NameLength_AboveTheStringLimit_RefusedAsAString(int length, string message)
    {
        AssertFailure(SidecarOf("," + new string('a', length)), message, 3, 10);
    }

    private static string Sidecar(params string[] entries) =>
        "{\"version\": 1, \"importer\": \"png\", \"settingsVersion\": 1, \"settings\": {}, \"assets\": [\n" + string.Join(",\n", entries) + "\n]}\n";

    /// <summary>A sidecar with one valid entry per name in <paramref name="names"/>, which commas separate.</summary>
    private static string SidecarOf(string names) => Sidecar([.. names.Split(',').Select((name, index) => Entry(name, index))]);

    /// <summary><paramref name="count"/> valid entries: "", then n0001, n0002 and so on.</summary>
    private static IEnumerable<string> Entries(int count) =>
        Enumerable.Range(0, count).Select(index => Entry(index == 0 ? "" : "n" + index.ToString("D4", CultureInfo.InvariantCulture), index));

    private static string Entry(string name, int index, string kind = "\"TXTR\"") => Entry(name, IdText(index), kind);

    private static string Entry(string name, string id, string kind = "\"TXTR\"") => $"{{\"name\": \"{name}\", \"id\": \"{id}\", \"kind\": {kind}}}";

    /// <summary>The id of entry <paramref name="index"/>: <paramref name="index"/> + 1 in its last digits.</summary>
    private static string IdText(int index) => "00000000-0000-0000-0000-" + (index + 1).ToString("x12", CultureInfo.InvariantCulture);

    private static AssetMeta ReadSuccess(string json)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    /// <summary>Asserts a <c>BEC1002</c> failure with exactly this message and position, as a diagnostic and as the public error.</summary>
    private static void AssertFailure(string json, string message, int line, int column)
    {
        Result<AssetMeta> result = AssetMeta.Read(Encoding.UTF8.GetBytes(json), _path, out ImportDiagnostic diagnostic);

        Assert.True(result.IsFailure, "Read succeeded.");
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal((line, column), (diagnostic.Line, diagnostic.Column));
        Assert.Equal((DiagnosticSeverity.Error, "BEC1002", _path), (diagnostic.Severity, diagnostic.Code, diagnostic.File));
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal($"{PathText}: {message} (line {line}, column {column})", result.Error.Message);
    }
}
