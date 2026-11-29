using System;
using System.Linq;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The vertex mapping's tables against literals from the Vulkan specification (the values BRUTAL's generated enums carry,
/// <c>Brutal.Vulkan/Generated/Enums/VkFormat.gen.cs</c> and <c>VkVertexInputRate.gen.cs</c>) and the byte sizes the
/// render interface documents on each <see cref="VertexFormat"/> member, never computed from the mapping.
/// </summary>
public sealed class VertexMappingTests
{
    // VK_FORMAT_R32_SFLOAT 100, R32G32_SFLOAT 103, R32G32B32_SFLOAT 106, R32G32B32A32_SFLOAT 109, R16G16_SFLOAT 83,
    // R16G16B16A16_SFLOAT 97, R8G8B8A8_UNORM 37, R8G8B8A8_UINT 41, R32_UINT 98, R32G32_UINT 101, R32_SINT 99. The sizes
    // are the ones VertexFormat's members document (4 bytes per 32-bit component, 2 per 16-bit, 1 per 8-bit).
    public static TheoryData<VertexFormat, int, int> Formats => new()
    {
        { VertexFormat.Float32, 100, 4 },
        { VertexFormat.Float32x2, 103, 8 },
        { VertexFormat.Float32x3, 106, 12 },
        { VertexFormat.Float32x4, 109, 16 },
        { VertexFormat.Float16x2, 83, 4 },
        { VertexFormat.Float16x4, 97, 8 },
        { VertexFormat.Unorm8x4, 37, 4 },
        { VertexFormat.Uint8x4, 41, 4 },
        { VertexFormat.Uint32, 98, 4 },
        { VertexFormat.Uint32x2, 101, 8 },
        { VertexFormat.Sint32, 99, 4 },
    };

    // VK_VERTEX_INPUT_RATE_VERTEX 0, INSTANCE 1.
    public static TheoryData<VertexStepMode, int> StepModes => new()
    {
        { VertexStepMode.Vertex, 0 },
        { VertexStepMode.Instance, 1 },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Map_EveryFormat(VertexFormat format, int expectedFormat, int expectedSize)
    {
        Assert.Equal(expectedFormat, (int)VertexMapping.ToFormat(format));
        Assert.Equal(expectedSize, VertexMapping.SizeOf(format));
    }

    // The table above lists every member once, so every defined value is accepted.
    [Fact]
    public void Map_EveryFormat_CoversEveryMember()
    {
        VertexFormat[] covered = [.. Formats.Select(row => row.Data.Item1)];

        Assert.Equal(Enum.GetValues<VertexFormat>(), covered);
    }

    [Theory]
    [MemberData(nameof(StepModes))]
    public void ToInputRate_EveryStepMode(VertexStepMode mode, int expected)
    {
        Assert.Equal(expected, (int)VertexMapping.ToInputRate(mode));
    }

    [Fact]
    public void ToInputRate_EveryStepMode_CoversEveryMember()
    {
        VertexStepMode[] covered = [.. StepModes.Select(row => row.Data.Item1)];

        Assert.Equal(Enum.GetValues<VertexStepMode>(), covered);
    }

    // Every member, warmed up once, then measured: the class documents that nothing allocates unless it throws.
    [Fact]
    public void Map_EveryValue_AllocatesNothing()
    {
        VertexFormat[] formats = Enum.GetValues<VertexFormat>();
        VertexStepMode[] modes = Enum.GetValues<VertexStepMode>();
        long checksum = Run(formats, modes);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += Run(formats, modes);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Twice: the Vulkan formats (974) and sizes (76), and the input rates (1).
        Assert.Equal(2 * (974 + 76 + 1), checksum);
    }

    private static long Run(VertexFormat[] formats, VertexStepMode[] modes)
    {
        long checksum = 0;
        for (int i = 0; i < formats.Length; i++)
        {
            checksum += (int)VertexMapping.ToFormat(formats[i]) + VertexMapping.SizeOf(formats[i]);
        }

        for (int i = 0; i < modes.Length; i++)
        {
            checksum += (int)VertexMapping.ToInputRate(modes[i]);
        }

        return checksum;
    }
}
