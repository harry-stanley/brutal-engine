using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators.Systems;

/// <summary>
/// Implements <c>BrutalEngine.World.ISystem</c> on every <c>[EcsSystem]</c> <c>sealed partial class</c> with one
/// <c>Execute</c> method: a query declared from <c>Execute</c>'s parameters and term attributes, and a chunk loop that
/// calls it once per matching entity (docs/design/world.md section 9).
/// </summary>
/// <remarks>
/// The pipeline finds the attribute by metadata name and turns each class into an equatable <see cref="SystemModel"/>
/// that holds no symbols or syntax, so an edit that leaves a model equal is served from the cache. A class outside the
/// supported shape gets no model and no output; reporting those is reserved for BE2006 and BE2007.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class SystemGenerator : IIncrementalGenerator
{
    private const string AttributeName = "BrutalEngine.World.EcsSystemAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<SystemModel> models = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeName,
                static (node, _) => node is ClassDeclarationSyntax,
                static (attributeContext, _) => SystemModel.Create(attributeContext))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!);
        context.RegisterSourceOutput(models, static (output, model) => output.AddSource(model.HintName, SystemEmitter.Emit(model)));
    }
}
