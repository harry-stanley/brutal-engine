using System;
using System.Globalization;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps depth state to Vulkan (docs/design/graphics-vulkan.md section 9): each <see cref="CompareFunction"/> to its
/// <c>VK_COMPARE_OP_*</c>, and a <see cref="DepthState"/> to the pipeline's <c>VkPipelineDepthStencilStateCreateInfo</c>.
/// </summary>
/// <remarks>
/// The front end has validated every value (docs/design/graphics.md section 7), so an undefined enum value is a bug in
/// the engine and throws <see cref="ArgumentOutOfRangeException"/>. Stateless and thread-safe; no member allocates unless it
/// throws.
/// </remarks>
internal static class DepthMapping
{
    /// <summary>Gets a comparison's Vulkan compare op.</summary>
    /// <param name="function">A <see cref="CompareFunction"/> member.</param>
    /// <returns>The <c>VK_COMPARE_OP_*</c> value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="function"/> isn't a member.</exception>
    public static VkCompareOp ToCompareOp(CompareFunction function) => function switch
    {
        CompareFunction.Never => VkCompareOp.Never,
        CompareFunction.Less => VkCompareOp.Less,
        CompareFunction.Equal => VkCompareOp.Equal,
        CompareFunction.LessOrEqual => VkCompareOp.LessOrEqual,
        CompareFunction.Greater => VkCompareOp.Greater,
        CompareFunction.NotEqual => VkCompareOp.NotEqual,
        CompareFunction.GreaterOrEqual => VkCompareOp.GreaterOrEqual,
        CompareFunction.Always => VkCompareOp.Always,
        _ => throw Undefined(nameof(function), nameof(CompareFunction), (int)function),
    };

    /// <summary>Describes the depth-stencil state of a pipeline that has a depth target.</summary>
    /// <param name="depth">The pipeline's depth state.</param>
    /// <returns>
    /// The depth test enabled, depth writes as <see cref="DepthState.Write"/> gives them, and the compare op of
    /// <see cref="DepthState.Compare"/>; the depth bounds test and the stencil test disabled, both stencil faces zero, and
    /// the (unused) bounds 0 and 1; no <c>pNext</c> chain and no flags. <see cref="DepthState.Format"/> isn't part of this
    /// state: it goes into the pipeline's rendering info.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="DepthState.Compare"/> isn't a <see cref="CompareFunction"/> member (<paramref name="depth"/>).</exception>
    public static VkPipelineDepthStencilStateCreateInfo Describe(in DepthState depth) => new()
    {
        DepthTestEnable = true,
        DepthWriteEnable = depth.Write,
        DepthCompareOp = (uint)depth.Compare <= (uint)CompareFunction.Always
            ? ToCompareOp(depth.Compare)
            : throw Undefined(nameof(depth), nameof(CompareFunction), (int)depth.Compare),
        DepthBoundsTestEnable = false,
        StencilTestEnable = false,
        MinDepthBounds = 0,
        MaxDepthBounds = 1,
    };

    private static ArgumentOutOfRangeException Undefined(string paramName, string type, int value) => new(paramName, value, string.Create(
        CultureInfo.InvariantCulture, $"{type} {value} isn't a member of its enum; the front end validates every value before the backend maps it."));
}
