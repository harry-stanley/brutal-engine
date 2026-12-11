using Microsoft.CodeAnalysis;

namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// The errors the system generator reports for an <c>[EcsSystem]</c> class it can't implement
/// (docs/design/world.md section 9). Each is listed in docs/07-coding-standards.md and in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class SystemDiagnostics
{
    private const string Category = "Usage";
    private const string HelpLink = "https://github.com/harry-stanley/brutal-engine/blob/main/docs/design/world.md#9-generated-code";

    /// <summary>
    /// BE2006: the <c>[EcsSystem]</c> type is not a <c>sealed partial class</c> with exactly one non-generic
    /// <see langword="void"/> <c>Execute</c> method. The second argument says what is wrong.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSystem = new(
        id: "BE2006",
        title: "System type is not a sealed partial class with one Execute method",
        messageFormat: "System '{0}' must be a 'sealed partial class' with exactly one 'Execute' method: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The generator implements ISystem in a second part of the class, around a loop that calls its one non-generic void Execute method per matching entity.",
        helpLinkUri: HelpLink);

    /// <summary>BE2007: an <c>Execute</c> parameter is invalid, or <c>Execute</c> takes no component. The second argument says which and why.</summary>
    public static readonly DiagnosticDescriptor InvalidParameter = new(
        id: "BE2007",
        title: "Invalid Execute parameter",
        messageFormat: "System '{0}' has an invalid 'Execute' parameter list: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Execute takes an optional leading 'in SystemContext', an optional Entity by value (first, or right after the context), then 1 to 8 distinct components that aren't tags, each by 'ref' (written) or 'in' (read).",
        helpLinkUri: HelpLink);
}
