using System;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps a color target's blend state and write mask to Vulkan (docs/design/graphics-vulkan.md section 9): blend factors,
/// operations and write masks one to one, and each <see cref="ColorTargetState"/> field by field to one
/// <c>VkPipelineColorBlendAttachmentState</c>.
/// </summary>
/// <remarks>
/// <see cref="BlendFactor"/> has no constant-color or constant-alpha factor, so the portability subset's
/// <c>constantAlphaColorBlendFactors</c> restriction never applies here (section 3). Pure and thread-safe. No member
/// allocates, except the exception it throws on misuse.
/// </remarks>
internal static class BlendMapping
{
    /// <summary>Maps a blend factor to its Vulkan factor.</summary>
    /// <param name="factor">The blend factor.</param>
    /// <returns>The Vulkan factor.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factor"/> isn't a <see cref="BlendFactor"/> member.</exception>
    public static VkBlendFactor MapFactor(BlendFactor factor) => factor switch
    {
        BlendFactor.Zero => VkBlendFactor.Zero,
        BlendFactor.One => VkBlendFactor.One,
        BlendFactor.SourceColor => VkBlendFactor.SrcColor,
        BlendFactor.OneMinusSourceColor => VkBlendFactor.OneMinusSrcColor,
        BlendFactor.SourceAlpha => VkBlendFactor.SrcAlpha,
        BlendFactor.OneMinusSourceAlpha => VkBlendFactor.OneMinusSrcAlpha,
        BlendFactor.DestinationColor => VkBlendFactor.DstColor,
        BlendFactor.OneMinusDestinationColor => VkBlendFactor.OneMinusDstColor,
        BlendFactor.DestinationAlpha => VkBlendFactor.DstAlpha,
        BlendFactor.OneMinusDestinationAlpha => VkBlendFactor.OneMinusDstAlpha,
        _ => throw new ArgumentOutOfRangeException(nameof(factor), factor, "Not a BlendFactor member."),
    };

    /// <summary>Maps a blend operation to its Vulkan operation.</summary>
    /// <param name="operation">The blend operation.</param>
    /// <returns>The Vulkan operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="operation"/> isn't a <see cref="BlendOperation"/> member.</exception>
    public static VkBlendOp MapOperation(BlendOperation operation) => operation switch
    {
        BlendOperation.Add => VkBlendOp.Add,
        BlendOperation.Subtract => VkBlendOp.Subtract,
        BlendOperation.ReverseSubtract => VkBlendOp.ReverseSubtract,
        BlendOperation.Min => VkBlendOp.Min,
        BlendOperation.Max => VkBlendOp.Max,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Not a BlendOperation member."),
    };

    /// <summary>Maps a write mask to Vulkan's color component flags; <see cref="ColorWriteMask.None"/> gives none.</summary>
    /// <param name="mask">The channels written.</param>
    /// <returns>The component flags.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mask"/> has a bit that isn't a <see cref="ColorWriteMask"/> channel.</exception>
    public static VkColorComponentFlags MapWriteMask(ColorWriteMask mask)
    {
        if ((mask & ~ColorWriteMask.All) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(mask), mask, "Has bits that aren't ColorWriteMask channels.");
        }

        VkColorComponentFlags flags = 0;
        if ((mask & ColorWriteMask.Red) != 0)
        {
            flags |= VkColorComponentFlags.RBit;
        }

        if ((mask & ColorWriteMask.Green) != 0)
        {
            flags |= VkColorComponentFlags.GBit;
        }

        if ((mask & ColorWriteMask.Blue) != 0)
        {
            flags |= VkColorComponentFlags.BBit;
        }

        if ((mask & ColorWriteMask.Alpha) != 0)
        {
            flags |= VkColorComponentFlags.ABit;
        }

        return flags;
    }

    /// <summary>
    /// Builds a color target's blend attachment state: blending on with the color and alpha components' factors and
    /// operations when <see cref="ColorTargetState.Blend"/> has a value, otherwise off with the pass-through values
    /// (<c>ONE</c>, <c>ZERO</c>, <c>ADD</c>), which Vulkan ignores while blending is off; and the mapped write mask.
    /// </summary>
    /// <param name="target">The color target. Its format isn't read: the pipeline's rendering info carries it.</param>
    /// <returns>The attachment state.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The write mask, or a factor or operation of a present blend state, isn't a member of its enum. The parameter name
    /// is the member mapping's (<c>mask</c>, <c>factor</c> or <c>operation</c>).
    /// </exception>
    public static VkPipelineColorBlendAttachmentState ToVk(in ColorTargetState target)
    {
        VkColorComponentFlags writeMask = MapWriteMask(target.WriteMask);
        if (target.Blend is not { } blend)
        {
            return new VkPipelineColorBlendAttachmentState
            {
                BlendEnable = false,
                SrcColorBlendFactor = VkBlendFactor.One,
                DstColorBlendFactor = VkBlendFactor.Zero,
                ColorBlendOp = VkBlendOp.Add,
                SrcAlphaBlendFactor = VkBlendFactor.One,
                DstAlphaBlendFactor = VkBlendFactor.Zero,
                AlphaBlendOp = VkBlendOp.Add,
                ColorWriteMask = writeMask,
            };
        }

        return new VkPipelineColorBlendAttachmentState
        {
            BlendEnable = true,
            SrcColorBlendFactor = MapFactor(blend.Color.Source),
            DstColorBlendFactor = MapFactor(blend.Color.Destination),
            ColorBlendOp = MapOperation(blend.Color.Operation),
            SrcAlphaBlendFactor = MapFactor(blend.Alpha.Source),
            DstAlphaBlendFactor = MapFactor(blend.Alpha.Destination),
            AlphaBlendOp = MapOperation(blend.Alpha.Operation),
            ColorWriteMask = writeMask,
        };
    }
}
