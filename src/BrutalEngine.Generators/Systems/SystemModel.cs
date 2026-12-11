using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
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
    private const string ContextType = WorldNamespace + ".SystemContext";
    private const string EntityType = WorldNamespace + ".Entity";
    private const string ComponentInterface = WorldNamespace + ".IComponent";
    private const string ComponentAttribute = WorldNamespace + ".ComponentAttribute";
    private const ulong OffsetBasis = 0xCBF29CE484222325;
    private const ulong Prime = 0x100000001B3;

    private static readonly SymbolDisplayFormat _namespaceFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted);

    private static readonly string[] _filterKinds = ["With", "Without", "Changed", "Added"];

    /// <summary>
    /// Checks an <c>[EcsSystem]</c> class (docs/design/world.md section 9) and builds its model when it is valid. Every
    /// problem is reported: BE2006 at the class's identifier, once for each of a record, a static class, a class that
    /// isn't sealed or isn't partial, and an <c>Execute</c> that is missing, not alone, not a method, generic or not
    /// <see langword="void"/>; BE2007 at each invalid parameter of a single <c>Execute</c> method (or at <c>Execute</c>
    /// when it takes no component). A class with any of them, or in a containing type that isn't partial (which reports
    /// nothing), gets no model.
    /// </summary>
    public static SystemCheck Check(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        var declaration = (TypeDeclarationSyntax)context.TargetNode;
        var type = (INamedTypeSymbol)context.TargetSymbol;
        string name = type.ToDisplayString();
        var location = LocationInfo.From(declaration.Identifier);
        ImmutableArray<ISymbol> members = type.GetMembers("Execute");
        List<DiagnosticInfo> diagnostics = [];
        foreach (string problem in ShapeProblems(declaration, type, members))
        {
            diagnostics.Add(DiagnosticInfo.Create(SystemDiagnostics.InvalidSystem, location, name, problem));
        }

        ExecuteTerms? terms = members.Length == 1 && members[0] is IMethodSymbol execute
            ? TermsOf(execute, name, diagnostics, cancellationToken)
            : null;
        List<string>? containers = ContainersOf(declaration);
        SystemModel? model = diagnostics.Count == 0 && terms is not null && containers is not null
            ? Create(declaration, type, containers, terms)
            : null;
        return new SystemCheck(model, new EquatableArray<DiagnosticInfo>([.. diagnostics]));
    }

    private static SystemModel Create(TypeDeclarationSyntax declaration, INamedTypeSymbol type, List<string> containers, ExecuteTerms terms)
    {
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

    /// <summary>What BE2006 reports for the class: its kind and modifiers, then its <c>Execute</c> members.</summary>
    private static List<string> ShapeProblems(TypeDeclarationSyntax declaration, INamedTypeSymbol type, ImmutableArray<ISymbol> members)
    {
        List<string> problems = [];
        if (declaration is RecordDeclarationSyntax)
        {
            problems.Add("it is a record");
        }

        // A static class can't also be sealed, so it reports only that it is static.
        if (type.IsStatic || !type.IsSealed)
        {
            problems.Add(type.IsStatic ? "it is static" : "it is not sealed");
        }

        if (!IsPartial(declaration))
        {
            problems.Add("it is not partial");
        }

        if (members.Length != 1)
        {
            problems.Add(members.Length == 0
                ? "it has no 'Execute' method"
                : "it has " + members.Length.ToString(CultureInfo.InvariantCulture) + " members named 'Execute'");
        }
        else if (members[0] is not IMethodSymbol { MethodKind: MethodKind.Ordinary } execute)
        {
            problems.Add("'Execute' is not a method");
        }
        else
        {
            if (execute.IsGenericMethod)
            {
                problems.Add("'Execute' is generic");
            }

            if (!execute.ReturnsVoid)
            {
                problems.Add("'Execute' does not return void");
            }
        }

        return problems;
    }

    private static bool IsPartial(TypeDeclarationSyntax declaration) => declaration.Modifiers.Any(SyntaxKind.PartialKeyword);

    /// <summary>The namespace's metadata name: its segments, unescaped, joined by dots.</summary>
    private static string NamespaceName(INamespaceSymbol ns) =>
        ns.ContainingNamespace.IsGlobalNamespace ? ns.MetadataName : NamespaceName(ns.ContainingNamespace) + "." + ns.MetadataName;

    /// <summary>Each containing type's partial declaration line, outermost first, or <see langword="null"/> if one isn't partial.</summary>
    private static List<string>? ContainersOf(TypeDeclarationSyntax declaration)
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

    /// <summary>
    /// The terms of <paramref name="execute"/>'s parameters and attributes, adding a BE2007 to
    /// <paramref name="diagnostics"/> for each invalid parameter, or one at <c>Execute</c> when no parameter is invalid
    /// and none is a component.
    /// </summary>
    private static ExecuteTerms TermsOf(IMethodSymbol execute, string system, List<DiagnosticInfo> diagnostics, CancellationToken cancellationToken)
    {
        List<SystemTerm> parameters = [];
        Dictionary<ITypeSymbol, string> components = new(SymbolEqualityComparer.Default);
        bool valid = true;
        foreach (IParameterSymbol parameter in execute.Parameters)
        {
            if (AddTerm(execute, parameter, parameters, components) is { } problem)
            {
                var location = LocationInfo.From(parameter.DeclaringSyntaxReferences[0].GetSyntax(cancellationToken));
                diagnostics.Add(DiagnosticInfo.Create(SystemDiagnostics.InvalidParameter, location, system, problem));
                valid = false;
            }
        }

        if (valid && components.Count == 0)
        {
            diagnostics.Add(DiagnosticInfo.Create(
                SystemDiagnostics.InvalidParameter, LocationInfo.From(execute.Locations[0]), system, "'Execute' takes no component; it needs 1 to 8"));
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

    /// <summary>
    /// Adds <paramref name="parameter"/>'s term, or returns what BE2007 reports for it: the context may only come
    /// first, by <c>in</c>; the entity only first or right after the context, by value; a component is a value type
    /// that is a component and not a tag, by <c>ref</c> or <c>in</c>, not taken twice, and at most the 8th.
    /// </summary>
    private static string? AddTerm(IMethodSymbol execute, IParameterSymbol parameter, List<SystemTerm> terms, Dictionary<ITypeSymbol, string> components)
    {
        string type = parameter.Type.ToDisplayString();
        string subject = "parameter '" + parameter.Name + "' ";
        if (type == ContextType)
        {
            return parameter.Ordinal != 0 ? subject + "is a SystemContext, which may only be the first parameter"
                : parameter.RefKind != RefKind.In ? subject + "takes SystemContext " + Passing(parameter.RefKind) + "; pass it by 'in'"
                : Add(terms, new SystemTerm(SystemTerm.Context, string.Empty));
        }

        if (type == EntityType)
        {
            bool placed = parameter.Ordinal == 0 || (parameter.Ordinal == 1 && execute.Parameters[0].Type.ToDisplayString() == ContextType);
            return !placed ? subject + "is an Entity, which may only be the first parameter or follow the SystemContext"
                : parameter.RefKind != RefKind.None ? subject + "takes Entity " + Passing(parameter.RefKind) + "; pass it by value"
                : Add(terms, new SystemTerm(SystemTerm.Entity, string.Empty));
        }

        if (!parameter.Type.IsValueType)
        {
            return subject + "takes '" + type + "', which is not a value type; components are unmanaged structs";
        }

        if (!IsComponent(parameter.Type))
        {
            return subject + "takes '" + type + "', which is not a component; components are [Component] partial structs";
        }

        if (IsTag(parameter.Type))
        {
            return subject + "takes tag '" + type + "', which has no data; filter on it with [With<" + type + ">] or [Without<" + type + ">] instead";
        }

        if (parameter.RefKind is not (RefKind.Ref or RefKind.In))
        {
            return subject + "takes component '" + type + "' " + Passing(parameter.RefKind) + "; pass it by 'ref' to write it or by 'in' to read it";
        }

        if (components.TryGetValue(parameter.Type, out string? first))
        {
            return subject + "takes component '" + type + "', which parameter '" + first + "' already takes";
        }

        components.Add(parameter.Type, parameter.Name);
        if (components.Count > MaxComponents)
        {
            return subject + "is component " + components.Count.ToString(CultureInfo.InvariantCulture) + "; 'Execute' takes at most " + MaxComponents.ToString(CultureInfo.InvariantCulture);
        }

        string term = parameter.RefKind == RefKind.Ref ? SystemTerm.Write : SystemTerm.Read;
        return Add(terms, new SystemTerm(term, parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
    }

    private static string? Add(List<SystemTerm> terms, SystemTerm term)
    {
        terms.Add(term);
        return null;
    }

    private static string Passing(RefKind kind) => kind switch
    {
        RefKind.Ref => "by 'ref'",
        RefKind.Out => "by 'out'",
        RefKind.In => "by 'in'",
        RefKind.RefReadOnlyParameter => "by 'ref readonly'",
        _ => "by value",
    };

    /// <summary>
    /// Whether <paramref name="type"/> is a component: it implements <c>IComponent</c>, or is a <c>[Component]</c> type,
    /// whose <c>IComponent</c> the component generator adds in output this generator never sees, or is a type parameter
    /// with such a constraint (the compiler drops circular constraints, so the walk ends). Checked before
    /// <see cref="IsTag"/>, because Roslyn shows special-type structs from metadata (<c>int</c>, <c>float</c>,
    /// <c>DateTime</c>) with no instance field, so they would read as tags.
    /// </summary>
    private static bool IsComponent(ITypeSymbol type) => type is ITypeParameterSymbol parameter
        ? parameter.ConstraintTypes.Any(static constraint => constraint.ToDisplayString() == ComponentInterface || IsComponent(constraint))
        : type.AllInterfaces.Any(static i => i.ToDisplayString() == ComponentInterface)
            || type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == ComponentAttribute);

    /// <summary>
    /// Whether <paramref name="type"/> is a tag, by the rule the component generator sets <c>IsTag</c> by: a struct with
    /// no instance field and no primary-constructor parameter on any part. A type parameter is never one.
    /// </summary>
    private static bool IsTag(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Struct } named
        && !named.GetMembers().Any(static member => member is IFieldSymbol { IsStatic: false })
        && !named.DeclaringSyntaxReferences.Any(static part => part.GetSyntax() is TypeDeclarationSyntax { ParameterList: not null });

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

    /// <summary>The parameter and filter terms of <c>Execute</c>.</summary>
    private sealed record ExecuteTerms(List<SystemTerm> Parameters, List<SystemTerm> Filters);
}
