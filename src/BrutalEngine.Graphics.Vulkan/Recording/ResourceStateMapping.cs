using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Maps each <see cref="ResourceState"/> to its fixed pipeline stages, access and image layout
/// (docs/design/graphics-vulkan.md section 10, the state table), for the barriers built from the planner's transitions.
/// </summary>
/// <remarks>
/// <para>
/// The shader states (<see cref="ResourceState.UniformRead"/>, <see cref="ResourceState.StorageRead"/>,
/// <see cref="ResourceState.StorageReadWrite"/> and <see cref="ResourceState.SampledRead"/>) take their stages from the
/// transition: <see cref="ShaderStages.Vertex"/>, <see cref="ShaderStages.Fragment"/> and
/// <see cref="ShaderStages.Compute"/> map to the <c>VERTEX_SHADER</c>, <c>FRAGMENT_SHADER</c> and <c>COMPUTE_SHADER</c>
/// stage bits. Every other state has fixed stages and ignores the given ones.
/// </para>
/// <para>
/// The buffer-only states (<see cref="ResourceState.VertexBuffer"/>, <see cref="ResourceState.IndexBuffer"/>,
/// <see cref="ResourceState.IndirectBuffer"/> and <see cref="ResourceState.UniformRead"/>) have no image layout and give
/// <c>UNDEFINED</c>, which a buffer barrier doesn't read. The swapchain stage rules for acquired images (section 10) are
/// applied by the barrier recording, not here. Pure and thread-safe. Allocates nothing, except the exception it throws on
/// misuse.
/// </para>
/// </remarks>
internal static class ResourceStateMapping
{
    private const ShaderStages AllStages = ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute;

    private const VkPipelineStageFlags2 FragmentTests =
        VkPipelineStageFlags2.EarlyFragmentTestsBit | VkPipelineStageFlags2.LateFragmentTestsBit;

    /// <summary>Gets the stages, access and image layout a resource state maps to.</summary>
    /// <param name="state">The resource state.</param>
    /// <param name="stages">
    /// The shader stages that use the resource, for a shader state; ignored for the other states, apart from the
    /// undefined-bit check.
    /// </param>
    /// <returns>The pipeline stages, the access and the image layout.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="state"/> isn't a <see cref="ResourceState"/> member, or <paramref name="stages"/> has a bit that
    /// isn't a <see cref="ShaderStages"/> member.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="state"/> is a shader state and <paramref name="stages"/> is <see cref="ShaderStages.None"/>: an
    /// access without a stage that performs it isn't a valid barrier.
    /// </exception>
    public static (VkPipelineStageFlags2 Stages, VkAccessFlags2 Access, VkImageLayout Layout) Get(ResourceState state, ShaderStages stages)
    {
        if ((stages & ~AllStages) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stages), stages, "Has bits that aren't ShaderStages members.");
        }

        return state switch
        {
            ResourceState.Undefined => (VkPipelineStageFlags2.None, VkAccessFlags2.None, VkImageLayout.Undefined),
            ResourceState.CopySource => (VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit, VkImageLayout.TransferSrcOptimal),
            ResourceState.CopyDestination => (
                VkPipelineStageFlags2.CopyBit | VkPipelineStageFlags2.ClearBit | VkPipelineStageFlags2.BlitBit,
                VkAccessFlags2.TransferWriteBit,
                VkImageLayout.TransferDstOptimal),
            ResourceState.VertexBuffer => (VkPipelineStageFlags2.VertexAttributeInputBit, VkAccessFlags2.VertexAttributeReadBit, VkImageLayout.Undefined),
            ResourceState.IndexBuffer => (VkPipelineStageFlags2.IndexInputBit, VkAccessFlags2.IndexReadBit, VkImageLayout.Undefined),
            ResourceState.IndirectBuffer => (VkPipelineStageFlags2.DrawIndirectBit, VkAccessFlags2.IndirectCommandReadBit, VkImageLayout.Undefined),
            ResourceState.UniformRead => (ShaderStagesOf(stages), VkAccessFlags2.UniformReadBit, VkImageLayout.Undefined),
            ResourceState.StorageRead => (ShaderStagesOf(stages), VkAccessFlags2.ShaderStorageReadBit, VkImageLayout.General),
            ResourceState.StorageReadWrite => (
                ShaderStagesOf(stages),
                VkAccessFlags2.ShaderStorageReadBit | VkAccessFlags2.ShaderStorageWriteBit,
                VkImageLayout.General),
            ResourceState.SampledRead => (ShaderStagesOf(stages), VkAccessFlags2.ShaderSampledReadBit, VkImageLayout.ShaderReadOnlyOptimal),
            ResourceState.ColorTarget => (
                VkPipelineStageFlags2.ColorAttachmentOutputBit,
                VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit,
                VkImageLayout.ColorAttachmentOptimal),
            ResourceState.DepthRead => (FragmentTests, VkAccessFlags2.DepthStencilAttachmentReadBit, VkImageLayout.DepthStencilReadOnlyOptimal),
            ResourceState.DepthReadWrite => (
                FragmentTests,
                VkAccessFlags2.DepthStencilAttachmentReadBit | VkAccessFlags2.DepthStencilAttachmentWriteBit,
                VkImageLayout.DepthStencilAttachmentOptimal),
            ResourceState.Present => (VkPipelineStageFlags2.None, VkAccessFlags2.None, VkImageLayout.PresentSrcKHR),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a ResourceState member."),
        };
    }

    // The shader stage bits for a shader state; at least one stage is required (stages is already range-checked).
    private static VkPipelineStageFlags2 ShaderStagesOf(ShaderStages stages)
    {
        if (stages == ShaderStages.None)
        {
            throw new ArgumentException("A shader state needs at least one shader stage.", nameof(stages));
        }

        VkPipelineStageFlags2 flags = 0;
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
