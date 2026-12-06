using System.Collections.Generic;
using System.Linq;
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
    private static readonly SymbolDisplayFormat _namespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    /// <summary>
    /// The model of a <c>[Component]</c> struct, or <see langword="null"/> for a shape the generator doesn't implement:
    /// not partial, generic or nested in a generic type, or nested in a type that isn't partial.
    /// </summary>
    public static ComponentModel? Create(GeneratorAttributeSyntaxContext context)
    {
        var declaration = (StructDeclarationSyntax)context.TargetNode;
        if (context.TargetSymbol is not INamedTypeSymbol type || type.IsGenericType || !IsPartial(declaration))
        {
            return null;
        }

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
            SchemaVersionOf(context.Attributes[0]),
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
            if (argument.Key == "SchemaVersion" && argument.Value.Value is uint version)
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
