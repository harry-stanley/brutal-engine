using System;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using CsCheck;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The shader-stage mapping to pipeline stages (docs/design/graphics-vulkan.md section 10) against literals from the
/// Vulkan specification (the values BRUTAL's generated enum carries, <c>Brutal.Vulkan/Generated/Enums/VkPipelineStageFlags2.gen.cs</c>),
/// never computed from the mapping.
/// </summary>
public sealed class StageMappingTests
{
    // VK_PIPELINE_STAGE_2_VERTEX_SHADER_BIT 0x8, FRAGMENT_SHADER_BIT 0x80, COMPUTE_SHADER_BIT 0x800; NONE 0. Every flag
    // set of the three stages.
    [Theory]
    [InlineData(ShaderStages.None, 0x0ul)]
    [InlineData(ShaderStages.Vertex, 0x8ul)]
    [InlineData(ShaderStages.Fragment, 0x80ul)]
    [InlineData(ShaderStages.Compute, 0x800ul)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment, 0x88ul)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Compute, 0x808ul)]
    [InlineData(ShaderStages.Fragment | ShaderStages.Compute, 0x880ul)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, 0x888ul)]
    public void Map_EveryCombination(ShaderStages stages, ulong expected)
    {
        Assert.Equal(expected, (ulong)StageMapping.ToPipelineStages(stages));
    }

    // The rows above are every flag set: the members are exactly three single bits.
    [Fact]
    public void Map_EveryCombination_CoversEveryFlagSet()
    {
        Assert.Equal([ShaderStages.None, ShaderStages.Vertex, ShaderStages.Fragment, ShaderStages.Compute], Enum.GetValues<ShaderStages>());
    }

    // Any set with a bit outside the three members, alone or next to defined ones, each of bits 3 to 31 drawn evenly
    // (bit 31 is int.MinValue), throws; the stages it carries don't matter.
    [Fact]
    public void Map_UndefinedBit_Throws_Property()
    {
        Gen.Select(Gen.Int[0, 7], Gen.Int[3, 31], Gen.Int).Sample((defined, bit, noise) =>
        {
            int value = defined | (1 << bit) | (noise & ~7 & ~(1 << bit));
            Assert.Equal("stages", Assert.Throws<ArgumentOutOfRangeException>(() => StageMapping.ToPipelineStages((ShaderStages)value)).ParamName);
        });
    }

    // Every flag set, warmed up once, then measured: the class documents that nothing allocates unless it throws.
    [Fact]
    public void Map_EveryCombination_AllocatesNothing()
    {
        ulong checksum = Run();

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Twice: each bit is in four of the eight sets.
        Assert.Equal(2ul * 4 * 0x888, checksum);
    }

    private static ulong Run()
    {
        ulong checksum = 0;
        for (int stages = 0; stages < 8; stages++)
        {
            checksum += (ulong)StageMapping.ToPipelineStages((ShaderStages)stages);
        }

        return checksum;
    }
}
