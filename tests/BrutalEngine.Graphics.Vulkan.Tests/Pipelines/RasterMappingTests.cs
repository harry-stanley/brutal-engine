using System;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The raster mapping's tables against literals from the Vulkan specification (the values BRUTAL's generated enums
/// carry, <c>Brutal.Vulkan/Generated/Enums/VkPrimitiveTopology.gen.cs</c>, <c>VkCullModeFlags.gen.cs</c> and
/// <c>VkFrontFace.gen.cs</c>), never computed from the mapping.
/// </summary>
public sealed class RasterMappingTests
{
    // VK_PRIMITIVE_TOPOLOGY_LINE_LIST 1, LINE_STRIP 2, TRIANGLE_LIST 3, TRIANGLE_STRIP 4; VK_CULL_MODE_NONE 0,
    // FRONT_BIT 0x1, BACK_BIT 0x2; VK_FRONT_FACE_COUNTER_CLOCKWISE 0, CLOCKWISE 1 (docs/design/graphics-vulkan.md
    // section 9: the negative-height viewport keeps on-screen winding, so the front face maps directly).
    [Theory]
    [InlineData("topology", PrimitiveTopology.TriangleList, 3)]
    [InlineData("topology", PrimitiveTopology.TriangleStrip, 4)]
    [InlineData("topology", PrimitiveTopology.LineList, 1)]
    [InlineData("topology", PrimitiveTopology.LineStrip, 2)]
    [InlineData("cull", CullMode.None, 0)]
    [InlineData("cull", CullMode.Front, 1)]
    [InlineData("cull", CullMode.Back, 2)]
    [InlineData("front", FrontFace.CounterClockwise, 0)]
    [InlineData("front", FrontFace.Clockwise, 1)]
    public void Map_Topology_Cull_FrontFace(string table, object value, int expected)
    {
        Assert.Equal(expected, Map(table, (int)value));
    }

    // The table above lists every member once, so every defined value is accepted.
    [Fact]
    public void Map_Topology_Cull_FrontFace_CoversEveryMember()
    {
        Assert.Equal((4, 3, 2), (Enum.GetValues<PrimitiveTopology>().Length, Enum.GetValues<CullMode>().Length, Enum.GetValues<FrontFace>().Length));
    }

    // A raster state's two fields map independently: each combination gives its own pair.
    [Theory]
    [InlineData(CullMode.Back, FrontFace.Clockwise, 2, 1)]
    [InlineData(CullMode.Front, FrontFace.CounterClockwise, 1, 0)]
    [InlineData(CullMode.None, FrontFace.Clockwise, 0, 1)]
    public void Map_RasterState_EachField(CullMode cull, FrontFace front, int expectedCull, int expectedFront)
    {
        RasterState state = new(cull, front);

        Assert.Equal((expectedCull, expectedFront), ((int)RasterMapping.ToCullMode(state.CullMode), (int)RasterMapping.ToFrontFace(state.FrontFace)));
    }

    // Every member of the three enums, warmed up once, then measured: the class documents that nothing allocates unless
    // it throws.
    [Fact]
    public void Map_EveryValue_AllocatesNothing()
    {
        PrimitiveTopology[] topologies = Enum.GetValues<PrimitiveTopology>();
        CullMode[] culls = Enum.GetValues<CullMode>();
        FrontFace[] fronts = Enum.GetValues<FrontFace>();
        long checksum = Run(topologies, culls, fronts);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Run(topologies, culls, fronts);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Twice: topologies 1 + 2 + 3 + 4, cull modes 0 + 1 + 2, front faces 0 + 1.
        Assert.Equal(2 * (10 + 3 + 1), checksum);
    }

    internal static int Map(string table, int value) => table switch
    {
        "topology" => (int)RasterMapping.ToTopology((PrimitiveTopology)value),
        "cull" => (int)RasterMapping.ToCullMode((CullMode)value),
        "front" => (int)RasterMapping.ToFrontFace((FrontFace)value),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Not a raster table."),
    };

    private static long Run(PrimitiveTopology[] topologies, CullMode[] culls, FrontFace[] fronts)
    {
        long checksum = 0;
        for (int i = 0; i < topologies.Length; i++)
        {
            checksum += (int)RasterMapping.ToTopology(topologies[i]);
        }

        for (int i = 0; i < culls.Length; i++)
        {
            checksum += (int)RasterMapping.ToCullMode(culls[i]);
        }

        for (int i = 0; i < fronts.Length; i++)
        {
            checksum += (int)RasterMapping.ToFrontFace(fronts[i]);
        }

        return checksum;
    }
}
