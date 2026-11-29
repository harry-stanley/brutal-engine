using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The depth mapping against literals from the Vulkan specification (the values BRUTAL's generated bindings carry,
/// <c>Brutal.Vulkan/Generated/Enums/VkCompareOp.gen.cs</c>, <c>VkStructureType.gen.cs</c> and
/// <c>Structs/VkPipelineDepthStencilStateCreateInfo.gen.cs</c>), never computed from the mapping. Every field of the
/// depth-stencil state is pinned here, because a validation layer can't tell a wrong but valid one.
/// </summary>
public sealed unsafe class DepthMappingTests
{
    // VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO.
    private const int DepthStencilStateType = 25;

    // VK_COMPARE_OP_NEVER 0, LESS 1, EQUAL 2, LESS_OR_EQUAL 3, GREATER 4, NOT_EQUAL 5, GREATER_OR_EQUAL 6, ALWAYS 7; each
    // with depth writes on and off.
    public static TheoryData<CompareFunction, int, bool> Rows => new()
    {
        { CompareFunction.Never, 0, true },
        { CompareFunction.Less, 1, false },
        { CompareFunction.Equal, 2, true },
        { CompareFunction.LessOrEqual, 3, false },
        { CompareFunction.LessOrEqual, 3, true },
        { CompareFunction.Greater, 4, true },
        { CompareFunction.NotEqual, 5, false },
        { CompareFunction.GreaterOrEqual, 6, true },
        { CompareFunction.Always, 7, false },
        { CompareFunction.Never, 0, false },
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void Map_CompareAndDepthState(CompareFunction compare, int expectedOp, bool write)
    {
        DepthState depth = new(TextureFormat.Depth32Float, write, compare);

        VkPipelineDepthStencilStateCreateInfo info = DepthMapping.Describe(depth);

        Assert.Equal(expectedOp, (int)DepthMapping.ToCompareOp(compare));
        Assert.Equal(DepthStencilStateType, Unsafe.As<VkPipelineDepthStencilStateCreateInfo, int>(ref info));
        Assert.True(info.Next == null);
        Assert.Equal(0, (int)info.Flags);
        Assert.True((bool)info.DepthTestEnable);
        Assert.Equal(write, (bool)info.DepthWriteEnable);
        Assert.Equal(expectedOp, (int)info.DepthCompareOp);
        Assert.False((bool)info.DepthBoundsTestEnable);
        Assert.False((bool)info.StencilTestEnable);
        AssertStencilUnused(info.Front);
        AssertStencilUnused(info.Back);
        Assert.Equal(0f, info.MinDepthBounds);
        Assert.Equal(1f, info.MaxDepthBounds);
    }

    // The table above lists every member, in declaration order (two of them twice, for both write settings), so every
    // defined value is accepted.
    [Fact]
    public void Map_CompareAndDepthState_CoversEveryMember()
    {
        Assert.Equal(Enum.GetValues<CompareFunction>(), Rows.Select(row => row.Data.Item1).Distinct());
    }

    // The depth format goes into the pipeline's rendering info, not into this state: both depth formats give the same
    // state, compared field by field (the structure's padding isn't part of it).
    [Fact]
    public void Describe_IgnoresTheFormat()
    {
        VkPipelineDepthStencilStateCreateInfo d16 = DepthMapping.Describe(new DepthState(TextureFormat.Depth16Unorm, true, CompareFunction.Greater));
        VkPipelineDepthStencilStateCreateInfo d32 = DepthMapping.Describe(new DepthState(TextureFormat.Depth32Float, true, CompareFunction.Greater));

        Assert.Equal(Fields(d16), Fields(d32));
        Assert.Equal((true, true, 4), ((bool)d16.DepthTestEnable, (bool)d16.DepthWriteEnable, (int)d16.DepthCompareOp));
    }

    // Every compare function, with both write settings, warmed up once, then measured: the class documents that nothing
    // allocates unless it throws.
    [Fact]
    public void Map_EveryValue_AllocatesNothing()
    {
        CompareFunction[] functions = Enum.GetValues<CompareFunction>();
        long checksum = Run(functions);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Run(functions);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Twice: the ops 0 to 7 (28) once directly and twice through the state, plus one write per function.
        Assert.Equal(2 * ((3 * 28) + 8), checksum);
    }

    private static long Run(CompareFunction[] functions)
    {
        long checksum = 0;
        for (int i = 0; i < functions.Length; i++)
        {
            checksum += (int)DepthMapping.ToCompareOp(functions[i]);
            for (int w = 0; w < 2; w++)
            {
                VkPipelineDepthStencilStateCreateInfo info = DepthMapping.Describe(new DepthState(TextureFormat.Depth32Float, w == 1, functions[i]));
                checksum += (int)info.DepthCompareOp + (info.DepthWriteEnable ? 1 : 0);
            }
        }

        return checksum;
    }

    private static void AssertStencilUnused(VkStencilOpState state)
    {
        Assert.Equal(
            (0, 0, 0, 0, 0, 0, 0),
            ((int)state.FailOp, (int)state.PassOp, (int)state.DepthFailOp, (int)state.CompareOp, state.CompareMask, state.WriteMask, state.Reference));
    }

    // The structure's 12 fields: the type, the chain, the flags, the five tests and ops, both stencil faces and both
    // bounds (Brutal.Vulkan/Generated/Structs/VkPipelineDepthStencilStateCreateInfo.gen.cs).
    private static object[] Fields(VkPipelineDepthStencilStateCreateInfo info) =>
    [
        Unsafe.As<VkPipelineDepthStencilStateCreateInfo, int>(ref info), (nint)info.Next, (int)info.Flags,
        (bool)info.DepthTestEnable, (bool)info.DepthWriteEnable, (int)info.DepthCompareOp, (bool)info.DepthBoundsTestEnable,
        (bool)info.StencilTestEnable, info.Front, info.Back, info.MinDepthBounds, info.MaxDepthBounds,
    ];
}
