using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Materials.Internal;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>
/// The rules for a shader that a custom material uses (docs/design/rendering2d-materials.md, section 3, "From reflection to
/// layouts"). They need no device.
/// </summary>
public sealed class MaterialRulesTests
{
    private const string Prefix = "Shader 'a\\u000Ab': ";
    private const string Set0 = "isn't allowed: set 0 has at most a texture at binding 0 and a sampler at binding 1.";
    private const string Set1 = "isn't allowed: set 1 has at most a uniform buffer at binding 0, textures at bindings 1 to 4 and a sampler at binding 5.";

    // In the order the rules count: each breaks one of them in an otherwise valid case.
    private static readonly (string Name, Action<Case> Break, string Message)[] _broken =
    [
        ("no such entry point", c => c.EntryPoint = "Dissolve\n", "it has no entry point 'Dissolve\\u000A'."),
        ("vertex entry point", c => c.EntryPoint = "vertex\n", "its entry point 'vertex\\u000A' is for the stage Vertex, but a material needs one for Fragment."),
        ("compute entry point", c => c.EntryPoint = "compute", "its entry point 'compute' is for the stage Compute, but a material needs one for Fragment."),
        ("set 0, texture's type", c => c.Bind(0, 0, BindingType.StorageTexture), "set 0, binding 0 'n\\u000A' is a StorageTexture, but must be a SampledTexture."),
        ("set 0, sampler's count", c => c.Bind(0, 1, BindingType.Sampler, 2), "set 0, binding 1 'n\\u000A' is an array of 2, but arrays aren't allowed."),
        ("set 0, a third binding", c => c.Bind(0, 2, BindingType.SampledTexture), "set 0, binding 2 'n\\u000A' " + Set0),
        ("set 1, buffer's type and count", c => c.Bind(1, 0, BindingType.StorageBuffer, 3), "set 1, binding 0 'n\\u000A' is a StorageBuffer, but must be a UniformBuffer."),
        ("set 1, a sampler at 2", c => c.Bind(1, 2, BindingType.Sampler), "set 1, binding 2 'n\\u000A' is a Sampler, but must be a SampledTexture."),
        ("set 1, last texture's count", c => c.Bind(1, 4, BindingType.SampledTexture, 65_535), "set 1, binding 4 'n\\u000A' is an array of 65535, but arrays aren't allowed."),
        ("set 1, a texture at 5", c => c.Bind(1, 5, BindingType.SampledTexture), "set 1, binding 5 'n\\u000A' is a SampledTexture, but must be a Sampler."),
        ("set 1, a seventh binding", c => c.Bind(1, 6, BindingType.Sampler, 2), "set 1, binding 6 'n\\u000A' " + Set1),
        ("set 2", c => c.Bind(2, 0, BindingType.SampledTexture), "set 2, binding 0 'n\\u000A' isn't allowed: only the sets 0 and 1 are."),
        ("push constants", c => c.PushConstantSize = 4, "it has 4 bytes of push constants, but a material's shader can't have any."),
        ("no buffer", c => c.Bindings.Remove((1, 0)), "the material has parameters, but the shader has no uniform buffer at set 1, binding 0."),
        ("another case", c => c.Textures[1] = "Mask\n", "the material's texture 'Mask\\u000A' isn't a texture of set 1."),
        ("set 0's texture", c => c.Textures[2] = "sprite", "the material's texture 'sprite' isn't a texture of set 1."),
        ("the sampler's name", c => c.Textures[3] = "sampler", "the material's texture 'sampler' isn't a texture of set 1."),
    ];

    public static TheoryData<string> Names => ["none", .. _broken.Select(rule => rule.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Rules(string broken)
    {
        Case tested = new();
        Assert.Null(tested.Problem());
        if (broken != "none")
        {
            (_, Action<Case> change, string message) = _broken.Single(rule => rule.Name == broken);
            change(tested);
            Assert.Equal(Prefix + message, tested.Problem());
        }
    }

    // Every pair, whether or not the two are neighbours.
    [Fact]
    public void FirstBrokenRule_Counts()
    {
        for (int first = 0; first < _broken.Length; first++)
        {
            for (int second = first + 1; second < _broken.Length; second++)
            {
                Case tested = new();
                _broken[second].Break(tested);
                _broken[first].Break(tested);
                Assert.Equal(Prefix + _broken[first].Message, tested.Problem());
            }
        }
    }

    // Each place of the sets 0 to 2 with each type, alone and as an array, in a material without parameters and textures.
    [Fact]
    public void OnlyTheseBindings_AreAllowed()
    {
        List<(int, int, BindingType, int)> allowed = [];
        foreach (int set in (int[])[0, 1, 2, 65_535])
        {
            foreach (int binding in (int[])[0, 1, 2, 3, 4, 5, 6, 65_535])
            {
                foreach (BindingType type in Enum.GetValues<BindingType>())
                {
                    foreach (int count in (int[])[1, 2])
                    {
                        Case tested = new() { HasParameters = false, Textures = [] };
                        tested.Bindings.Clear();
                        tested.Bind(set, binding, type, count);
                        if (tested.Problem() is null)
                        {
                            allowed.Add((set, binding, type, count));
                        }
                    }
                }
            }
        }

        Assert.Equal(
            [
                (0, 0, BindingType.SampledTexture, 1),
                (0, 1, BindingType.Sampler, 1),
                (1, 0, BindingType.UniformBuffer, 1),
                (1, 1, BindingType.SampledTexture, 1),
                (1, 2, BindingType.SampledTexture, 1),
                (1, 3, BindingType.SampledTexture, 1),
                (1, 4, BindingType.SampledTexture, 1),
                (1, 5, BindingType.Sampler, 1),
            ],
            allowed);
    }

    // A shader with every binding that is allowed, and a material that uses all of them. The bindings and the push constants
    // are for the vertex stage: the rules count for the whole shader.
    private sealed class Case
    {
        public string EntryPoint { get; set; } = "dissolve\n";

        public SortedDictionary<(int Set, int Binding), ShaderBinding2D> Bindings { get; } = [];

        public int PushConstantSize { get; set; }

        public bool HasParameters { get; init; } = true;

        public string[] Textures { get; init; } = ["noise", "mask\n", "ramp", "glow"];

        public Case()
        {
            Bind(0, 0, BindingType.SampledTexture, name: "sprite");
            Bind(0, 1, BindingType.Sampler, name: "spriteSampler");
            Bind(1, 0, BindingType.UniformBuffer, name: "parameters");
            Bind(1, 1, BindingType.SampledTexture, name: "noise");
            Bind(1, 2, BindingType.SampledTexture, name: "mask\n");
            Bind(1, 3, BindingType.SampledTexture, name: "ramp");
            Bind(1, 4, BindingType.SampledTexture, name: "glow");
            Bind(1, 5, BindingType.Sampler, name: "sampler");
        }

        public void Bind(int set, int binding, BindingType type, int count = 1, string name = "n\n") =>
            Bindings[(set, binding)] = new() { Set = set, Binding = binding, Type = type, Count = count, Visibility = ShaderStages.Vertex, Name = name };

        public string? Problem()
        {
            ShaderEntryPoint2D[] entryPoints = [new("vertex\n", ShaderStages.Vertex), new("compute", ShaderStages.Compute), new("dissolve\n", ShaderStages.Fragment)];
            Shader2D shader = new("a\nb", entryPoints, [.. Bindings.Values], PushConstantSize, ShaderStages.Vertex);
            return ReflectionRules.Problem(shader, EntryPoint, HasParameters, [.. Textures.Select(name => new MaterialTextureEntry { Name = name })]);
        }
    }
}
