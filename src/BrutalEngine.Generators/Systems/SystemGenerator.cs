using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators.Systems;

/// <summary>
/// Implements <c>BrutalEngine.World.ISystem</c> on every <c>[EcsSystem]</c> <c>sealed partial class</c> with one
/// <c>Execute</c> method: a query declared from <c>Execute</c>'s parameters and term attributes, and a chunk loop that
/// calls it once per matching entity. Reports BE2006 and BE2007 for classes it can't implement
/// (docs/design/world.md section 9).
/// </summary>
/// <remarks>
/// The pipeline finds the attribute by metadata name and checks each class or record into an equatable
/// <see cref="SystemCheck"/> that holds no symbols or syntax: the diagnostics that apply, and a <see cref="SystemModel"/>
/// when there are none. An edit that leaves a check equal is served from the cache, its diagnostics included.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class SystemGenerator : IIncrementalGenerator
{
    private const string AttributeName = "BrutalEngine.World.EcsSystemAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<SystemCheck> checks = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeName,
                static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax,
                static (attributeContext, cancellationToken) => SystemModel.Check(attributeContext, cancellationToken));
        context.RegisterSourceOutput(
            checks.SelectMany(static (check, _) => check.Diagnostics),
            static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));

        IncrementalValuesProvider<SystemModel> models = checks
            .Where(static check => check.Model is not null)
            .Select(static (check, _) => check.Model!);
        context.RegisterSourceOutput(models, static (output, model) => output.AddSource(model.HintName, SystemEmitter.Emit(model)));
    }
}
