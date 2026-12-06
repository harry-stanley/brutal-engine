using Microsoft.CodeAnalysis;

namespace BrutalEngine.Generators.Diagnostics;

/// <summary>
/// The errors the component generator reports for a <c>[Component]</c> declaration it can't implement
/// (docs/design/world.md section 9). Each is listed in docs/07-coding-standards.md and in AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class ComponentDiagnostics
{
    private const string Category = "Usage";
    private const string HelpLink = "https://github.com/harry-stanley/brutal-engine/blob/main/docs/design/world.md#9-generated-code";

    /// <summary>BE2001: the <c>[Component]</c> type is not a <c>partial struct</c>.</summary>
    public static readonly DiagnosticDescriptor NotPartialStruct = new(
        id: "BE2001",
        title: "Component type is not a partial struct",
        messageFormat: "Component '{0}' must be declared as a 'partial struct' (not a class, record or record struct)",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The generator implements IComponent in a second part of the struct, so a [Component] type must be a partial struct.",
        helpLinkUri: HelpLink);

    /// <summary>BE2002: the <c>[Component]</c> struct is not unmanaged.</summary>
    public static readonly DiagnosticDescriptor NotUnmanaged = new(
        id: "BE2002",
        title: "Component type is not unmanaged",
        messageFormat: "Component '{0}' must be unmanaged: it may not contain reference-type fields",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Components are stored in unmanaged chunk memory, and every generic world member is constrained 'where T : unmanaged, IComponent'.",
        helpLinkUri: HelpLink);

    /// <summary>BE2003: the <c>[Component]</c> type is generic or nested in a generic type.</summary>
    public static readonly DiagnosticDescriptor Generic = new(
        id: "BE2003",
        title: "Component type is generic",
        messageFormat: "Component '{0}' must not be generic or nested in a generic type",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The stable id is a hash of a non-generic full type name, so generic components aren't supported.",
        helpLinkUri: HelpLink);

    /// <summary>BE2004: two components in the compilation share a stable id.</summary>
    public static readonly DiagnosticDescriptor DuplicateStableId = new(
        id: "BE2004",
        title: "Components share a stable id",
        messageFormat: "Components '{0}' and '{1}' share stable id 0x{2}; rename one of them",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The stable id is a 64-bit hash of the full name; two different names that hash to the same value can't both be registered.",
        helpLinkUri: HelpLink);

    /// <summary>BE2005: the <c>[Component]</c> attribute sets <c>SchemaVersion</c> to 0.</summary>
    public static readonly DiagnosticDescriptor ZeroSchemaVersion = new(
        id: "BE2005",
        title: "Component schema version is 0",
        messageFormat: "Component '{0}' has SchemaVersion 0; schema versions start at 1",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The registry rejects schema version 0 when the type is registered.",
        helpLinkUri: HelpLink);
}
