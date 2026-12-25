using System;
using BrutalEngine.Graphics;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The rules for a shader that a custom material uses (docs/design/rendering2d-materials.md, section 3, "From reflection to
/// layouts"). They look at the shader's tables only, so they need no device.
/// </summary>
internal static class ReflectionRules
{
    /// <summary>The set of a material's own bindings. Set 0 is the renderer's.</summary>
    internal const int MaterialSet = 1;

    /// <summary>The binding of the parameters' uniform buffer in <see cref="MaterialSet"/>.</summary>
    internal const int ParametersBinding = 0;

    /// <summary>The binding of the material's sampler in <see cref="MaterialSet"/>.</summary>
    internal const int SamplerBinding = 5;

    /// <summary>Checks whether a material can use a shader.</summary>
    /// <param name="shader">The shader, not disposed.</param>
    /// <param name="entryPoint">The name of the entry point that the material draws with.</param>
    /// <param name="hasParameters">Whether the material has parameters.</param>
    /// <param name="textures">The material's textures.</param>
    /// <returns>
    /// <see langword="null"/> when it can; otherwise the first broken rule's message, which names the shader, and the entry
    /// point, binding or texture. The rules, in order:
    /// <list type="number">
    /// <item>The shader has the entry point, and it is for the fragment stage.</item>
    /// <item>
    /// Each binding, in ascending order: set 0 has at most a texture at binding 0 and a sampler at 1; set 1 at most a uniform
    /// buffer at 0, textures at 1 to 4 and a sampler at 5; there is no other set. Of one binding its place counts first, then
    /// its type, then that it isn't an array.
    /// </item>
    /// <item>There are no push constants.</item>
    /// <item>A material with parameters has the uniform buffer.</item>
    /// <item>Each of the material's textures, in their order, has the name of a texture of set 1.</item>
    /// </list>
    /// </returns>
    internal static string? Problem(Shader2D shader, string entryPoint, bool hasParameters, ReadOnlySpan<MaterialTextureEntry> textures)
    {
        string? problem = EntryPointProblem(shader, entryPoint);
        bool hasBuffer = false;
        for (int i = 0; i < shader.BindingCount && problem is null; i++)
        {
            ShaderBinding2D binding = shader.GetBinding(i);
            problem = BindingProblem(binding);
            hasBuffer |= binding.Type == BindingType.UniformBuffer;
        }

        problem ??= shader.PushConstantSize != 0
            ? Invariant($"it has {shader.PushConstantSize} bytes of push constants, but a material's shader can't have any")
            : hasParameters && !hasBuffer
            ? Invariant($"the material has parameters, but the shader has no uniform buffer at set {MaterialSet}, binding {ParametersBinding}")
            : null;
        for (int i = 0; i < textures.Length && problem is null; i++)
        {
            problem = TextureProblem(shader, textures[i].Name);
        }

        return problem is null ? null : $"Shader '{Shader2D.Shown(shader.Name)}': {problem}.";
    }

    private static string? EntryPointProblem(Shader2D shader, string name)
    {
        for (int i = 0; i < shader.EntryPointCount; i++)
        {
            ShaderEntryPoint2D entryPoint = shader.GetEntryPoint(i);
            if (string.Equals(entryPoint.Name, name, StringComparison.Ordinal))
            {
                return entryPoint.Stage == ShaderStages.Fragment
                    ? null
                    : $"its entry point '{Shader2D.Shown(name)}' is for the stage {entryPoint.Stage}, but a material needs one for Fragment";
            }
        }

        return $"it has no entry point '{Shader2D.Shown(name)}'";
    }

    private static string? BindingProblem(in ShaderBinding2D binding)
    {
        BindingType? allowed = (binding.Set, binding.Binding) switch
        {
            (0, 0) or (MaterialSet, >= 1 and <= 4) => BindingType.SampledTexture,
            (0, 1) or (MaterialSet, SamplerBinding) => BindingType.Sampler,
            (MaterialSet, ParametersBinding) => BindingType.UniformBuffer,
            _ => null,
        };
        string? rule = allowed is null
            ? "isn't allowed: " + binding.Set switch
            {
                0 => "set 0 has at most a texture at binding 0 and a sampler at binding 1",
                MaterialSet => "set 1 has at most a uniform buffer at binding 0, textures at bindings 1 to 4 and a sampler at binding 5",
                _ => "only the sets 0 and 1 are",
            }
            : binding.Type != allowed ? $"is a {binding.Type}, but must be a {allowed}"
            : binding.Count != 1 ? Invariant($"is an array of {binding.Count}, but arrays aren't allowed")
            : null;
        return rule is null ? null : Invariant($"set {binding.Set}, binding {binding.Binding} '{Shader2D.Shown(binding.Name)}' {rule}");
    }

    private static string? TextureProblem(Shader2D shader, string name)
    {
        for (int i = 0; i < shader.BindingCount; i++)
        {
            ShaderBinding2D binding = shader.GetBinding(i);
            if (binding.Set == MaterialSet && binding.Type == BindingType.SampledTexture && string.Equals(binding.Name, name, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return $"the material's texture '{Shader2D.Shown(name)}' isn't a texture of set {MaterialSet}";
    }
}
