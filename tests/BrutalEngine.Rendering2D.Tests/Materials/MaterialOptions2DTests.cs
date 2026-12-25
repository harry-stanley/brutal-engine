using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>The options of a material and their check (docs/design/rendering2d-materials.md, section 1).</summary>
public sealed class MaterialOptions2DTests
{
    private static MaterialParameter2D Softness => new() { Name = "softness", Max = 0.25f };

    [Fact]
    public void Defaults()
    {
        MaterialOptions2D options = new() { Kind = MaterialKind.SdfText };

        Assert.Equal((MaterialKind.SdfText, null, "", MaterialBlend.PremultipliedAlpha), (options.Kind, options.Shader, options.EntryPoint, options.Blend));
        Assert.Equal((Filter.Linear, "Material"), (options.Filter, options.Name));
        Assert.Empty(options.Parameters);
        Assert.Empty(options.Textures);

        // The lists compare by reference.
        MaterialParameter2D[] list = [Softness];
        Assert.Equal(options with { Parameters = list }, options with { Parameters = list });
        Assert.NotEqual(options with { Parameters = list }, options with { Parameters = [Softness] });
        Assert.NotEqual(options, options with { Filter = Filter.Nearest });
    }
}
