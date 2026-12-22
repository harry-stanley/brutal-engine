using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BrutalEngine.Architecture.Tests;

/// <summary>
/// ADR-0016's ship gate: every engine library's csproj declares <c>BrutalEngineMilestone</c>, the milestone that first
/// ships it, and never sets <c>IsPackable</c>, which src/BrutalEngine.ShipGate.targets derives from the milestone. A
/// library packs only when its milestone is at most <c>BrutalEngineReleaseMilestone</c>, which only
/// src/Directory.Build.props sets: a csproj that set it would move the line for itself alone. The same holds for every
/// template, and for each tool that declares a milestone, which is how a tool opts into packing. The release milestone
/// also has to match the next release's version, which src/Directory.Build.props sets as <c>MinVerMinimumMajorMinor</c>.
/// </summary>
/// <remarks>
/// A milestone is 1 to 9 decimal digits, set once, unconditionally, in a PropertyGroup directly under Project.
/// src/BrutalEngine.ShipGate.targets and .github/scripts/check-packages.sh accept the same values, so the three agree on
/// what packs. MSBuild property names are case-insensitive, so the rule matches names ignoring case, as MSBuild does, and
/// reports a milestone spelled in any other case: check-packages.sh reads the exact name, and would otherwise disagree
/// with what MSBuild evaluates.
/// </remarks>
internal static partial class ShipGateRule
{
    public const string Name =
        "every engine library, tool that packs and template declares one integer BrutalEngineMilestone and never sets IsPackable or BrutalEngineReleaseMilestone";

    public const string MilestoneProperty = "BrutalEngineMilestone";

    public const string ReleaseMilestoneProperty = "BrutalEngineReleaseMilestone";

    public const string ReleaseVersionName = "MinVerMinimumMajorMinor is 0.(BrutalEngineReleaseMilestone + 1)";

    public const string ReleaseVersionProperty = "MinVerMinimumMajorMinor";

    private const string Hint = "Set it to the milestone that first ships this library; see ADR-0016.";

    /// <summary>
    /// Reads every project's milestone and finds the projects that break the rule. Each violation starts with
    /// "<c>name (path): </c>".
    /// </summary>
    /// <param name="projects">
    /// The projects the gate covers, as <see cref="Repository.ShippedProjects"/> lists them, or the engine libraries alone
    /// (<see cref="Repository.EngineSourceProjects"/>).
    /// </param>
    /// <param name="readProject">Returns a project file's text from its full path.</param>
    public static Report Check(IEnumerable<ProjectFile> projects, Func<string, string> readProject)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(readProject);

        Dictionary<string, int> milestones = new(StringComparer.Ordinal);
        List<string> milestoneViolations = [];
        List<string> isPackableViolations = [];
        List<string> releaseMilestoneViolations = [];
        foreach (ProjectFile project in projects)
        {
            string prefix = $"{project.Name} ({project.Path}): ";
            XDocument document;
            try
            {
                document = XDocument.Parse(readProject(project.Path));
            }
            catch (XmlException exception)
            {
                milestoneViolations.Add($"{prefix}isn't a readable project file ({exception.Message}). {Hint}");
                continue;
            }

            if (Properties(document, "IsPackable").Count != 0)
            {
                isPackableViolations.Add(
                    $"{prefix}sets IsPackable. The ship gate, which src/Directory.Build.targets and its tools/ and templates/ "
                    + $"counterparts import, derives it from {MilestoneProperty} (ADR-0016): remove it.");
            }

            if (Properties(document, ReleaseMilestoneProperty).Count != 0)
            {
                releaseMilestoneViolations.Add(
                    $"{prefix}sets {ReleaseMilestoneProperty}. Only src/Directory.Build.props sets it, for every library at once "
                    + $"(ADR-0016): remove it, and set {MilestoneProperty} to the milestone that first ships this library.");
            }

            string? problem = ReadMilestone(document, MilestoneProperty, out int milestone);
            if (problem is null)
            {
                milestones.Add(project.Name, milestone);
            }
            else
            {
                milestoneViolations.Add($"{prefix}{problem} {Hint}");
            }
        }

        return new Report(milestones, milestoneViolations, isPackableViolations, releaseMilestoneViolations);
    }

    /// <summary>
    /// Whether a project file declares a <c>BrutalEngineMilestone</c>, valid or not, in any case, as MSBuild reads names. A
    /// comment that names the property declares nothing. Text that isn't XML counts, so <see cref="Check"/> reports it
    /// instead of the project going unseen.
    /// </summary>
    public static bool DeclaresMilestone(string projectText)
    {
        ArgumentNullException.ThrowIfNull(projectText);

        try
        {
            return Properties(XDocument.Parse(projectText), MilestoneProperty).Count != 0;
        }
        catch (XmlException)
        {
            return true;
        }
    }

    /// <summary>Reads <c>BrutalEngineReleaseMilestone</c> from the text of src/Directory.Build.props.</summary>
    /// <exception cref="InvalidDataException">
    /// The text isn't XML, or doesn't set the property once, spelled exactly, to an integer, unconditionally, in a
    /// PropertyGroup directly under Project.
    /// </exception>
    public static int ReadReleaseMilestone(string propsPath, string propsText)
    {
        ArgumentNullException.ThrowIfNull(propsPath);
        ArgumentNullException.ThrowIfNull(propsText);

        XDocument document;
        try
        {
            document = XDocument.Parse(propsText);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"{propsPath} isn't a readable MSBuild file, so {ReleaseMilestoneProperty} can't be read.", exception);
        }

        string? problem = ReadMilestone(document, ReleaseMilestoneProperty, out int milestone);
        return problem is null
            ? milestone
            : throw new InvalidDataException($"{propsPath}: {problem} It is the milestone the next release ships; see ADR-0016.");
    }

    /// <summary>
    /// Checks that src/Directory.Build.props pairs the milestone the next release ships with that release's version:
    /// milestone n is released as 0.(n+1) (docs/06-ci-cd-and-release.md, Versioning). Returns null, or one sentence that
    /// names the file, both properties with their values, and the pair the rule expects.
    /// </summary>
    /// <remarks>
    /// The rule covers versions 0.x only. Any other major version is a violation whose sentence says to extend the rule,
    /// so the PR that prepares 1.0 changes it on purpose.
    /// </remarks>
    /// <exception cref="InvalidDataException">
    /// The text isn't XML, or doesn't set each property once, spelled exactly, unconditionally, in a PropertyGroup directly
    /// under Project: the milestone as <see cref="ReadReleaseMilestone"/> reads it, and the version as <c>major.minor</c>,
    /// two numbers up to <see cref="int.MaxValue"/> in ASCII digits without a sign, spaces or leading zeros.
    /// </exception>
    public static string? CheckReleaseVersion(string propsPath, string propsText)
    {
        int milestone = ReadReleaseMilestone(propsPath, propsText);
        Version version = ReadReleaseVersion(propsPath, propsText);
        Version expected = new(0, milestone + 1);
        if (version == expected)
        {
            return null;
        }

        string mismatch =
            $"{propsPath} sets {ReleaseMilestoneProperty} to {milestone} and {ReleaseVersionProperty} to {version}, "
            + $"but the rule expects {milestone} and {expected}: ";
        return version.Major == expected.Major
            ? mismatch + "milestone n is released as 0.(n+1), and the PR after a release tag bumps both (docs/06-ci-cd-and-release.md)."
            : mismatch + "it covers versions 0.x only, so extend ShipGateRule.CheckReleaseVersion first.";
    }

    private static Version ReadReleaseVersion(string propsPath, string propsText)
    {
        // The caller has read the milestone from the same text, so it's XML.
        string? problem = ReadSingle(XDocument.Parse(propsText), ReleaseVersionProperty, out string value);
        if (problem is null)
        {
            // TryParse also takes signs, spaces, leading zeros and more parts, but none of them survives the way back to text.
            if (Version.TryParse(value, out Version? version) && version.ToString(2) == value)
            {
                return version;
            }

            problem =
                $"{ReleaseVersionProperty} \"{value}\" isn't <major>.<minor>, two numbers up to {int.MaxValue} in decimal digits "
                + "without a sign, spaces or leading zeros.";
        }

        throw new InvalidDataException($"{propsPath}: {problem} It is the next release's version; see docs/06-ci-cd-and-release.md.");
    }

    /// <summary>
    /// Returns null and the value, or the reason the property isn't one unconditional integer. The milestone-reference
    /// rule reads milestones through this method too, so the two rules can't disagree on a value.
    /// </summary>
    internal static string? ReadMilestone(XDocument document, string property, out int milestone)
    {
        milestone = 0;
        string? problem = ReadSingle(document, property, out string value);
        if (problem is not null)
        {
            return problem;
        }

        if (!MilestonePattern().IsMatch(value))
        {
            return $"{property} \"{value}\" isn't a non-negative integer (1 to 9 digits).";
        }

        milestone = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return null;
    }

    /// <summary>
    /// Returns null and the property's text, or the reason the file doesn't set it once, spelled exactly, unconditionally
    /// and in a PropertyGroup directly under Project. Every property the rule reads goes through this method, so they are
    /// all held to the same form.
    /// </summary>
    private static string? ReadSingle(XDocument document, string property, out string value)
    {
        value = "";
        List<XElement> elements = Properties(document, property);
        if (elements.Count == 0)
        {
            return $"declares no {property}.";
        }

        string[] spellings =
        [
            .. elements.Select(e => e.Name.LocalName).Where(name => name != property).Distinct(StringComparer.Ordinal),
        ];
        if (spellings.Length != 0)
        {
            return $"spells {property} as {string.Join(", ", spellings.Select(name => $"\"{name}\""))}; MSBuild reads any case, "
                + $"but a script that looks for the exact name misses it, so spell it {property}.";
        }

        if (elements.Count > 1)
        {
            return $"declares {property} {elements.Count} times; set it once.";
        }

        XElement element = elements[0];
        if (element.AncestorsAndSelf().Any(e => e.Attribute("Condition") is not null || e.Name.LocalName == "Choose"))
        {
            return $"sets {property} under a condition; set it unconditionally, so every build packs the same packages and versions.";
        }

        // Elsewhere, as in a Target or as an item's metadata, MSBuild doesn't set the property when it evaluates the file.
        if (element.Parent?.Name.LocalName != "PropertyGroup" || element.Parent.Parent != document.Root)
        {
            return $"sets {property} outside a PropertyGroup directly under Project, so MSBuild evaluates it as unset; move it into one.";
        }

        value = element.Value;
        return null;
    }

    private static List<XElement> Properties(XDocument document, string property) =>
        [.. document.Descendants().Where(e => string.Equals(e.Name.LocalName, property, StringComparison.OrdinalIgnoreCase))];

    [GeneratedRegex(@"^[0-9]{1,9}\z", RegexOptions.CultureInvariant)]
    private static partial Regex MilestonePattern();

    /// <summary>The result of <see cref="Check"/>.</summary>
    /// <param name="Milestones">The milestone of every project that declares a valid one, by project name.</param>
    /// <param name="MilestoneViolations">
    /// One line per project whose milestone is missing, spelled in another case, repeated, conditional, outside a
    /// PropertyGroup directly under Project, or not an integer.
    /// </param>
    /// <param name="IsPackableViolations">One line per project that sets IsPackable itself, in any case.</param>
    /// <param name="ReleaseMilestoneViolations">
    /// One line per project that sets <c>BrutalEngineReleaseMilestone</c> itself, in any case or under any condition.
    /// </param>
    internal sealed record Report(
        IReadOnlyDictionary<string, int> Milestones,
        IReadOnlyList<string> MilestoneViolations,
        IReadOnlyList<string> IsPackableViolations,
        IReadOnlyList<string> ReleaseMilestoneViolations)
    {
        /// <summary>The projects that pack when <paramref name="releaseMilestone"/> is released, in ordinal name order.</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="releaseMilestone"/> is negative.</exception>
        /// <exception cref="InvalidOperationException">A project has no valid milestone, so the set can't be known.</exception>
        public IReadOnlyList<string> Expected(int releaseMilestone)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(releaseMilestone);
            if (MilestoneViolations.Count != 0)
            {
                throw new InvalidOperationException(
                    "The packed set is unknown while a project has no valid milestone:\n" + string.Join("\n", MilestoneViolations));
            }

            return
            [
                .. Milestones
                    .Where(pair => pair.Value <= releaseMilestone)
                    .Select(pair => pair.Key)
                    .OrderBy(name => name, StringComparer.Ordinal),
            ];
        }
    }
}
