using System;
using System.Linq;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

public sealed class BindingTypeMappingTests
{
    // Literals from the Vulkan specification's VkDescriptorType (as BRUTAL binds it,
    // Brutal.Vulkan/Generated/Enums/VkDescriptorType.gen.cs): SAMPLER 0, SAMPLED_IMAGE 2, STORAGE_IMAGE 3,
    // UNIFORM_BUFFER 6, STORAGE_BUFFER 7; COMBINED_IMAGE_SAMPLER (1) is never produced (section 8).
    public static TheoryData<BindingType, int> Types => new()
    {
        { BindingType.UniformBuffer, 6 },
        { BindingType.StorageBuffer, 7 },
        { BindingType.ReadOnlyStorageBuffer, 7 },
        { BindingType.SampledTexture, 2 },
        { BindingType.StorageTexture, 3 },
        { BindingType.Sampler, 0 },
    };

    [Theory]
    [MemberData(nameof(Types))]
    public void Map_EachType(BindingType type, int expected)
    {
        Assert.Equal(expected, (int)BindingTypeMapping.Map(type));
    }

    [Fact]
    public void Map_EachType_CoversEveryMember()
    {
        BindingType[] covered = [.. Types.Select(row => row.Data.Item1)];

        Assert.Equal(Enum.GetValues<BindingType>(), covered);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Map_UndefinedType_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BindingTypeMapping.Map((BindingType)value));

        Assert.Equal("type", error.ParamName);
    }

    // VK_SHADER_STAGE_VERTEX_BIT 0x1, FRAGMENT_BIT 0x10, COMPUTE_BIT 0x20 (Vulkan specification, VkShaderStageFlagBits).
    [Theory]
    [InlineData(ShaderStages.None, 0x0u)]
    [InlineData(ShaderStages.Vertex, 0x1u)]
    [InlineData(ShaderStages.Fragment, 0x10u)]
    [InlineData(ShaderStages.Compute, 0x20u)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment, 0x11u)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Compute, 0x21u)]
    [InlineData(ShaderStages.Fragment | ShaderStages.Compute, 0x30u)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, 0x31u)]
    public void MapStages_EachCombination(ShaderStages stages, uint expected)
    {
        Assert.Equal(expected, (uint)BindingTypeMapping.MapStages(stages));
    }

    [Theory]
    [InlineData(1 << 3)]
    [InlineData((1 << 3) | 1)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void MapStages_UndefinedBit_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BindingTypeMapping.MapStages((ShaderStages)value));

        Assert.Equal("stages", error.ParamName);
    }
}
