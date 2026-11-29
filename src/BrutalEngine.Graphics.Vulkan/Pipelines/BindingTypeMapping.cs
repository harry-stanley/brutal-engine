using System;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps bind group layout entries to Vulkan (docs/design/graphics-vulkan.md section 8, "Layouts"): binding types one to
/// one, and shader stages to their <c>*_SHADER</c> stage bits (section 10).
/// </summary>
/// <remarks>
/// Both storage kinds are storage buffers (read-only access is the shader's declaration), and images and samplers stay
/// separate descriptors, as Slang emits them, never combined image-samplers. Pure and thread-safe.
/// </remarks>
internal static class BindingTypeMapping
{
    private const ShaderStages AllStages = ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute;

    /// <summary>Maps a binding type to its descriptor type.</summary>
    /// <param name="type">The binding type.</param>
    /// <returns>The descriptor type.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> isn't a <see cref="BindingType"/> member.</exception>
    public static VkDescriptorType Map(BindingType type) => type switch
    {
        BindingType.UniformBuffer => VkDescriptorType.UniformBuffer,
        BindingType.StorageBuffer or BindingType.ReadOnlyStorageBuffer => VkDescriptorType.StorageBuffer,
        BindingType.SampledTexture => VkDescriptorType.SampledImage,
        BindingType.StorageTexture => VkDescriptorType.StorageImage,
        BindingType.Sampler => VkDescriptorType.Sampler,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a BindingType member."),
    };

    /// <summary>Maps shader stages to stage flags; <see cref="ShaderStages.None"/> gives none.</summary>
    /// <param name="stages">The stages.</param>
    /// <returns>The stage flags.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stages"/> has a bit that isn't a <see cref="ShaderStages"/> member.</exception>
    public static VkShaderStageFlags MapStages(ShaderStages stages)
    {
        if ((stages & ~AllStages) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stages), stages, "Has bits that aren't ShaderStages members.");
        }

        VkShaderStageFlags flags = 0;
        if ((stages & ShaderStages.Vertex) != 0)
        {
            flags |= VkShaderStageFlags.VertexBit;
        }

        if ((stages & ShaderStages.Fragment) != 0)
        {
            flags |= VkShaderStageFlags.FragmentBit;
        }

        if ((stages & ShaderStages.Compute) != 0)
        {
            flags |= VkShaderStageFlags.ComputeBit;
        }

        return flags;
    }
}
