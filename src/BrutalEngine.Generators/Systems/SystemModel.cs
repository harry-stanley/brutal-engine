using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using BrutalEngine.Generators.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators.Systems;

/// <summary>
/// Everything the emitter needs for one system, as strings and values only, so the pipeline can compare it between runs.
/// </summary>
/// <param name="HintName">
/// The generated file's name: the full metadata name, FNV-1a 64 of it in hex and <c>.g.cs</c>. The hash keeps names that
/// differ only in case apart, because Roslyn compares hint names case-insensitively.
/// </param>
/// <param name="Namespace">The namespace as C# source (keywords escaped), or empty for the global namespace.</param>
/// <param name="Containers">
/// The declaration line of each containing type, outermost first, separated by <c>\n</c>; empty for a top-level type.
/// </param>
/// <param name="Declaration">The class's own declaration line: <c>partial class</c>, its name and type parameters.</param>
/// <param name="Parameters">The <c>Execute</c> parameters, in order.</param>
/// <param name="Filters">The term attributes on <c>Execute</c>, in source order.</param>
internal sealed record SystemModel(
    string HintName,
    string Namespace,
    string Containers,
    string Declaration,
    EquatableArray<SystemTerm> Parameters,
    EquatableArray<SystemTerm> Filters)
{
    /// <summary>The most component parameters an <c>Execute</c> may take.</summary>
    public const int MaxComponents = 8;

    private const string WorldNamespace = "BrutalEngine.World";
    private const ulong OffsetBasis = 0xCBF29CE484222325;
    private const ulong Prime = 0x100000001B3;

    private static readonly SymbolDisplayFormat _namespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    private static readonly string[] _filterKinds = ["With", "Without", "Changed", "Added"];

    /// <summary>
    /// The model of an <c>[EcsSystem]</c> class (docs/design/world.md section 9), or <see langword="null"/> when it isn't a
    /// <c>sealed partial class</c> (not static) in partial containers with exactly one non-generic <see langword="void"/>
    /// <c>Execute</c> whose parameters are an optional leading <c>in SystemContext</c>, an optional <c>Entity</c> by
    /// value, then 1 to 8 distinct <c>ref</c> or <c>in</c> value types. Those shapes get no output here.
    /// </summary>
    public static SystemModel? Create(GeneratorAttributeSyntaxContext context)
    {
        var declaration = (ClassDeclarationSyntax)context.TargetNode;
        var type = (INamedTypeSymbol)context.TargetSymbol;
        List<string>? containers = ContainersOf(declaration);
        if (!type.IsSealed || type.IsStatic || !IsPartial(declaration) || containers is null)
        {
            return null;
        }

        ExecuteTerms? terms = ExecuteOf(type) is { } execute ? TermsOf(execute) : null;
        if (terms is null)
        {
            return null;
        }

        string fullName = type.MetadataName;
        for (INamedTypeSymbol? container = type.ContainingType; container is not null; container = container.ContainingType)
        {
            fullName = container.MetadataName + "+" + fullName;
        }

        string ns = string.Empty;
        if (!type.ContainingNamespace.IsGlobalNamespace)
        {
            ns = type.ContainingNamespace.ToDisplayString(_namespaceFormat);
            fullName = NamespaceName(type.ContainingNamespace) + "." + fullName;
        }

        return new SystemModel(
            fullName + "." + Hash(fullName).ToString("X16", CultureInfo.InvariantCulture) + ".g.cs",
            ns,
            string.Join("\n", containers),
            "partial class " + declaration.Identifier.Text + declaration.TypeParameterList,
            new EquatableArray<SystemTerm>([.. terms.Parameters]),
            new EquatableArray<SystemTerm>([.. terms.Filters]));
    }

    private static bool IsPartial(TypeDeclarationSyntax declaration) => declaration.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>The namespace's metadata name: its segments, unescaped, joined by dots.</summary>
    private static string NamespaceName(INamespaceSymbol ns) =>
        ns.ContainingNamespace.IsGlobalNamespace ? ns.MetadataName : NamespaceName(ns.ContainingNamespace) + "." + ns.MetadataName;

    /// <summary>Each containing type's partial declaration line, outermost first, or <see langword="null"/> if one isn't partial.</summary>
    private static List<string>? ContainersOf(ClassDeclarationSyntax declaration)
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
            containers.Insert(0, "partial " + kind + " " + container.Identifier.Text + container.TypeParameterList);
        }

        return containers;
    }

    /// <summary>The class's only member named <c>Execute</c>, when it is an ordinary non-generic void method.</summary>
    private static IMethodSymbol? ExecuteOf(INamedTypeSymbol type)
    {
        ImmutableArray<ISymbol> members = type.GetMembers("Execute");
        return members.Length == 1 && members[0] is IMethodSymbol { MethodKind: MethodKind.Ordinary, IsGenericMethod: false, ReturnsVoid: true } execute
            ? execute
            : null;
    }

    /// <summary>The terms of <paramref name="execute"/>'s parameters and attributes, or <see langword="null"/> for an unsupported parameter list.</summary>
    private static ExecuteTerms? TermsOf(IMethodSymbol execute)
    {
        List<SystemTerm> parameters = [];
        HashSet<ITypeSymbol> components = new(SymbolEqualityComparer.Default);
        foreach (IParameterSymbol parameter in execute.Parameters)
        {
            // The context may only come first, and the entity only first or right after the context.
            bool entityAllowed = parameters.Count == 0 || (parameters.Count == 1 && parameters[0].Kind == SystemTerm.Context);
            SystemTerm? term = parameter.Type.ToDisplayString() switch
            {
                WorldNamespace + ".SystemContext" when parameters.Count == 0 && parameter.RefKind == RefKind.In => new SystemTerm(SystemTerm.Context, string.Empty),
                WorldNamespace + ".Entity" when entityAllowed && parameter.RefKind == RefKind.None => new SystemTerm(SystemTerm.Entity, string.Empty),
                WorldNamespace + ".SystemContext" or WorldNamespace + ".Entity" => null,
                _ when !parameter.Type.IsValueType || !components.Add(parameter.Type) => null,
                _ => parameter.RefKind switch
                {
                    RefKind.Ref => new SystemTerm(SystemTerm.Write, parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
                    RefKind.In => new SystemTerm(SystemTerm.Read, parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
                    _ => null,
                },
            };
            if (term is null)
            {
                return null;
            }

            parameters.Add(term);
        }

        if (components.Count is 0 or > MaxComponents)
        {
            return null;
        }

        List<SystemTerm> filters = [];
        foreach (AttributeData attribute in execute.GetAttributes())
        {
            if (attribute.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } attributeClass
                && attributeClass.ContainingNamespace.ToDisplayString() == WorldNamespace
                && _filterKinds.FirstOrDefault(kind => attributeClass.Name == kind + "Attribute") is { } filterKind)
            {
                filters.Add(new SystemTerm(filterKind, attributeClass.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
            }
        }

        return new ExecuteTerms(parameters, filters);
    }

    /// <summary>FNV-1a 64 over the UTF-8 bytes of <paramref name="text"/>, as the component generator hashes full names.</summary>
    private static ulong Hash(string text)
    {
        ulong hash = OffsetBasis;
        foreach (byte value in Encoding.UTF8.GetBytes(text))
        {
            hash = (hash ^ value) * Prime;
        }

        return hash;
    }

    /// <summary>The parameter and filter terms of a supported <c>Execute</c>.</summary>
    private sealed record ExecuteTerms(List<SystemTerm> Parameters, List<SystemTerm> Filters);
}
