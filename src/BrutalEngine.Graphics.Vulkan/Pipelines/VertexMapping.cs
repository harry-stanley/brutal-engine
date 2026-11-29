using System;
using System.Globalization;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps vertex buffer layouts to Vulkan (docs/design/graphics-vulkan.md section 9): each <see cref="VertexFormat"/> to
/// its <c>VK_FORMAT_*</c> and byte size, each <see cref="VertexStepMode"/> to its <c>VK_VERTEX_INPUT_RATE_*</c>, and the
/// two vertex rules of the portability subset (section 3) to <see cref="ErrorKind.Unsupported"/>.
/// </summary>
/// <remarks>
/// <para>
/// The formats keep the interface's component types: the floats are <c>SFLOAT</c>, <see cref="VertexFormat.Unorm8x4"/>
/// is <c>R8G8B8A8_UNORM</c>, and the integers are <c>UINT</c> or <c>SINT</c> with their own component count.
/// </para>
/// <para>
/// The front end has validated every value (docs/design/graphics.md section 7), so an undefined enum value is a bug in
/// the engine and throws <see cref="ArgumentOutOfRangeException"/>. Stateless and thread-safe; no member allocates unless it
/// throws.
/// </para>
/// </remarks>
internal static class VertexMapping
{
    /// <summary>The message of <see cref="CheckPortability"/>'s error for an attribute that reaches past its buffer's stride.</summary>
    internal const string AttributePastStrideRestricted =
        "The device's portability subset doesn't let a vertex attribute reach past its buffer's stride (vertexAttributeAccessBeyondStride).";

    /// <summary>The message of <see cref="CheckPortability"/>'s error for a stride that isn't a multiple of the alignment.</summary>
    internal const string StrideAlignmentRestricted =
        "The device's portability subset needs every vertex buffer stride to be a multiple of minVertexInputBindingStrideAlignment.";

    /// <summary>Gets a vertex format's Vulkan format.</summary>
    /// <param name="format">A <see cref="VertexFormat"/> member.</param>
    /// <returns>The <c>VK_FORMAT_*</c> value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> isn't a member.</exception>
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
        _ => throw Undefined(nameof(format), nameof(VertexFormat), (int)format),
    };

    /// <summary>Gets a vertex format's size in bytes, as each <see cref="VertexFormat"/> member documents it.</summary>
    /// <param name="format">A <see cref="VertexFormat"/> member.</param>
    /// <returns>4, 8, 12 or 16.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> isn't a member.</exception>
    public static int SizeOf(VertexFormat format) => format switch
    {
        VertexFormat.Float32 or VertexFormat.Float16x2 or VertexFormat.Unorm8x4 or VertexFormat.Uint8x4
            or VertexFormat.Uint32 or VertexFormat.Sint32 => 4,
        VertexFormat.Float32x2 or VertexFormat.Float16x4 or VertexFormat.Uint32x2 => 8,
        VertexFormat.Float32x3 => 12,
        VertexFormat.Float32x4 => 16,
        _ => throw Undefined(nameof(format), nameof(VertexFormat), (int)format),
    };

    /// <summary>Gets a step mode's Vulkan input rate.</summary>
    /// <param name="mode">A <see cref="VertexStepMode"/> member.</param>
    /// <returns><c>VK_VERTEX_INPUT_RATE_VERTEX</c> or <c>VK_VERTEX_INPUT_RATE_INSTANCE</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a member.</exception>
    public static VkVertexInputRate ToInputRate(VertexStepMode mode) => mode switch
    {
        VertexStepMode.Vertex => VkVertexInputRate.Vertex,
        VertexStepMode.Instance => VkVertexInputRate.Instance,
        _ => throw Undefined(nameof(mode), nameof(VertexStepMode), (int)mode),
    };

    /// <summary>
    /// Checks vertex buffer layouts against the portability subset's vertex rules (docs/design/graphics-vulkan.md
    /// section 3), before the driver sees them.
    /// </summary>
    /// <param name="buffers">The pipeline's vertex buffer layouts, validated by the front end (strides and offsets 0 or more).</param>
    /// <param name="portability">The device's restrictions; <see cref="PortabilityRestrictions.None"/> restricts nothing.</param>
    /// <returns>
    /// Success, or <see cref="ErrorKind.Unsupported"/> for the first broken rule, buffer by buffer and the stride before
    /// the attributes: a stride that isn't a multiple of <see cref="PortabilityRestrictions.MinVertexInputBindingStrideAlignment"/>
    /// (<see cref="StrideAlignmentRestricted"/>; an alignment that isn't positive, as in <c>default</c>, rejects every
    /// stride), or, when <see cref="PortabilityRestrictions.VertexAttributeAccessBeyondStride"/> is
    /// <see langword="false"/>, an attribute whose offset plus format size is greater than its own buffer's stride
    /// (<see cref="AttributePastStrideRestricted"/>). Attribute formats are read only for that second rule.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">An attribute's format, read for the second rule, isn't a <see cref="VertexFormat"/> member (<c>buffers</c>).</exception>
    public static Result CheckPortability(ReadOnlySpan<VertexBufferLayout> buffers, in PortabilityRestrictions portability)
    {
        int alignment = portability.MinVertexInputBindingStrideAlignment;
        for (int b = 0; b < buffers.Length; b++)
        {
            int stride = buffers[b].Stride;
            if (alignment <= 0 || stride % alignment != 0)
            {
                return new EngineError(ErrorKind.Unsupported, StrideAlignmentRestricted);
            }

            if (!portability.VertexAttributeAccessBeyondStride && EndsPastStride(buffers[b].Attributes.Span, stride, nameof(buffers)))
            {
                return new EngineError(ErrorKind.Unsupported, AttributePastStrideRestricted);
            }
        }

        return Result.Success;
    }

    // Offsets are 0 or more (the front end checks them) and sizes at most 16, so the long sum can't overflow. An
    // undefined format throws against the caller's parameter, not SizeOf's.
    private static bool EndsPastStride(ReadOnlySpan<VertexAttribute> attributes, int stride, string paramName)
    {
        for (int a = 0; a < attributes.Length; a++)
        {
            VertexFormat format = attributes[a].Format;
            if ((uint)format > (uint)VertexFormat.Sint32)
            {
                throw Undefined(paramName, nameof(VertexFormat), (int)format);
            }

            if ((long)attributes[a].Offset + SizeOf(format) > stride)
            {
                return true;
            }
        }

        return false;
    }

    private static ArgumentOutOfRangeException Undefined(string paramName, string type, int value) => new(paramName, value, string.Create(
        CultureInfo.InvariantCulture, $"{type} {value} isn't a member of its enum; the front end validates every value before the backend maps it."));
}
