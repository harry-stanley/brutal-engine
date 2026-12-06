using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Generators.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators;

/// <summary>
/// Everything the emitter needs for one component, as strings and values only, so the pipeline can compare it between
/// runs.
/// </summary>
/// <param name="HintName">The generated file's name: the full metadata name plus <c>.g.cs</c>.</param>
/// <param name="Namespace">The namespace as C# source (keywords escaped), or empty for the global namespace.</param>
/// <param name="Containers">
/// The declaration line of each containing type, outermost first, separated by <c>\n</c>; empty for a top-level type.
/// </param>
/// <param name="Name">The struct's identifier as written in source.</param>
/// <param name="FullName">The metadata name, as <c>Type.FullName</c> gives it: <c>Ns.Outer+Inner</c>.</param>
/// <param name="SchemaVersion">The attribute's <c>SchemaVersion</c>, default 1.</param>
/// <param name="IsTag">Whether the struct declares no instance state.</param>
internal sealed record ComponentModel(
    string HintName,
    string Namespace,
    string Containers,
    string Name,
    string FullName,
    uint SchemaVersion,
    bool IsTag)
{
    private const string SchemaVersionName = "SchemaVersion";

    private static readonly SymbolDisplayFormat _namespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    /// <summary>
    /// Checks a <c>[Component]</c> declaration (docs/design/world.md section 9) and builds its model when it is valid.
    /// Every rule that applies is reported: BE2001 for anything but a <c>partial struct</c> (records, record structs and
    /// classes included), BE2002 for a struct that isn't unmanaged, BE2003 for a generic type or one nested in a generic
    /// type, each at the identifier. A struct nested in a type that isn't partial reports nothing and gets no model.
    /// </summary>
    public static ComponentCheck Check(GeneratorAttributeSyntaxContext context)
    {
        var declaration = (TypeDeclarationSyntax)context.TargetNode;
        var type = (INamedTypeSymbol)context.TargetSymbol;
        AttributeData attribute = context.Attributes[0];
        var location = LocationInfo.From(declaration.Identifier);
        string name = type.ToDisplayString();
        List<DiagnosticInfo> diagnostics = [];
        if (declaration is not StructDeclarationSyntax || !IsPartial(declaration))
        {
            diagnostics.Add(DiagnosticInfo.Create(ComponentDiagnostics.NotPartialStruct, location, name));
        }

        if (type.TypeKind == TypeKind.Struct && !type.IsUnmanagedType)
        {
            diagnostics.Add(DiagnosticInfo.Create(ComponentDiagnostics.NotUnmanaged, location, name));
        }

        if (type.IsGenericType)
        {
            diagnostics.Add(DiagnosticInfo.Create(ComponentDiagnostics.Generic, location, name));
        }

        ComponentModel? model = diagnostics.Count == 0 ? Create(declaration, type, SchemaVersionOf(attribute)) : null;
        return new ComponentCheck(model, location, new EquatableArray<DiagnosticInfo>([.. diagnostics]));
    }

    /// <summary>The model of a valid struct, or <see langword="null"/> when a containing type isn't partial.</summary>
    private static ComponentModel? Create(TypeDeclarationSyntax declaration, INamedTypeSymbol type, uint schemaVersion)
    {
        List<string> containers = [];
        for (SyntaxNode? node = declaration.Parent; node is TypeDeclarationSyntax container; node = container.Parent)
        {
            if (!IsPartial(container))
            {
                return null;
            }

            string kind = container is RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: not 0 } record
                ? container.Keyword.Text + " " + record.ClassOrStructKeyword.Text
                : container.Keyword.Text;
            containers.Insert(0, "partial " + kind + " " + container.Identifier.Text);
        }

        string fullName = type.MetadataName;
        for (INamedTypeSymbol? container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            fullName = container.MetadataName + "+" + fullName;
        }

        string metadataNamespace = type.ContainingNamespace.IsGlobalNamespace ? string.Empty : NamespaceName(type.ContainingNamespace);
        if (metadataNamespace.Length > 0)
        {
            fullName = metadataNamespace + "." + fullName;
        }

        return new ComponentModel(
            fullName + ".g.cs",
            type.ContainingNamespace.IsGlobalNamespace ? string.Empty : type.ContainingNamespace.ToDisplayString(_namespaceFormat),
            string.Join("\n", containers),
            declaration.Identifier.Text,
            fullName,
            schemaVersion,
            IsTagType(type));
    }

    private static bool IsPartial(TypeDeclarationSyntax declaration) => declaration.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>The namespace's metadata name: its segments, unescaped, joined by dots.</summary>
    private static string NamespaceName(INamespaceSymbol ns) =>
        ns.ContainingNamespace.IsGlobalNamespace ? ns.MetadataName : NamespaceName(ns.ContainingNamespace) + "." + ns.MetadataName;

    private static uint SchemaVersionOf(AttributeData attribute)
    {
        foreach (KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments)
        {
            if (argument.Key == SchemaVersionName && argument.Value.Value is uint version)
            {
                return version;
            }
        }

        return 1;
    }

    /// <summary>
    /// A tag has no instance state: no instance field (auto-property backing fields and fixed buffers included) and no
    /// primary-constructor parameter on any part, which the compiler may capture into a hidden field.
    /// </summary>
    private static bool IsTagType(INamedTypeSymbol type) =>
        !type.GetMembers().Any(static member => member is IFieldSymbol { IsStatic: false })
        && !type.DeclaringSyntaxReferences.Any(static part => part.GetSyntax() is TypeDeclarationSyntax { ParameterList: not null });
}
