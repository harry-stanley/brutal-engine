using System;
using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Resources;

/// <summary>
/// Maps a <see cref="SamplerDescription"/> to the <c>VkSamplerCreateInfo</c> the sampler factory creates
/// (docs/design/graphics-vulkan.md section 17, G7): each enum to its Vulkan value, and anisotropy to what the device
/// allows.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Filter"/> maps to <c>VK_FILTER_*</c> for the min and mag filters and to <c>VK_SAMPLER_MIPMAP_MODE_*</c>
/// for the mipmap filter; <see cref="AddressMode"/> to <c>VK_SAMPLER_ADDRESS_MODE_*</c> (<see cref="AddressMode.MirrorRepeat"/>
/// is <c>MIRRORED_REPEAT</c>); <see cref="BorderColor"/> to the <c>VK_BORDER_COLOR_FLOAT_*</c> colours, since a sampler
/// doesn't know the format it samples; <see cref="CompareFunction"/> to <c>VK_COMPARE_OP_*</c>.
/// </para>
/// <para>
/// So <see cref="AddressMode.ClampToBorder"/> gives the named border only on float-sampled textures: the unorm, sRGB and
/// float formats and the depth formats. On the integer formats (<see cref="TextureFormat.R32Uint"/>,
/// <see cref="TextureFormat.Rgba8Uint"/>) a border texel is undefined, because Vulkan pairs a float border colour with
/// float formats only (Vulkan specification, "Image Operations", "Instruction/Sampler/Image View Validation"); sample
/// integer textures with another address mode.
/// </para>
/// <para>
/// Textures are 2D, so <c>addressModeW</c> is <c>CLAMP_TO_EDGE</c>, which no lookup reaches. The level of detail spans
/// every mip level the view has (<c>minLod</c> 0, <c>maxLod</c> <c>VK_LOD_CLAMP_NONE</c>), with no bias, and
/// coordinates are normalised.
/// </para>
/// <para>Stateless and thread-safe.</para>
/// </remarks>
internal static class SamplerMapping
{
    /// <summary>Gets a filter's Vulkan filter.</summary>
    /// <param name="filter">A <see cref="Filter"/> member.</param>
    /// <returns><c>VK_FILTER_NEAREST</c> or <c>VK_FILTER_LINEAR</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="filter"/> isn't a member.</exception>
    public static VkFilter ToFilter(Filter filter) => filter switch
    {
        Filter.Nearest => VkFilter.Nearest,
        Filter.Linear => VkFilter.Linear,
        _ => throw Undefined(nameof(filter), (int)filter),
    };

    /// <summary>Gets a mipmap filter's Vulkan mipmap mode.</summary>
    /// <param name="filter">A <see cref="Filter"/> member.</param>
    /// <returns><c>VK_SAMPLER_MIPMAP_MODE_NEAREST</c> or <c>VK_SAMPLER_MIPMAP_MODE_LINEAR</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="filter"/> isn't a member.</exception>
    public static VkSamplerMipmapMode ToMipmapMode(Filter filter) => filter switch
    {
        Filter.Nearest => VkSamplerMipmapMode.Nearest,
        Filter.Linear => VkSamplerMipmapMode.Linear,
        _ => throw Undefined(nameof(filter), (int)filter),
    };

    /// <summary>Gets an address mode's Vulkan address mode.</summary>
    /// <param name="mode">An <see cref="AddressMode"/> member.</param>
    /// <returns>The <c>VK_SAMPLER_ADDRESS_MODE_*</c> value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> isn't a member.</exception>
    public static VkSamplerAddressMode ToAddressMode(AddressMode mode) => mode switch
    {
        AddressMode.ClampToEdge => VkSamplerAddressMode.ClampToEdge,
        AddressMode.Repeat => VkSamplerAddressMode.Repeat,
        AddressMode.MirrorRepeat => VkSamplerAddressMode.MirroredRepeat,
        AddressMode.ClampToBorder => VkSamplerAddressMode.ClampToBorder,
        _ => throw Undefined(nameof(mode), (int)mode),
    };

    /// <summary>Gets a border colour's Vulkan border colour.</summary>
    /// <param name="color">A <see cref="BorderColor"/> member.</param>
    /// <returns>The <c>VK_BORDER_COLOR_FLOAT_*</c> value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="color"/> isn't a member.</exception>
    public static VkBorderColor ToBorderColor(BorderColor color) => color switch
    {
        BorderColor.TransparentBlack => VkBorderColor.FloatTransparentBlack,
        BorderColor.OpaqueBlack => VkBorderColor.FloatOpaqueBlack,
        BorderColor.OpaqueWhite => VkBorderColor.FloatOpaqueWhite,
        _ => throw Undefined(nameof(color), (int)color),
    };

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
        _ => throw Undefined(nameof(function), (int)function),
    };

    /// <summary>Gets the anisotropy a sampler is created with.</summary>
    /// <param name="requested">The description's <see cref="SamplerDescription.MaxAnisotropy"/>.</param>
    /// <param name="capabilities">The device's enabled features and limits.</param>
    /// <returns>
    /// Enabled, with <paramref name="requested"/> clamped to <see cref="GraphicsLimits.MaxSamplerAnisotropy"/>, when the
    /// device enabled <see cref="GraphicsFeatures.SamplerAnisotropy"/> and <paramref name="requested"/> is above 1;
    /// otherwise disabled, with 1.
    /// </returns>
    public static (bool Enable, float Max) Anisotropy(float requested, GraphicsCapabilities capabilities)
    {
        bool enable = (capabilities.Features & GraphicsFeatures.SamplerAnisotropy) != 0 && requested > 1;
        return enable ? (true, Math.Min(requested, capabilities.Limits.MaxSamplerAnisotropy)) : (false, 1);
    }

    /// <summary>Describes a sampler, as the remarks give it.</summary>
    /// <param name="description">The description, already validated by the front end.</param>
    /// <param name="capabilities">The device's enabled features and limits, for <see cref="Anisotropy"/>.</param>
    /// <returns>The create info.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="capabilities"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A value isn't a member of its enum.</exception>
    public static VkSamplerCreateInfo Describe(in SamplerDescription description, GraphicsCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        (bool anisotropic, float maxAnisotropy) = Anisotropy(description.MaxAnisotropy, capabilities);
        CompareFunction? compare = description.Compare;
        return new VkSamplerCreateInfo
        {
            MagFilter = ToFilter(description.MagFilter),
            MinFilter = ToFilter(description.MinFilter),
            MipmapMode = ToMipmapMode(description.MipmapFilter),
            AddressModeU = ToAddressMode(description.AddressU),
            AddressModeV = ToAddressMode(description.AddressV),
            AddressModeW = VkSamplerAddressMode.ClampToEdge,
            AnisotropyEnable = anisotropic,
            MaxAnisotropy = maxAnisotropy,
            CompareEnable = compare.HasValue,
            CompareOp = compare.HasValue ? ToCompareOp(compare.Value) : VkCompareOp.Never,
            MinLod = 0,
            MaxLod = VK.LOD_CLAMP_NONE,
            BorderColor = ToBorderColor(description.BorderColor),
        };
    }

    private static ArgumentOutOfRangeException Undefined(string name, int value) => new(name, value, "Not a member of its enum.");
}
