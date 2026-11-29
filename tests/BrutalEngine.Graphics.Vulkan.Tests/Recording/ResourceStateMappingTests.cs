using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

public sealed class ResourceStateMappingTests
{
    // VkPipelineStageFlagBits2 (Vulkan specification; Brutal.Vulkan/Generated/Enums/VkPipelineStageFlags2.gen.cs).
    private const ulong StageNone = 0;
    private const ulong DrawIndirect = 0x2;
    private const ulong VertexShader = 0x8;
    private const ulong FragmentShader = 0x80;
    private const ulong EarlyFragmentTests = 0x100;
    private const ulong LateFragmentTests = 0x200;
    private const ulong ColorAttachmentOutput = 0x400;
    private const ulong ComputeShader = 0x800;
    private const ulong Copy = 0x1_0000_0000;
    private const ulong Blit = 0x4_0000_0000;
    private const ulong Clear = 0x8_0000_0000;
    private const ulong IndexInput = 0x10_0000_0000;
    private const ulong VertexAttributeInput = 0x20_0000_0000;

    // VkAccessFlagBits2 (Vulkan specification; Brutal.Vulkan/Generated/Enums/VkAccessFlags2.gen.cs).
    private const ulong AccessNone = 0;
    private const ulong IndirectCommandRead = 0x1;
    private const ulong IndexRead = 0x2;
    private const ulong VertexAttributeRead = 0x4;
    private const ulong UniformRead = 0x8;
    private const ulong ColorAttachmentRead = 0x80;
    private const ulong ColorAttachmentWrite = 0x100;
    private const ulong DepthStencilAttachmentRead = 0x200;
    private const ulong DepthStencilAttachmentWrite = 0x400;
    private const ulong TransferRead = 0x800;
    private const ulong TransferWrite = 0x1000;
    private const ulong ShaderSampledRead = 0x1_0000_0000;
    private const ulong ShaderStorageRead = 0x2_0000_0000;
    private const ulong ShaderStorageWrite = 0x4_0000_0000;

    // VkImageLayout (Vulkan specification; Brutal.Vulkan/Generated/Enums/VkImageLayout.gen.cs).
    private const int LayoutUndefined = 0;
    private const int General = 1;
    private const int ColorAttachmentOptimal = 2;
    private const int DepthStencilAttachmentOptimal = 3;
    private const int DepthStencilReadOnlyOptimal = 4;
    private const int ShaderReadOnlyOptimal = 5;
    private const int TransferSrcOptimal = 6;
    private const int TransferDstOptimal = 7;
    private const int PresentSrc = 1000001002;

    private static readonly ResourceState[] _shaderStates =
        [ResourceState.UniformRead, ResourceState.StorageRead, ResourceState.StorageReadWrite, ResourceState.SampledRead];

    // docs/design/graphics-vulkan.md section 10's table, copied as literals. The shader states are given the fragment
    // stage here; ShaderStates_UseGivenStages covers every stage set. A buffer-only state's "n/a" layout is UNDEFINED.
    public static TheoryData<ResourceState, ShaderStages, ulong, ulong, int> Table => new()
    {
        { ResourceState.Undefined, ShaderStages.None, StageNone, AccessNone, LayoutUndefined },
        { ResourceState.CopySource, ShaderStages.None, Copy, TransferRead, TransferSrcOptimal },
        { ResourceState.CopyDestination, ShaderStages.None, Copy | Clear | Blit, TransferWrite, TransferDstOptimal },
        { ResourceState.VertexBuffer, ShaderStages.None, VertexAttributeInput, VertexAttributeRead, LayoutUndefined },
        { ResourceState.IndexBuffer, ShaderStages.None, IndexInput, IndexRead, LayoutUndefined },
        { ResourceState.IndirectBuffer, ShaderStages.None, DrawIndirect, IndirectCommandRead, LayoutUndefined },
        { ResourceState.UniformRead, ShaderStages.Fragment, FragmentShader, UniformRead, LayoutUndefined },
        { ResourceState.StorageRead, ShaderStages.Fragment, FragmentShader, ShaderStorageRead, General },
        { ResourceState.StorageReadWrite, ShaderStages.Fragment, FragmentShader, ShaderStorageRead | ShaderStorageWrite, General },
        { ResourceState.SampledRead, ShaderStages.Fragment, FragmentShader, ShaderSampledRead, ShaderReadOnlyOptimal },
        { ResourceState.ColorTarget, ShaderStages.None, ColorAttachmentOutput, ColorAttachmentRead | ColorAttachmentWrite, ColorAttachmentOptimal },
        { ResourceState.DepthRead, ShaderStages.None, EarlyFragmentTests | LateFragmentTests, DepthStencilAttachmentRead, DepthStencilReadOnlyOptimal },
        { ResourceState.DepthReadWrite, ShaderStages.None, EarlyFragmentTests | LateFragmentTests, DepthStencilAttachmentRead | DepthStencilAttachmentWrite, DepthStencilAttachmentOptimal },
        { ResourceState.Present, ShaderStages.None, StageNone, AccessNone, PresentSrc },
    };

    // Every non-empty stage set, with the stage bits it must give.
    public static TheoryData<ShaderStages, ulong> StageSets => new()
    {
        { ShaderStages.Vertex, VertexShader },
        { ShaderStages.Fragment, FragmentShader },
        { ShaderStages.Compute, ComputeShader },
        { ShaderStages.Vertex | ShaderStages.Fragment, VertexShader | FragmentShader },
        { ShaderStages.Vertex | ShaderStages.Compute, VertexShader | ComputeShader },
        { ShaderStages.Fragment | ShaderStages.Compute, FragmentShader | ComputeShader },
        { ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, VertexShader | FragmentShader | ComputeShader },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void Get_MatchesTable(ResourceState state, ShaderStages stages, ulong expectedStages, ulong expectedAccess, int expectedLayout)
    {
        (VkPipelineStageFlags2 vkStages, VkAccessFlags2 access, VkImageLayout layout) = ResourceStateMapping.Get(state, stages);

        Assert.Equal(expectedStages, (ulong)vkStages);
        Assert.Equal(expectedAccess, (ulong)access);
        Assert.Equal(expectedLayout, (int)layout);
    }

    [Fact]
    public void Get_MatchesTable_CoversEveryMember()
    {
        Assert.Equal(Enum.GetValues<ResourceState>(), [.. Table.Select(row => row.Data.Item1)]);
    }

    [Fact]
    public void ShaderStates_UseGivenStages()
    {
        foreach ((ResourceState state, _, _, ulong expectedAccess, int expectedLayout) in Table.Select(row => row.Data).Where(row => _shaderStates.Contains(row.Item1)))
        {
            foreach ((ShaderStages stages, ulong expectedStages) in StageSets.Select(row => row.Data))
            {
                (VkPipelineStageFlags2 vkStages, VkAccessFlags2 access, VkImageLayout layout) = ResourceStateMapping.Get(state, stages);

                Assert.Equal(expectedStages, (ulong)vkStages);
                Assert.Equal(expectedAccess, (ulong)access);
                Assert.Equal(expectedLayout, (int)layout);
            }
        }
    }

    // The fixed states ignore the given stages: every stage set gives the table's row.
    [Fact]
    public void FixedStates_IgnoreGivenStages()
    {
        foreach ((ResourceState state, _, ulong expectedStages, ulong expectedAccess, int expectedLayout) in Table.Select(row => row.Data).Where(row => !_shaderStates.Contains(row.Item1)))
        {
            foreach ((ShaderStages stages, _) in StageSets.Select(row => row.Data))
            {
                (VkPipelineStageFlags2 vkStages, VkAccessFlags2 access, VkImageLayout layout) = ResourceStateMapping.Get(state, stages);

                Assert.Equal(expectedStages, (ulong)vkStages);
                Assert.Equal(expectedAccess, (ulong)access);
                Assert.Equal(expectedLayout, (int)layout);
            }
        }
    }

    [Theory]
    [InlineData(ResourceState.UniformRead)]
    [InlineData(ResourceState.StorageRead)]
    [InlineData(ResourceState.StorageReadWrite)]
    [InlineData(ResourceState.SampledRead)]
    public void ShaderState_NoStages_Throws(ResourceState state)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => ResourceStateMapping.Get(state, ShaderStages.None));

        Assert.Equal("stages", error.ParamName);
        Assert.Contains("needs at least one shader stage", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(14)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Get_UndefinedState_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => ResourceStateMapping.Get((ResourceState)value, ShaderStages.Fragment));

        Assert.Equal("state", error.ParamName);
    }

    // An undefined stage bit is rejected for a shader state and for a fixed state alike.
    [Theory]
    [InlineData(ResourceState.SampledRead, 1 << 3)]
    [InlineData(ResourceState.SampledRead, (1 << 3) | 1)]
    [InlineData(ResourceState.SampledRead, -1)]
    [InlineData(ResourceState.SampledRead, int.MinValue)]
    [InlineData(ResourceState.CopySource, 1 << 3)]
    [InlineData(ResourceState.CopySource, -1)]
    [InlineData(ResourceState.CopySource, int.MinValue)]
    public void Get_UndefinedStageBit_Throws(ResourceState state, int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => ResourceStateMapping.Get(state, (ShaderStages)value));

        Assert.Equal("stages", error.ParamName);
    }

    // The class documents that Get allocates nothing: every state with every non-empty stage set (and the fixed states
    // with none), each call made once before the measured window.
    [Fact]
    public void Get_AllocatesNothing()
    {
        ResourceState[] states = Enum.GetValues<ResourceState>();
        ulong checksum = GetAll(states);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += GetAll(states);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0ul, checksum);
    }

    private static ulong GetAll(ResourceState[] states)
    {
        ulong sum = 0;
        foreach (ResourceState state in states)
        {
            bool shader = state is ResourceState.UniformRead or ResourceState.StorageRead or ResourceState.StorageReadWrite or ResourceState.SampledRead;
            for (int stages = shader ? 1 : 0; stages <= 7; stages++)
            {
                (VkPipelineStageFlags2 vkStages, VkAccessFlags2 access, VkImageLayout layout) = ResourceStateMapping.Get(state, (ShaderStages)stages);
                sum += (ulong)vkStages + (ulong)access + (ulong)layout;
            }
        }

        return sum;
    }
}
