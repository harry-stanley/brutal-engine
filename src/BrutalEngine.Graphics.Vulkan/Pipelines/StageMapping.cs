using System;
using System.Globalization;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps shader stages to the pipeline stages they run in (docs/design/graphics-vulkan.md section 10):
/// <see cref="ShaderStages.Vertex"/>, <see cref="ShaderStages.Fragment"/> and <see cref="ShaderStages.Compute"/> to
/// <c>VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT</c>, <c>FRAGMENT_SHADER_BIT</c> and <c>COMPUTE_SHADER_BIT</c>, for the
/// stage masks of transitions whose state is read by shaders.
/// </summary>
/// <remarks>
/// <para>
/// The descriptor and push-constant stage flags (<c>VkShaderStageFlags</c>) are a different mapping, the layouts'
/// (<see cref="BindingTypeMapping.MapStages"/>).
/// </para>
/// <para>
/// The front end has validated every value (docs/design/graphics.md section 7), so a bit that isn't a
/// <see cref="ShaderStages"/> member is a bug in the engine and throws <see cref="ArgumentOutOfRangeException"/>. Stateless and
/// thread-safe; no member allocates unless it throws.
/// </para>
/// </remarks>
internal static class StageMapping
{
    private const ShaderStages AllStages = ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute;

    /// <summary>Maps shader stages to pipeline stages; <see cref="ShaderStages.None"/> gives <c>VK_PIPELINE_STAGE_2_NONE</c>.</summary>
    /// <param name="stages">The stages, any combination of the members.</param>
    /// <returns>One <c>*_SHADER_BIT</c> per stage in <paramref name="stages"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stages"/> has a bit that isn't a member.</exception>
    public static VkPipelineStageFlags2 ToPipelineStages(ShaderStages stages)
    {
        if ((stages & ~AllStages) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stages), (int)stages, string.Create(
                CultureInfo.InvariantCulture,
                $"{nameof(ShaderStages)} {(int)stages} has bits that aren't members; the front end validates every value before the backend maps it."));
        }

        VkPipelineStageFlags2 flags = VkPipelineStageFlags2.None;
        if ((stages & ShaderStages.Vertex) != 0)
        {
            flags |= VkPipelineStageFlags2.VertexShaderBit;
        }

        if ((stages & ShaderStages.Fragment) != 0)
        {
            flags |= VkPipelineStageFlags2.FragmentShaderBit;
        }

        if ((stages & ShaderStages.Compute) != 0)
        {
            flags |= VkPipelineStageFlags2.ComputeShaderBit;
        }

        return flags;
    }
}
