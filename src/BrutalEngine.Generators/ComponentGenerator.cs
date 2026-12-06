using System.Linq;
using BrutalEngine.Generators.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators;

/// <summary>
/// Implements <c>BrutalEngine.World.IComponent</c> on every <c>[Component]</c> <c>partial struct</c>, and reports
/// BE2001-BE2005 for declarations it can't implement (docs/design/world.md section 9).
/// </summary>
/// <remarks>
/// The pipeline finds the attribute by metadata name and checks each declaration into an equatable
/// <see cref="ComponentCheck"/> that holds no symbols or syntax: the diagnostics that apply, and a
/// <see cref="ComponentModel"/> when there are none. The valid models are collected once to find stable ids that
/// collide (BE2004); every other model is emitted, one file each. An edit that leaves a model equal (another file,
/// another type in the same file) is served from the cache and emits nothing again.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentGenerator : IIncrementalGenerator
{
    /// <summary>The tracking name of the pipeline step that yields each valid component's model.</summary>
    internal const string ModelStepName = "ComponentModel";

    private const string AttributeName = "BrutalEngine.World.ComponentAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<ComponentCheck> checks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, _) => ComponentModel.Check(attributeContext));
        context.RegisterSourceOutput(
            checks.SelectMany(static (check, _) => check.Diagnostics),
            static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));

        IncrementalValueProvider<DuplicateStableIds> duplicates = checks.Collect().Select(static (all, _) => DuplicateStableIds.Find(all));
        context.RegisterSourceOutput(
            duplicates.SelectMany(static (found, _) => found.Diagnostics),
            static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));

        IncrementalValuesProvider<ComponentModel> models = checks
            .Where(static check => check.Model is not null)
            .Select(static (check, _) => check.Model!)
            .WithTrackingName(ModelStepName)
            .Combine(duplicates.Select(static (found, _) => found.FullNames))
            .Where(static pair => !pair.Right.Contains(pair.Left.FullName))
            .Select(static (pair, _) => pair.Left);
        context.RegisterSourceOutput(models, static (output, model) => output.AddSource(model.HintName, ComponentEmitter.Emit(model)));
    }
}
