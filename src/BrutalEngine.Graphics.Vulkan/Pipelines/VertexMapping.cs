using System.Diagnostics;
using System.Globalization;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps vertex buffer layouts to Vulkan (docs/design/graphics-vulkan.md section 9): each <see cref="VertexFormat"/> to
/// its <c>VK_FORMAT_*</c> and byte size, and each <see cref="VertexStepMode"/> to its <c>VK_VERTEX_INPUT_RATE_*</c>.
/// </summary>
/// <remarks>
/// <para>
/// The formats keep the interface's component types: the floats are <c>SFLOAT</c>, <see cref="VertexFormat.Unorm8x4"/>
/// is <c>R8G8B8A8_UNORM</c>, and the integers are <c>UINT</c> or <c>SINT</c> with their own component count.
/// </para>
/// <para>
/// The front end has validated every value (docs/design/graphics.md section 7), so an undefined enum value is a bug in
/// the engine and throws <see cref="UnreachableException"/>. Stateless and thread-safe; no member allocates unless it
/// throws.
/// </para>
/// </remarks>
internal static class VertexMapping
{
    /// <summary>Gets a vertex format's Vulkan format.</summary>
    /// <param name="format">A <see cref="VertexFormat"/> member.</param>
    /// <returns>The <c>VK_FORMAT_*</c> value.</returns>
    /// <exception cref="UnreachableException"><paramref name="format"/> isn't a member.</exception>
    public static VkFormat ToFormat(VertexFormat format) => format switch
    {
        VertexFormat.Float32 => VkFormat.R32SFloat,
        VertexFormat.Float32x2 => VkFormat.R32G32SFloat,
        VertexFormat.Float32x3 => VkFormat.R32G32B32SFloat,
        VertexFormat.Float32x4 => VkFormat.R32G32B32A32SFloat,
        VertexFormat.Float16x2 => VkFormat.R16G16SFloat,
        VertexFormat.Float16x4 => VkFormat.R16G16B16A16SFloat,
        VertexFormat.Unorm8x4 => VkFormat.R8G8B8A8UNorm,
        VertexFormat.Uint8x4 => VkFormat.R8G8B8A8UInt,
        VertexFormat.Uint32 => VkFormat.R32UInt,
        VertexFormat.Uint32x2 => VkFormat.R32G32UInt,
        VertexFormat.Sint32 => VkFormat.R32SInt,
        _ => throw Undefined(nameof(VertexFormat), (int)format),
    };

    /// <summary>Gets a vertex format's size in bytes, as each <see cref="VertexFormat"/> member documents it.</summary>
    /// <param name="format">A <see cref="VertexFormat"/> member.</param>
    /// <returns>4, 8, 12 or 16.</returns>
    /// <exception cref="UnreachableException"><paramref name="format"/> isn't a member.</exception>
    public static int SizeOf(VertexFormat format) => format switch
    {
        VertexFormat.Float32 or VertexFormat.Float16x2 or VertexFormat.Unorm8x4 or VertexFormat.Uint8x4
            or VertexFormat.Uint32 or VertexFormat.Sint32 => 4,
        VertexFormat.Float32x2 or VertexFormat.Float16x4 or VertexFormat.Uint32x2 => 8,
        VertexFormat.Float32x3 => 12,
        VertexFormat.Float32x4 => 16,
        _ => throw Undefined(nameof(VertexFormat), (int)format),
    };

    /// <summary>Gets a step mode's Vulkan input rate.</summary>
    /// <param name="mode">A <see cref="VertexStepMode"/> member.</param>
    /// <returns><c>VK_VERTEX_INPUT_RATE_VERTEX</c> or <c>VK_VERTEX_INPUT_RATE_INSTANCE</c>.</returns>
    /// <exception cref="UnreachableException"><paramref name="mode"/> isn't a member.</exception>
    public static VkVertexInputRate ToInputRate(VertexStepMode mode) => mode switch
    {
        VertexStepMode.Vertex => VkVertexInputRate.Vertex,
        VertexStepMode.Instance => VkVertexInputRate.Instance,
        _ => throw Undefined(nameof(VertexStepMode), (int)mode),
    };

    private static UnreachableException Undefined(string type, int value) => new(string.Create(
        CultureInfo.InvariantCulture, $"{type} {value} isn't a member of its enum; the front end validates every value before the backend maps it."));
}
