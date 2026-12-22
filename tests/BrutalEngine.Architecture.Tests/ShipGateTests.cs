using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BrutalEngine.Architecture.Tests.Fakes;
using Xunit;

namespace BrutalEngine.Architecture.Tests;

/// <summary>
/// ADR-0016: a library packs only when its milestone is released, and every library declares its milestone. The same
/// gate covers the tools that declare a milestone, and every template.
/// </summary>
public sealed class ShipGateTests
{
    /// <summary>
    /// Every invalid form a tool's milestone can take: the ones the libraries' theory below uses, except the missing one,
    /// which makes the tool unpackable instead.
    /// </summary>
    public static TheoryData<string, string> InvalidToolMilestones => new()
    {
        { ShipGateFixtures.WithMilestone(""), "isn't a non-negative integer" },
        { ShipGateFixtures.WithMilestone("two"), "isn't a non-negative integer" },
        { ShipGateFixtures.WithMilestone("-1"), "isn't a non-negative integer" },
        { ShipGateFixtures.WithMilestone("1.5"), "isn't a non-negative integer" },
        { ShipGateFixtures.WithMilestone(" 1"), "isn't a non-negative integer" },
        { ShipGateFixtures.WithMilestone("1000000000"), "isn't a non-negative integer" },
        { ShipGateFixtures.TwoMilestones, "declares BrutalEngineMilestone 2 times" },
        { ShipGateFixtures.ConditionalMilestone, "sets BrutalEngineMilestone under a condition" },
        { ShipGateFixtures.ConditionalMilestoneElement, "sets BrutalEngineMilestone under a condition" },
        {
            ShipGateFixtures.Library(InTarget("<BrutalEngineMilestone>1</BrutalEngineMilestone>")),
            "sets BrutalEngineMilestone outside a PropertyGroup directly under Project"
        },
        { ShipGateFixtures.NotXml, "isn't a readable project file" },
        { ShipGateFixtures.MixedCaseMilestones, "spells BrutalEngineMilestone as \"brutalEngineMilestone\"" },
        { ShipGateFixtures.UpperCaseMilestone, "spells BrutalEngineMilestone as \"BRUTALENGINEMILESTONE\"" },
    };

    /// <summary>
    /// At least one form of src/Directory.Build.props for each reason the release-version rule gives for not reading it,
    /// with a part of that reason. A row that needs a group of its own closes the fixture's group and opens another.
    /// </summary>
    public static TheoryData<string, string> UnreadableReleaseVersions
    {
        get
        {
            string milestone = ReleaseMilestone("2");
            string version = ReleaseVersion("0.3");
            TheoryData<string, string> rows = new()
            {
                { ShipGateFixtures.Library(milestone), "declares no MinVerMinimumMajorMinor." },
                { ShipGateFixtures.Library(milestone + version + version), "declares MinVerMinimumMajorMinor 2 times" },
                {
                    ShipGateFixtures.Library(milestone + "<MinVerMinimumMajorMinor Condition=\"true\">0.3</MinVerMinimumMajorMinor>"),
                    "sets MinVerMinimumMajorMinor under a condition"
                },
                {
                    ShipGateFixtures.Library($"{milestone}</PropertyGroup><PropertyGroup Condition=\"true\">{version}"),
                    "sets MinVerMinimumMajorMinor under a condition"
                },
                {
                    ShipGateFixtures.Library(
                        $"{milestone}</PropertyGroup><Choose><When Condition=\"true\"><PropertyGroup>{version}</PropertyGroup></When></Choose><PropertyGroup>"),
                    "sets MinVerMinimumMajorMinor under a condition"
                },
                {
                    ShipGateFixtures.Library(
                        $"{milestone}</PropertyGroup><Choose><Otherwise><PropertyGroup>{version}</PropertyGroup></Otherwise></Choose><PropertyGroup>"),
                    "sets MinVerMinimumMajorMinor under a condition"
                },
                {
                    ShipGateFixtures.Library(milestone + InTarget(version, " Condition=\"true\"")),
                    "sets MinVerMinimumMajorMinor under a condition"
                },
                {
                    ShipGateFixtures.Library(milestone + InTarget(version)),
                    "sets MinVerMinimumMajorMinor outside a PropertyGroup directly under Project"
                },
                {
                    ShipGateFixtures.Library(
                        $"{milestone}</PropertyGroup><ItemGroup><Fixture Include=\"a\">{version}</Fixture></ItemGroup><PropertyGroup>"),
                    "sets MinVerMinimumMajorMinor outside a PropertyGroup directly under Project"
                },
                {
                    ShipGateFixtures.Library(
                        $"{milestone}</PropertyGroup><ItemGroup><MinVerMinimumMajorMinor Include=\"0.3\" /></ItemGroup><PropertyGroup>"),
                    "sets MinVerMinimumMajorMinor outside a PropertyGroup directly under Project"
                },
                {
                    ShipGateFixtures.Library(milestone + "<minVerMinimumMajorMinor>0.3</minVerMinimumMajorMinor>"),
                    "spells MinVerMinimumMajorMinor as \"minVerMinimumMajorMinor\"; MSBuild reads any case, but a script that looks for "
                    + "the exact name misses it, so spell it MinVerMinimumMajorMinor."
                },
                {
                    ShipGateFixtures.Library(milestone + version + "<MINVERMINIMUMMAJORMINOR>0.4</MINVERMINIMUMMAJORMINOR>"),
                    "spells MinVerMinimumMajorMinor as \"MINVERMINIMUMMAJORMINOR\""
                },
                { ShipGateFixtures.Library(version), "declares no BrutalEngineReleaseMilestone." },
                { ShipGateFixtures.Library(ReleaseMilestone("2\n") + version), "BrutalEngineReleaseMilestone \"2\n\" isn't" },
                { ShipGateFixtures.NotXml, "isn't a readable MSBuild file" },
            };

            // The last three: a digit outside ASCII on either side, and a number one above int.MaxValue.
            foreach (string value in (string[])
                [
                    "", "0", ".3", "0.", "0.3.0", "v0.3", "0.3-alpha", "0,3", "0.03", "00.3", "+0.3", "0.+3", "-0.3", "0.-3",
                    " 0.3", "0.3 ", "0. 3", "0.3\n", "0.\u0663", "\u0660.3", "0.2147483648",
                ])
            {
                rows.Add(
                    ShipGateFixtures.Library(milestone + ReleaseVersion(value)),
                    $"MinVerMinimumMajorMinor \"{value}\" isn't <major>.<minor>, two numbers up to 2147483647 in decimal digits "
                    + "without a sign, spaces or leading zeros.");
            }

            return rows;
        }
    }

    [Fact]
    public void EngineLibraries_EachDeclareOneIntegerMilestone()
    {
        ShipGateRule.Report report = CheckRepository();

        // Guards against a discovery bug making the check pass vacuously: Core always exists.
        Assert.Contains("BrutalEngine.Core", report.Milestones.Keys);
        Assert.Equal(Repository.EngineSourceProjects().Count, report.Milestones.Count + report.MilestoneViolations.Count);

        Violations.AssertNone(ShipGateRule.Name, report.MilestoneViolations);
    }

    [Fact]
    public void EngineLibraries_NeverSetIsPackable()
    {
        ShipGateRule.Report report = CheckRepository();

        Assert.Contains("BrutalEngine.Core", report.Milestones.Keys);
        Violations.AssertNone(ShipGateRule.Name, report.IsPackableViolations);
    }

    [Fact]
    public void EngineLibraries_NeverSetReleaseMilestone()
    {
        ShipGateRule.Report report = CheckRepository();

        Assert.Contains("BrutalEngine.Core", report.Milestones.Keys);
        Violations.AssertNone(ShipGateRule.Name, report.ReleaseMilestoneViolations);
    }

    [Fact]
    public void Expected_ReleaseMilestone1_IsTheEightM0AndM1Libraries()
    {
        // Libraries of milestone 0 or 1 created later join this list in the PR that adds them.
        Assert.Equal(
            [
                "BrutalEngine.Core",
                "BrutalEngine.DebugOverlay",
                "BrutalEngine.Graphics",
                "BrutalEngine.Graphics.Vulkan",
                "BrutalEngine.Platform",
                "BrutalEngine.Platform.Sdl3",
                "BrutalEngine.Runtime",
                "BrutalEngine.World",
            ],
            CheckRepository().Expected(1));
    }

    [Fact]
    public void Expected_ReleaseMilestone0_IsCoreOnly()
    {
        Assert.Equal(["BrutalEngine.Core"], CheckRepository().Expected(0));
    }

    [Fact]
    public void ReadReleaseMilestone_SrcBuildProps_DeclaresOneInteger()
    {
        string props = Path.Combine(Repository.Root(), "src", "Directory.Build.props");

        // Only its presence and form are pinned: the release PR after each tag raises the value (ADR-0016).
        Assert.InRange(ShipGateRule.ReadReleaseMilestone(props, File.ReadAllText(props)), 1, int.MaxValue);
    }

    [Fact]
    public void Expected_FixtureMilestone2Library_PacksOnlyFromRelease2()
    {
        ShipGateRule.Report report = CheckFixtures(
            ("Fixture.Core", ShipGateFixtures.WithMilestone("0")),
            ("Fixture.Next", ShipGateFixtures.WithMilestone("2")),
            ("Fixture.Platform", ShipGateFixtures.WithMilestone("1")));

        Assert.Empty(report.MilestoneViolations);
        Assert.Equal(["Fixture.Core"], report.Expected(0));
        Assert.Equal(["Fixture.Core", "Fixture.Platform"], report.Expected(1));
        Assert.Equal(["Fixture.Core", "Fixture.Next", "Fixture.Platform"], report.Expected(2));
        Assert.Equal(["Fixture.Core", "Fixture.Next", "Fixture.Platform"], report.Expected(3));
    }

    [Theory]
    [InlineData("missing", "declares no BrutalEngineMilestone")]
    [InlineData("empty", "isn't a non-negative integer")]
    [InlineData("word", "isn't a non-negative integer")]
    [InlineData("negative", "isn't a non-negative integer")]
    [InlineData("fraction", "isn't a non-negative integer")]
    [InlineData("padded", "isn't a non-negative integer")]
    [InlineData("ten digits", "isn't a non-negative integer")]
    [InlineData("twice", "declares BrutalEngineMilestone 2 times")]
    [InlineData("conditional group", "sets BrutalEngineMilestone under a condition")]
    [InlineData("conditional element", "sets BrutalEngineMilestone under a condition")]
    [InlineData("in a target", "sets BrutalEngineMilestone outside a PropertyGroup directly under Project")]
    [InlineData("not xml", "isn't a readable project file")]
    [InlineData("mixed-case duplicate", "spells BrutalEngineMilestone as \"brutalEngineMilestone\"")]
    [InlineData("upper case", "spells BrutalEngineMilestone as \"BRUTALENGINEMILESTONE\"")]
    public void Check_MissingOrNonIntegerMilestone_ReportsTheCsproj(string fixture, string expected)
    {
        string text = fixture switch
        {
            "missing" => ShipGateFixtures.Library("<PackageTags>gamedev</PackageTags>"),
            "empty" => ShipGateFixtures.WithMilestone(""),
            "word" => ShipGateFixtures.WithMilestone("two"),
            "negative" => ShipGateFixtures.WithMilestone("-1"),
            "fraction" => ShipGateFixtures.WithMilestone("1.5"),
            "padded" => ShipGateFixtures.WithMilestone(" 1"),
            "ten digits" => ShipGateFixtures.WithMilestone("1000000000"),
            "twice" => ShipGateFixtures.TwoMilestones,
            "conditional group" => ShipGateFixtures.ConditionalMilestone,
            "conditional element" => ShipGateFixtures.ConditionalMilestoneElement,
            "in a target" => ShipGateFixtures.Library(InTarget("<BrutalEngineMilestone>1</BrutalEngineMilestone>")),
            "not xml" => ShipGateFixtures.NotXml,
            "mixed-case duplicate" => ShipGateFixtures.MixedCaseMilestones,
            "upper case" => ShipGateFixtures.UpperCaseMilestone,
            _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture, null),
        };

        ShipGateRule.Report report = CheckFixtures(("Fixture.Valid", ShipGateFixtures.WithMilestone("1")), ("Fixture.Broken", text));

        string violation = Assert.Single(report.MilestoneViolations);
        Assert.StartsWith($"Fixture.Broken ({FixturePath("Fixture.Broken")}): ", violation, StringComparison.Ordinal);
        Assert.Contains(expected, violation, StringComparison.Ordinal);
        Assert.Contains("the milestone that first ships this library; see ADR-0016", violation, StringComparison.Ordinal);
        Assert.Equal(["Fixture.Valid"], report.Milestones.Keys);
        Assert.Empty(report.IsPackableViolations);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("7", 7)]
    [InlineData("007", 7)]
    [InlineData("08", 8)]
    [InlineData("999999999", 999999999)]
    public void Check_IntegerMilestone_IsRead(string milestone, int expected)
    {
        ShipGateRule.Report report = CheckFixtures(("Fixture.Lib", ShipGateFixtures.WithMilestone(milestone)));

        Assert.Empty(report.MilestoneViolations);
        Assert.Equal(expected, report.Milestones["Fixture.Lib"]);
    }

    [Fact]
    public void Check_ProjectSettingIsPackable_ReportsTheCsproj()
    {
        ShipGateRule.Report report = CheckFixtures(
            ("Fixture.Clean", ShipGateFixtures.WithMilestone("1")),
            ("Fixture.Packable", ShipGateFixtures.SettingIsPackable));

        string violation = Assert.Single(report.IsPackableViolations);
        Assert.StartsWith($"Fixture.Packable ({FixturePath("Fixture.Packable")}): sets IsPackable.", violation, StringComparison.Ordinal);
        Assert.Contains("src/Directory.Build.targets", violation, StringComparison.Ordinal);
        Assert.Empty(report.MilestoneViolations);
    }

    [Theory]
    [InlineData("isPackable", false)]
    [InlineData("ISPACKABLE", false)]
    [InlineData("isPackable", true)]
    public void Check_ProjectSettingIsPackableInAnyCase_ReportsTheCsproj(string elementName, bool conditioned)
    {
        // MSBuild property names are case-insensitive, so each of these sets IsPackable.
        ShipGateRule.Report report = CheckFixtures(
            ("Fixture.Clean", ShipGateFixtures.WithMilestone("1")),
            ("Fixture.Packable", ShipGateFixtures.SettingIsPackableAs(elementName, conditioned)));

        string violation = Assert.Single(report.IsPackableViolations);
        Assert.StartsWith($"Fixture.Packable ({FixturePath("Fixture.Packable")}): sets IsPackable.", violation, StringComparison.Ordinal);
        Assert.Empty(report.MilestoneViolations);
    }

    [Theory]
    [InlineData("BrutalEngineReleaseMilestone", false)]
    [InlineData("brutalEngineReleaseMilestone", false)]
    [InlineData("BrutalEngineReleaseMilestone", true)]
    public void Check_ProjectSettingReleaseMilestone_ReportsTheCsproj(string elementName, bool conditioned)
    {
        // Each of these overrides the release milestone for this library alone, so it would silently stop packing.
        ShipGateRule.Report report = CheckFixtures(
            ("Fixture.Clean", ShipGateFixtures.WithMilestone("1")),
            ("Fixture.Unpacked", ShipGateFixtures.SettingReleaseMilestoneAs(elementName, conditioned)));

        string violation = Assert.Single(report.ReleaseMilestoneViolations);
        Assert.StartsWith(
            $"Fixture.Unpacked ({FixturePath("Fixture.Unpacked")}): sets BrutalEngineReleaseMilestone.", violation, StringComparison.Ordinal);
        Assert.Contains("src/Directory.Build.props", violation, StringComparison.Ordinal);
        Assert.Empty(report.MilestoneViolations);
        Assert.Empty(report.IsPackableViolations);
        Assert.Equal(1, report.Milestones["Fixture.Unpacked"]);
    }

    [Fact]
    public void Expected_WithMilestoneViolations_Throws()
    {
        ShipGateRule.Report report = CheckFixtures(("Fixture.Broken", ShipGateFixtures.WithMilestone("x")));

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => report.Expected(1));

        Assert.Contains("Fixture.Broken", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Expected_NegativeReleaseMilestone_Throws()
    {
        ShipGateRule.Report report = CheckFixtures(("Fixture.Lib", ShipGateFixtures.WithMilestone("0")));

        Assert.Throws<ArgumentOutOfRangeException>(() => report.Expected(-1));
    }

    [Theory]
    [InlineData("<BrutalEngineReleaseMilestone>0</BrutalEngineReleaseMilestone>", 0)]
    [InlineData("<BrutalEngineReleaseMilestone>2</BrutalEngineReleaseMilestone>", 2)]
    public void ReadReleaseMilestone_OneInteger_ReturnsIt(string properties, int expected)
    {
        Assert.Equal(expected, ShipGateRule.ReadReleaseMilestone(FixturePath("Directory.Build"), ShipGateFixtures.Library(properties)));
    }

    [Theory]
    [InlineData("<PackageTags>gamedev</PackageTags>")]
    [InlineData("<BrutalEngineReleaseMilestone>one</BrutalEngineReleaseMilestone>")]
    [InlineData("<BrutalEngineReleaseMilestone>2\n</BrutalEngineReleaseMilestone>")]
    [InlineData("<BrutalEngineReleaseMilestone>1</BrutalEngineReleaseMilestone><BrutalEngineReleaseMilestone>2</BrutalEngineReleaseMilestone>")]
    [InlineData("<BrutalEngineReleaseMilestone Condition=\"true\">1</BrutalEngineReleaseMilestone>")]
    public void ReadReleaseMilestone_MissingOrInvalid_ThrowsNamingTheFile(string properties)
    {
        string path = FixturePath("Directory.Build");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => ShipGateRule.ReadReleaseMilestone(path, ShipGateFixtures.Library(properties)));

        Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        Assert.Contains(ShipGateRule.ReleaseMilestoneProperty, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadReleaseMilestone_NonCanonicalSpelling_ThrowsNamingTheSpelling()
    {
        string path = FixturePath("Directory.Build");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => ShipGateRule.ReadReleaseMilestone(
                path, ShipGateFixtures.Library("<brutalEngineReleaseMilestone>1</brutalEngineReleaseMilestone>")));

        Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        Assert.Contains("spells BrutalEngineReleaseMilestone as \"brutalEngineReleaseMilestone\"", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadReleaseMilestone_NotXml_ThrowsNamingTheFile()
    {
        string path = FixturePath("Directory.Build");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ShipGateRule.ReadReleaseMilestone(path, ShipGateFixtures.NotXml));

        Assert.Contains(path, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseVersion_SrcBuildProps_MatchesTheMilestone()
    {
        string props = Path.Combine(Repository.Root(), "src", "Directory.Build.props");

        string? violation = ShipGateRule.CheckReleaseVersion(props, File.ReadAllText(props));

        Violations.AssertNone(ShipGateRule.ReleaseVersionName, violation is null ? [] : [violation]);
    }

    [Theory]
    [InlineData("2", "0.2", "0.3", "bumps both")]
    [InlineData("2", "0.4", "0.3", "bumps both")]
    [InlineData("2", "0.30", "0.3", "bumps both")]
    [InlineData("3", "0.3", "0.4", "bumps both")]
    [InlineData("9", "0.1", "0.10", "bumps both")]
    [InlineData("2", "0.2147483647", "0.3", "bumps both")]
    [InlineData("2", "1.0", "0.3", "extend ShipGateRule.CheckReleaseVersion first")]
    [InlineData("2", "1.3", "0.3", "extend ShipGateRule.CheckReleaseVersion first")]
    public void ReleaseVersion_Mismatch_ReportsBothValues(string milestone, string version, string expectedVersion, string expectedFix)
    {
        string path = FixturePath("Directory.Build");

        string? violation = ShipGateRule.CheckReleaseVersion(
            path, ShipGateFixtures.Library(ReleaseMilestone(milestone) + ReleaseVersion(version)));

        Assert.NotNull(violation);
        Assert.StartsWith(
            $"{path} sets BrutalEngineReleaseMilestone to {milestone} and MinVerMinimumMajorMinor to {version}, "
            + $"but the rule expects {milestone} and {expectedVersion}: ",
            violation,
            StringComparison.Ordinal);
        Assert.Contains(expectedFix, violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0", "0.1")]
    [InlineData("2", "0.3")]
    [InlineData("3", "0.4")]
    [InlineData("9", "0.10")]
    [InlineData("999999999", "0.1000000000")]
    public void ReleaseVersion_Matching_Passes(string milestone, string version)
    {
        Assert.Null(ShipGateRule.CheckReleaseVersion(
            FixturePath("Directory.Build"), ShipGateFixtures.Library(ReleaseMilestone(milestone) + ReleaseVersion(version))));
    }

    [Theory]
    [MemberData(nameof(UnreadableReleaseVersions))]
    public void ReleaseVersion_MissingOrInvalid_ThrowsNamingTheFile(string text, string expected)
    {
        string path = FixturePath("Directory.Build");

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => ShipGateRule.CheckReleaseVersion(path, text));

        Assert.StartsWith(path, exception.Message, StringComparison.Ordinal);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedProjects_KeepTheShipGateRule()
    {
        ShipGateRule.Report report = ShipGateRule.Check(Repository.ShippedProjects(), File.ReadAllText);

        Assert.Contains("BrutalEngine.Core", report.Milestones.Keys);
        Violations.AssertNone(
            ShipGateRule.Name,
            [.. report.MilestoneViolations, .. report.IsPackableViolations, .. report.ReleaseMilestoneViolations]);
    }

    [Fact]
    public void ShippedProjects_ListsToolsWithMilestoneAndTemplates()
    {
        using ShipGateTree tree = new();
        string shipped = ShipGateFixtures.WithMilestone("1");
        string unshipped = ShipGateFixtures.Library("");
        ProjectFile templateB = tree.Add("templates", "Fixture.TemplateB", shipped);
        ProjectFile templateA = tree.Add("templates", "Fixture.TemplateA", unshipped);
        ProjectFile toolB = tree.Add("tools", "Fixture.ToolB", shipped);
        ProjectFile toolA = tree.Add("tools", "Fixture.ToolA", shipped);
        _ = tree.Add("tools", "Fixture.BuildOnly", unshipped);
        ProjectFile library = tree.Add("src", "Fixture.Zero", shipped);
        _ = tree.Add("src", "Fixture.Analyzers", unshipped);

        // A template's content is a project too, one folder deeper: it's packed inside the template, not on its own.
        _ = tree.Add("templates/Fixture.TemplateB/content", "Fixture.Game", shipped);

        Assert.Equal([library, toolA, toolB, templateA, templateB], Repository.ShippedProjectsIn(tree.Root));
    }

    [Fact]
    public void Tools_ValidMilestone_Passes()
    {
        using ShipGateTree tree = new();
        _ = tree.Add("tools", "Fixture.Tool", ShipGateFixtures.WithMilestone("2"));

        ShipGateRule.Report report = CheckTree(tree);

        Assert.Empty(report.MilestoneViolations);
        Assert.Empty(report.IsPackableViolations);
        Assert.Empty(report.ReleaseMilestoneViolations);
        Assert.Empty(report.Expected(1));
        Assert.Equal(["Fixture.Tool"], report.Expected(2));
    }

    [Theory]
    [MemberData(nameof(InvalidToolMilestones))]
    public void Tools_InvalidMilestone_Reported(string text, string expected)
    {
        using ShipGateTree tree = new();
        ProjectFile tool = tree.Add("tools", "Fixture.Tool", text);

        ShipGateRule.Report report = CheckTree(tree);

        string violation = Assert.Single(report.MilestoneViolations);
        Assert.StartsWith($"Fixture.Tool ({tool.Path}): ", violation, StringComparison.Ordinal);
        Assert.Contains(expected, violation, StringComparison.Ordinal);
        Assert.Empty(report.Milestones);
    }

    [Fact]
    public void Tools_SettingIsPackable_Reported()
    {
        using ShipGateTree tree = new();
        ProjectFile tool = tree.Add("tools", "Fixture.Tool", ShipGateFixtures.SettingIsPackable);

        ShipGateRule.Report report = CheckTree(tree);

        string violation = Assert.Single(report.IsPackableViolations);
        Assert.StartsWith($"Fixture.Tool ({tool.Path}): sets IsPackable.", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Tools_SettingReleaseMilestone_Reported()
    {
        using ShipGateTree tree = new();
        ProjectFile tool = tree.Add(
            "tools", "Fixture.Tool", ShipGateFixtures.SettingReleaseMilestoneAs(ShipGateRule.ReleaseMilestoneProperty, conditioned: false));

        ShipGateRule.Report report = CheckTree(tree);

        string violation = Assert.Single(report.ReleaseMilestoneViolations);
        Assert.StartsWith($"Fixture.Tool ({tool.Path}): sets BrutalEngineReleaseMilestone.", violation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<PackageTags>gamedev</PackageTags>")]
    [InlineData("<!-- It sets no BrutalEngineMilestone yet. -->")]
    [InlineData("<!-- <BrutalEngineMilestone>2</BrutalEngineMilestone> -->")]
    public void Tools_WithoutMilestone_Skipped(string properties)
    {
        // MSBuild ignores a comment, so a tool that only names the property in one has no milestone.
        using ShipGateTree tree = new();
        ProjectFile library = tree.Add("src", "Fixture.Library", ShipGateFixtures.WithMilestone("1"));
        _ = tree.Add("tools", "Fixture.BuildOnly", ShipGateFixtures.Library(properties));

        Assert.Equal([library], Repository.ShippedProjectsIn(tree.Root));
        Assert.Empty(CheckTree(tree).MilestoneViolations);
    }

    [Fact]
    public void Templates_WithoutMilestone_Reported()
    {
        using ShipGateTree tree = new();
        ProjectFile template = tree.Add("templates", "Fixture.Templates", ShipGateFixtures.Library(""));

        string violation = Assert.Single(CheckTree(tree).MilestoneViolations);

        Assert.StartsWith(
            $"Fixture.Templates ({template.Path}): declares no BrutalEngineMilestone.", violation, StringComparison.Ordinal);
    }

    [Fact]
    public void Templates_WithMilestone_Passes()
    {
        using ShipGateTree tree = new();
        _ = tree.Add("templates", "Fixture.Templates", ShipGateFixtures.WithMilestone("2"));

        ShipGateRule.Report report = CheckTree(tree);

        Assert.Empty(report.MilestoneViolations);
        Assert.Empty(report.IsPackableViolations);
        Assert.Empty(report.ReleaseMilestoneViolations);
        Assert.Empty(report.Expected(1));
        Assert.Equal(["Fixture.Templates"], report.Expected(2));
    }

    [Theory]
    [InlineData("tools")]
    [InlineData("templates")]
    public async Task ReleaseMilestone_ToolsAndTemplates_ReadFromSrcProps(string folder)
    {
        // Not the value src/Directory.Build.props has today, so a copy of that value in the folder's props fails.
        using ShipGateTree tree = new();
        tree.CopyBuildFiles(ReleaseMilestone("41"));
        ProjectFile project = tree.Add(folder, "Fixture.Project", ShipGateFixtures.WithMilestone("1"));

        Assert.Equal("41", await ShipGateTree.GetPropertyAsync(project, ShipGateRule.ReleaseMilestoneProperty));
    }

    [Theory]
    [InlineData("tools", "two")]
    [InlineData("tools", "missing")]
    [InlineData("tools", "twice")]
    [InlineData("tools", "conditional")]
    [InlineData("templates", "two")]
    [InlineData("templates", "missing")]
    [InlineData("templates", "twice")]
    [InlineData("templates", "conditional")]
    public async Task ReleaseMilestone_MalformedInSrcProps_FailsTheGateTarget(string folder, string form)
    {
        // "twice" spells the second one in another case, which MSBuild reads as the same property.
        string element = form switch
        {
            "two" => ReleaseMilestone("two"),
            "missing" => "",
            "twice" => ReleaseMilestone("41") + "<brutalEngineReleaseMilestone>42</brutalEngineReleaseMilestone>",
            "conditional" => "<BrutalEngineReleaseMilestone Condition=\"true\">41</BrutalEngineReleaseMilestone>",
            _ => throw new ArgumentOutOfRangeException(nameof(form), form, null),
        };
        using ShipGateTree tree = new();
        tree.CopyBuildFiles(element);
        ProjectFile project = tree.Add(folder, "Fixture.Project", ShipGateFixtures.WithMilestone("1"));

        (int exitCode, string output) = await ShipGateTree.MSBuildAsync(project, "-target:BrutalEngineCheckMilestone");

        Assert.True(exitCode != 0, output);
        string value = form == "two" ? "two" : "";
        Assert.Contains($"BrutalEngineReleaseMilestone is '{value}', which isn't a non-negative integer", output, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(tree.Root, "src", "Directory.Build.props"), output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("src", "41", "true")]
    [InlineData("src", "42", "false")]
    [InlineData("tools", "41", "true")]
    [InlineData("tools", "42", "false")]
    [InlineData("tools", null, "false")]
    [InlineData("templates", "41", "true")]
    [InlineData("templates", "42", "false")]
    public async Task IsPackable_EachFolder_DerivedFromTheMilestone(string folder, string? milestone, string expected)
    {
        using ShipGateTree tree = new();
        tree.CopyBuildFiles(ReleaseMilestone("41"));
        ProjectFile project = tree.Add(
            folder, "Fixture.Project", milestone is null ? ShipGateFixtures.Library("") : ShipGateFixtures.WithMilestone(milestone));

        Assert.Equal(expected, await ShipGateTree.GetPropertyAsync(project, "IsPackable"));
    }

    [Theory]
    [InlineData("src")]
    [InlineData("templates")]
    public async Task CheckMilestoneTarget_ProjectWithoutMilestone_Fails(string folder)
    {
        using ShipGateTree tree = new();
        tree.CopyBuildFiles(ReleaseMilestone("41"));
        ProjectFile project = tree.Add(folder, "Fixture.Project", ShipGateFixtures.Library(""));

        (int exitCode, string output) = await ShipGateTree.MSBuildAsync(project, "-target:BrutalEngineCheckMilestone");

        Assert.True(exitCode != 0, output);
        Assert.Contains("Fixture.Project doesn't set BrutalEngineMilestone.", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tools")]
    [InlineData("templates")]
    public async Task BuildTargets_ToolsAndTemplates_ChainToAParentFile(string folder)
    {
        using ShipGateTree tree = new();
        tree.CopyBuildFiles(ReleaseMilestone("41"));
        File.WriteAllText(
            Path.Combine(tree.Root, "Directory.Build.targets"),
            "<Project><PropertyGroup><FixtureParent>imported</FixtureParent></PropertyGroup></Project>");
        ProjectFile project = tree.Add(folder, "Fixture.Project", ShipGateFixtures.WithMilestone("1"));

        Assert.Equal("imported", await ShipGateTree.GetPropertyAsync(project, "FixtureParent"));
    }

    private static string ReleaseMilestone(string value) =>
        $"<{ShipGateRule.ReleaseMilestoneProperty}>{value}</{ShipGateRule.ReleaseMilestoneProperty}>";

    private static string ReleaseVersion(string value) =>
        $"<{ShipGateRule.ReleaseVersionProperty}>{value}</{ShipGateRule.ReleaseVersionProperty}>";

    /// <summary>
    /// Closes the fixture's property group, sets <paramref name="property"/> in a target, and opens another group. MSBuild
    /// sets such a property only when the target runs, so it's empty when the file is evaluated.
    /// </summary>
    private static string InTarget(string property, string attributes = "") =>
        $"</PropertyGroup><Target Name=\"Fixture\"{attributes}><PropertyGroup>{property}</PropertyGroup></Target><PropertyGroup>";

    private static ShipGateRule.Report CheckTree(ShipGateTree tree) =>
        ShipGateRule.Check(Repository.ShippedProjectsIn(tree.Root), File.ReadAllText);

    private static ShipGateRule.Report CheckRepository() =>
        ShipGateRule.Check(Repository.EngineSourceProjects(), File.ReadAllText);

    private static ShipGateRule.Report CheckFixtures(params (string Name, string Text)[] projects)
    {
        Dictionary<string, string> texts = projects.ToDictionary(p => FixturePath(p.Name), p => p.Text, StringComparer.Ordinal);
        return ShipGateRule.Check(projects.Select(p => new ProjectFile(p.Name, FixturePath(p.Name))), path => texts[path]);
    }

    private static string FixturePath(string name) =>
        Path.Combine(Path.GetPathRoot(Repository.Root())!, "repo", "src", name, name + ".csproj");
}
