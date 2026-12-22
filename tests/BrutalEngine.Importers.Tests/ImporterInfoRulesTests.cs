using System;
using System.Linq;
using BrutalEngine.Assets;
using Xunit;

namespace BrutalEngine.Importers.Tests;

/// <summary>The rules an importer's declaration follows (docs/design/asset-pipeline.md, section 2).</summary>
public sealed class ImporterInfoRulesTests
{
    private const string IdRule =
        "Id must be an importer id: a lower-case ASCII letter, then at most 31 lower-case ASCII letters, digits or '-'";

    private const string FormRule =
        " must be an extension: 2 to 32 characters, one or more parts of '.' followed by lower-case ASCII letters, digits, '_' or '-'";

    private const string MetaRule = " must not end in .meta, the extension of sidecars";

    private const string FingerprintRule = "Fingerprint must be text of at most 256 characters, none of them a control character";

    /// <summary>A change to a valid declaration, and the rule it then breaks: null for a value just inside a bound.</summary>
    public static TheoryData<Func<ImporterInfo, ImporterInfo>, string?> Rules => new()
    {
        { info => info, null },
        { info => info with { Id = null! }, IdRule },
        { info => info with { Id = "" }, IdRule },
        { info => info with { Id = "a" }, null },
        { info => info with { Id = "a" + new string('-', 31) }, null },
        { info => info with { Id = "a" + new string('-', 32) }, IdRule },
        { info => info with { Id = "Image" }, IdRule },
        { info => info with { Id = "9patch" }, IdRule },
        { info => info with { Id = "image\n" }, IdRule },
        { info => info with { Id = "a\u0663" }, IdRule }, // An Arabic digit: char.IsDigit is true for it.
        { info => info with { Version = 0 }, "Version must be at least 1, but it is 0" },
        { info => info with { Version = -1 }, "Version must be at least 1, but it is -1" },
        { info => info with { Version = 1 }, null },
        { info => info with { SettingsVersion = 0 }, "SettingsVersion must be at least 1, but it is 0" },
        { info => info with { SettingsVersion = 1 }, null },
        { info => info with { Extensions = null! }, "Extensions must have 1 to 32 entries, found 0" },
        { info => info with { Extensions = [] }, "Extensions must have 1 to 32 entries, found 0" },
        { info => info with { Extensions = Extensions(1) }, null },
        { info => info with { Extensions = Extensions(32) }, null },
        { info => info with { Extensions = Extensions(33) }, "Extensions must have 1 to 32 entries, found 33" },
        { info => info with { Extensions = [".png"] }, null },
        { info => info with { Extensions = [".atlas.json"] }, null },
        { info => info with { Extensions = [".a", ".0", "._-", ".z.9"] }, null },
        { info => info with { Extensions = ["." + new string('a', 31)] }, null },
        { info => info with { Extensions = ["." + new string('a', 32)] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [null!] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [""] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = ["png"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = ["."] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".PNG"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = ["..png"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".a..b"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".a."] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".a/b"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".é"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".\u0663"] }, "Extensions[0]" + FormRule },
        { info => info with { Extensions = [".png", ".a b"] }, "Extensions[1]" + FormRule },
        { info => info with { Extensions = [".meta"] }, "Extensions[0]" + MetaRule },
        { info => info with { Extensions = [".png", ".x.meta"] }, "Extensions[1]" + MetaRule },
        { info => info with { Extensions = [".xmeta", ".meta.json"] }, null },
        { info => info with { Extensions = [".a", ".b", ".a"] }, "Extensions[2] must be unique, but Extensions[0] is the same" },
        { info => info with { Extensions = [".a", ".b", ".b"] }, "Extensions[2] must be unique, but Extensions[1] is the same" },
        { info => info with { MainKind = default }, "MainKind must be an asset kind, not default" },
        { info => info with { Fingerprint = "" }, null },
        { info => info with { Fingerprint = new string('é', 256) }, null },
        { info => info with { Fingerprint = null! }, FingerprintRule },
        { info => info with { Fingerprint = new string('f', 257) }, FingerprintRule },
        { info => info with { Fingerprint = "slang 2026.5\n" }, FingerprintRule },
        { info => info with { Fingerprint = "\u0085slang" }, FingerprintRule },
        { info => info with { Fingerprint = "slang\t2026.5" }, FingerprintRule },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void EachRule_BothSides(Func<ImporterInfo, ImporterInfo> change, string? broken)
    {
        Assert.Equal(broken, ImporterInfoRules.Check(change(Valid)));
    }

    [Fact]
    public void TwoBrokenRules_FirstReported()
    {
        ImporterInfo info = new() { Id = "", Version = 0, SettingsVersion = 0, Extensions = [], MainKind = default, Fingerprint = null! };

        // Every rule is broken, then mended in order, so each is reported ahead of all the later ones.
        Assert.Equal(IdRule, ImporterInfoRules.Check(info));
        info = info with { Id = "image" };
        Assert.Equal("Version must be at least 1, but it is 0", ImporterInfoRules.Check(info));
        info = info with { Version = 1 };
        Assert.Equal("SettingsVersion must be at least 1, but it is 0", ImporterInfoRules.Check(info));
        info = info with { SettingsVersion = 1 };
        Assert.Equal("Extensions must have 1 to 32 entries, found 0", ImporterInfoRules.Check(info));

        // Inside the list the first bad extension is reported, whatever is wrong with the later ones.
        info = info with { Extensions = [".b", ".b", "png", ".meta"] };
        Assert.Equal("Extensions[1] must be unique, but Extensions[0] is the same", ImporterInfoRules.Check(info));
        info = info with { Extensions = [".b", "png", ".meta", ".b"] };
        Assert.Equal("Extensions[1]" + FormRule, ImporterInfoRules.Check(info));
        info = info with { Extensions = [".b", ".meta", ".b", "png"] };
        Assert.Equal("Extensions[1]" + MetaRule, ImporterInfoRules.Check(info));
        info = info with { Extensions = [".b"] };
        Assert.Equal("MainKind must be an asset kind, not default", ImporterInfoRules.Check(info));
        info = info with { MainKind = AssetKind.Texture };
        Assert.Equal(FingerprintRule, ImporterInfoRules.Check(info));
        Assert.Null(ImporterInfoRules.Check(info with { Fingerprint = "" }));
    }

    private static ImporterInfo Valid => new()
    {
        Id = "image",
        Version = 7,
        SettingsVersion = 3,
        Extensions = [".png", ".tga"],
        MainKind = AssetKind.Texture,
        Fingerprint = "stb 2.30",
    };

    /// <summary>That many different extensions: <c>.e0</c>, <c>.e1</c> and so on.</summary>
    private static string[] Extensions(int count) => [.. Enumerable.Range(0, count).Select(i => $".e{i}")];
}
