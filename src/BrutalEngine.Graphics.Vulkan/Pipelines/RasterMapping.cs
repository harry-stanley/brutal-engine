using System;
using System.Globalization;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps primitive topology and raster state to Vulkan (docs/design/graphics-vulkan.md section 9): each
/// <see cref="PrimitiveTopology"/> to its <c>VK_PRIMITIVE_TOPOLOGY_*</c>, each <see cref="CullMode"/> to its
/// <c>VK_CULL_MODE_*</c> and each <see cref="FrontFace"/> to its <c>VK_FRONT_FACE_*</c>.
/// </summary>
/// <remarks>
/// <para>
/// The front face maps directly, clockwise to clockwise: every viewport has a negative height, which keeps on-screen
/// winding (section 9, "Coordinate conventions"). The interface has no polygon mode; pipeline creation fills triangles.
/// </para>
/// <para>
/// The front end has validated every value (docs/design/graphics.md section 7), so an undefined enum value is a bug in
/// the engine and throws <see cref="ArgumentOutOfRangeException"/>. Stateless and thread-safe; no member allocates unless it
/// throws.
/// </para>
/// </remarks>
internal static class RasterMapping
{
    /// <summary>Gets a primitive topology's Vulkan topology.</summary>
    /// <param name="topology">A <see cref="PrimitiveTopology"/> member.</param>
    /// <returns>The <c>VK_PRIMITIVE_TOPOLOGY_*</c> value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="topology"/> isn't a member.</exception>
    public static VkPrimitiveTopology ToTopology(PrimitiveTopology topology) => topology switch
    {
        PrimitiveTopology.TriangleList => VkPrimitiveTopology.TriangleList,
        PrimitiveTopology.TriangleStrip => VkPrimitiveTopology.TriangleStrip,
        PrimitiveTopology.LineList => VkPrimitiveTopology.LineList,
        PrimitiveTopology.LineStrip => VkPrimitiveTopology.LineStrip,
        _ => throw Undefined(nameof(topology), nameof(PrimitiveTopology), (int)topology),
    };

    /// <summary>Gets a cull mode's Vulkan cull mode.</summary>
    /// <param name="mode">A <see cref="CullMode"/> member.</param>
    /// <returns><c>VK_CULL_MODE_NONE</c>, <c>VK_CULL_MODE_FRONT_BIT</c> or <c>VK_CULL_MODE_BACK_BIT</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a member.</exception>
    public static VkCullModeFlags ToCullMode(CullMode mode) => mode switch
    {
        CullMode.None => VkCullModeFlags.None,
        CullMode.Front => VkCullModeFlags.FrontBit,
        CullMode.Back => VkCullModeFlags.BackBit,
        _ => throw Undefined(nameof(mode), nameof(CullMode), (int)mode),
    };

    /// <summary>Gets a front face's Vulkan front face.</summary>
    /// <param name="face">A <see cref="FrontFace"/> member.</param>
    /// <returns><c>VK_FRONT_FACE_COUNTER_CLOCKWISE</c> or <c>VK_FRONT_FACE_CLOCKWISE</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="face"/> isn't a member.</exception>
    public static VkFrontFace ToFrontFace(FrontFace face) => face switch
    {
        FrontFace.CounterClockwise => VkFrontFace.CounterClockwise,
        FrontFace.Clockwise => VkFrontFace.Clockwise,
        _ => throw Undefined(nameof(face), nameof(FrontFace), (int)face),
    };

    private static ArgumentOutOfRangeException Undefined(string paramName, string type, int value) => new(paramName, value, string.Create(
        CultureInfo.InvariantCulture, $"{type} {value} isn't a member of its enum; the front end validates every value before the backend maps it."));
}
