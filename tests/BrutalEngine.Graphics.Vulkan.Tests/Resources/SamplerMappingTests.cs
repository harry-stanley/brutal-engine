using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// The sampler mapping's tables against literals from the Vulkan specification (the values BRUTAL's generated enums
/// carry, <c>Brutal.Vulkan/Generated/Enums/VkFilter.gen.cs</c> and its neighbours), never computed from the mapping.
/// </summary>
public sealed unsafe class SamplerMappingTests
{
    // Every member of each enum, with its Vulkan value: FILTER_NEAREST 0, LINEAR 1; MIPMAP_MODE_NEAREST 0, LINEAR 1;
    // ADDRESS_MODE_REPEAT 0, MIRRORED_REPEAT 1, CLAMP_TO_EDGE 2, CLAMP_TO_BORDER 3; BORDER_COLOR_FLOAT_TRANSPARENT_BLACK
    // 0, FLOAT_OPAQUE_BLACK 2, FLOAT_OPAQUE_WHITE 4; COMPARE_OP_NEVER 0 to ALWAYS 7 in the same order as the enum.
    [Theory]
    [InlineData("filter", Filter.Nearest, 0)]
    [InlineData("filter", Filter.Linear, 1)]
    [InlineData("mipmap", Filter.Nearest, 0)]
    [InlineData("mipmap", Filter.Linear, 1)]
    [InlineData("address", AddressMode.ClampToEdge, 2)]
    [InlineData("address", AddressMode.Repeat, 0)]
    [InlineData("address", AddressMode.MirrorRepeat, 1)]
    [InlineData("address", AddressMode.ClampToBorder, 3)]
    [InlineData("border", BorderColor.TransparentBlack, 0)]
    [InlineData("border", BorderColor.OpaqueBlack, 2)]
    [InlineData("border", BorderColor.OpaqueWhite, 4)]
    [InlineData("compare", CompareFunction.Never, 0)]
    [InlineData("compare", CompareFunction.Less, 1)]
    [InlineData("compare", CompareFunction.Equal, 2)]
    [InlineData("compare", CompareFunction.LessOrEqual, 3)]
    [InlineData("compare", CompareFunction.Greater, 4)]
    [InlineData("compare", CompareFunction.NotEqual, 5)]
    [InlineData("compare", CompareFunction.GreaterOrEqual, 6)]
    [InlineData("compare", CompareFunction.Always, 7)]
    public void Map_EachEnum(string table, object value, int expected)
    {
        Assert.Equal(expected, Map(table, (int)value));
    }

    // The table above lists every member once.
    [Fact]
    public void Map_EachEnum_CoversEveryMember()
    {
        Assert.Equal((2, 4, 3, 8), (Enum.GetValues<Filter>().Length, Enum.GetValues<AddressMode>().Length, Enum.GetValues<BorderColor>().Length, Enum.GetValues<CompareFunction>().Length));
    }

    // Below each range and past its last member.
    [Theory]
    [InlineData("filter", -1, "filter")]
    [InlineData("filter", 2, "filter")]
    [InlineData("mipmap", -1, "filter")]
    [InlineData("mipmap", 2, "filter")]
    [InlineData("address", -1, "mode")]
    [InlineData("address", 4, "mode")]
    [InlineData("border", -1, "color")]
    [InlineData("border", 3, "color")]
    [InlineData("compare", -1, "function")]
    [InlineData("compare", 8, "function")]
    public void Map_Undefined_Throws(string table, int value, string parameter)
    {
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => Map(table, value)).ParamName);
    }

    // The feature, the device's limit and the request: enabled only with the feature and above 1, at most the limit.
    [Theory]
    [InlineData(true, 16f, 4f, true, 4f)]
    [InlineData(true, 16f, 16f, true, 16f)]
    [InlineData(true, 8f, 16f, true, 8f)]
    [InlineData(true, 16f, 1.5f, true, 1.5f)]
    [InlineData(true, 16f, 1f, false, 1f)]
    [InlineData(false, 16f, 4f, false, 1f)]
    [InlineData(false, 16f, 1f, false, 1f)]
    public void Anisotropy_ClampsAndDisables(bool feature, float limit, float requested, bool enable, float max)
    {
        GraphicsCapabilities capabilities = Capabilities(feature, limit);

        Assert.Equal((enable, max), SamplerMapping.Anisotropy(requested, capabilities));

        VkSamplerCreateInfo info = SamplerMapping.Describe(new SamplerDescription { MaxAnisotropy = requested }, capabilities);
        Assert.Equal((enable, max), ((bool)info.AnisotropyEnable, info.MaxAnisotropy));
    }

    [Fact]
    public void Describe_Description_FillsTheCreateInfo()
    {
        SamplerDescription description = new()
        {
            MinFilter = Filter.Linear,
            MipmapFilter = Filter.Linear,
            AddressU = AddressMode.Repeat,
            AddressV = AddressMode.MirrorRepeat,
            BorderColor = BorderColor.OpaqueWhite,
            MaxAnisotropy = 8,
            Compare = CompareFunction.GreaterOrEqual,
        };

        VkSamplerCreateInfo info = SamplerMapping.Describe(description, Capabilities(true, 16));

        // SAMPLER_CREATE_INFO 31 (sType, the first field, internal in BRUTAL); the mag filter NEAREST 0 and the min
        // filter LINEAR 1, so swapping them fails; U REPEAT 0, V MIRRORED_REPEAT 1, W CLAMP_TO_EDGE 2; LOD 0 to
        // VK_LOD_CLAMP_NONE 1000; FLOAT_OPAQUE_WHITE 4; COMPARE_OP_GREATER_OR_EQUAL 6.
        Assert.Equal(31, *(int*)&info);
        Assert.True(info.Next == null);
        Assert.Equal((0u, 0, 1, 1), ((uint)info.Flags, (int)info.MagFilter, (int)info.MinFilter, (int)info.MipmapMode));
        Assert.Equal((0, 1, 2), ((int)info.AddressModeU, (int)info.AddressModeV, (int)info.AddressModeW));
        Assert.Equal((0f, true, 8f), (info.MipLodBias, (bool)info.AnisotropyEnable, info.MaxAnisotropy));
        Assert.Equal((true, 6), ((bool)info.CompareEnable, (int)info.CompareOp));
        Assert.Equal((0f, 1000f, 4, false), (info.MinLod, info.MaxLod, (int)info.BorderColor, (bool)info.UnnormalizedCoordinates));
    }

    // Without a comparison, comparison is off (and its op NEVER 0); the defaults map to nearest and clamp to edge.
    [Fact]
    public void Describe_Defaults_DisableComparison()
    {
        VkSamplerCreateInfo info = SamplerMapping.Describe(new SamplerDescription(), Capabilities(true, 16));

        Assert.Equal((false, 0), ((bool)info.CompareEnable, (int)info.CompareOp));
        Assert.Equal((0, 0, 0, 2, 2), ((int)info.MagFilter, (int)info.MinFilter, (int)info.MipmapMode, (int)info.AddressModeU, (int)info.AddressModeV));
        Assert.Equal((false, 1f, 0), ((bool)info.AnisotropyEnable, info.MaxAnisotropy, (int)info.BorderColor));
    }

    [Fact]
    public void Describe_NullCapabilities_Throws()
    {
        Assert.Throws<ArgumentNullException>("capabilities", () => SamplerMapping.Describe(new SamplerDescription(), null!));
    }

    internal static GraphicsCapabilities Capabilities(bool anisotropy, float limit) => new()
    {
        Features = anisotropy ? GraphicsFeatures.SamplerAnisotropy : GraphicsFeatures.None,
        Limits = new GraphicsLimits { MaxSamplerAnisotropy = limit },
    };

    private static int Map(string table, int value) => table switch
    {
        "filter" => (int)SamplerMapping.ToFilter((Filter)value),
        "mipmap" => (int)SamplerMapping.ToMipmapMode((Filter)value),
        "address" => (int)SamplerMapping.ToAddressMode((AddressMode)value),
        "border" => (int)SamplerMapping.ToBorderColor((BorderColor)value),
        _ => (int)SamplerMapping.ToCompareOp((CompareFunction)value),
    };
}
