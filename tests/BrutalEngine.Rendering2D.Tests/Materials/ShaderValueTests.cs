using System;
using System.Linq;
using System.Reflection;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class ShaderValueTests
{
    // Each row changes one member; "" is an equal value.
    [Theory]
    [InlineData("default")]
    [InlineData("")]
    [InlineData("Name")]
    [InlineData("Stage")]
    public void EntryPoint_DefaultAndEquality(string changed)
    {
        if (changed == "default")
        {
            ShaderEntryPoint2D none = default;
            Assert.Equal((string.Empty, ShaderStages.None), (none.Name, none.Stage));
            AssertCompares(true, none, new ShaderEntryPoint2D(string.Empty, ShaderStages.None));
            return;
        }

        ShaderEntryPoint2D other = new(Text("main"), ShaderStages.Fragment);
        other = changed switch
        {
            "Name" => other with { Name = "Main" },
            "Stage" => other with { Stage = ShaderStages.Vertex },
            _ => other,
        };
        AssertCompares(changed.Length == 0, new ShaderEntryPoint2D("main", ShaderStages.Fragment), other);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("")]
    [InlineData("Set")]
    [InlineData("Binding")]
    [InlineData("Type")]
    [InlineData("Count")]
    [InlineData("Visibility")]
    [InlineData("Name")]
    public void Binding_DefaultAndEquality(string changed)
    {
        if (changed == "default")
        {
            ShaderBinding2D none = default;
            Assert.Equal((0, 0, BindingType.UniformBuffer, 0), (none.Set, none.Binding, none.Type, none.Count));
            Assert.Equal((ShaderStages.None, string.Empty), (none.Visibility, none.Name));
            AssertCompares(true, none, new ShaderBinding2D { Name = string.Empty });
            return;
        }

        ShaderBinding2D other = Binding(Text("noise"));
        other = changed switch
        {
            "Set" => other with { Set = 0 },
            "Binding" => other with { Binding = 0 },
            "Type" => other with { Type = BindingType.Sampler },
            "Count" => other with { Count = 1 },
            "Visibility" => other with { Visibility = ShaderStages.Vertex },
            "Name" => other with { Name = "Noise" },
            _ => other,
        };
        AssertCompares(changed.Length == 0, Binding("noise"), other);
    }

    // Both comparisons are written by hand: a new property needs a row in the theory of its type.
    [Theory]
    [InlineData(typeof(ShaderEntryPoint2D), nameof(EntryPoint_DefaultAndEquality))]
    [InlineData(typeof(ShaderBinding2D), nameof(Binding_DefaultAndEquality))]
    public void EqualityRows_CoverEveryProperty(Type type, string theory)
    {
        string[] rows = [.. typeof(ShaderValueTests).GetMethod(theory)!
            .GetCustomAttributes<InlineDataAttribute>()
            .Select(row => (string)row.Data[0]!)
            .Where(name => name is not ("" or "default"))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(property => property.Name).Order(StringComparer.Ordinal), rows);
    }

    [Fact]
    public void NullName_ReadsAsEmpty()
    {
        ShaderEntryPoint2D made = new(null!, ShaderStages.Fragment);
        ShaderEntryPoint2D changed = new ShaderEntryPoint2D("main", ShaderStages.Fragment) with { Name = null! };
        foreach (ShaderEntryPoint2D entryPoint in new[] { made, changed })
        {
            (string name, ShaderStages stage) = entryPoint;
            Assert.Equal((string.Empty, string.Empty, ShaderStages.Fragment), (entryPoint.Name, name, stage));
            AssertCompares(true, new ShaderEntryPoint2D(string.Empty, ShaderStages.Fragment), entryPoint);
        }

        ShaderBinding2D binding = Binding(null!);
        Assert.Equal(string.Empty, binding.Name);
        AssertCompares(true, Binding(string.Empty), binding);
    }

    private static ShaderBinding2D Binding(string name) => new()
    {
        Set = 1,
        Binding = 2,
        Type = BindingType.SampledTexture,
        Count = 3,
        Visibility = ShaderStages.Fragment,
        Name = name,
    };

    // Another string object with the same text.
    private static string Text(string text) => new(text.AsSpan());

    private static void AssertCompares<T>(bool equal, T left, T right)
        where T : struct, IEquatable<T>
    {
        Assert.Equal(equal, left.Equals(right));
        Assert.Equal(equal, left.Equals((object)right));
        Assert.True(!equal || left.GetHashCode() == right.GetHashCode());
    }
}
