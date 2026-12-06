using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BrutalEngine.Generators;

/// <summary>
/// Implements <c>BrutalEngine.World.IComponent</c> on every <c>[Component]</c> <c>partial struct</c>
/// (docs/design/world.md section 9).
/// </summary>
/// <remarks>
/// The pipeline finds the attribute by metadata name, turns each struct into an equatable
/// <see cref="ComponentModel"/> that holds no symbols or syntax, and emits one file per model. An edit that leaves a
/// model equal (another file, another type in the same file) is served from the cache and emits nothing again.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentGenerator : IIncrementalGenerator
{
    /// <summary>The tracking name of the pipeline step that turns a <c>[Component]</c> struct into its model.</summary>
    internal const string ModelStepName = "ComponentModel";

    private const string AttributeName = "BrutalEngine.World.ComponentAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<ComponentModel> models = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeName,
                static (node, _) => node is StructDeclarationSyntax,
                static (attributeContext, _) => ComponentModel.Create(attributeContext))
            .Where(static model => model is not null)
            .Select(static (model, _) => model!)
            .WithTrackingName(ModelStepName);

        context.RegisterSourceOutput(models, static (output, model) => output.AddSource(model.HintName, ComponentEmitter.Emit(model)));
    }
}
