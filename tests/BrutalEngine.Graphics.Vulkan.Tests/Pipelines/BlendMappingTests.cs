using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

public sealed class BlendMappingTests
{
    // Literals from the Vulkan specification's VkBlendFactor (as BRUTAL binds it,
    // Brutal.Vulkan/Generated/Enums/VkBlendFactor.gen.cs): ZERO 0, ONE 1, SRC_COLOR 2, ONE_MINUS_SRC_COLOR 3, DST_COLOR 4,
    // ONE_MINUS_DST_COLOR 5, SRC_ALPHA 6, ONE_MINUS_SRC_ALPHA 7, DST_ALPHA 8, ONE_MINUS_DST_ALPHA 9. The engine orders
    // its members differently (source alpha before destination color), so this isn't the identity.
    public static TheoryData<BlendFactor, int> Factors => new()
    {
        { BlendFactor.Zero, 0 },
        { BlendFactor.One, 1 },
        { BlendFactor.SourceColor, 2 },
        { BlendFactor.OneMinusSourceColor, 3 },
        { BlendFactor.SourceAlpha, 6 },
        { BlendFactor.OneMinusSourceAlpha, 7 },
        { BlendFactor.DestinationColor, 4 },
        { BlendFactor.OneMinusDestinationColor, 5 },
        { BlendFactor.DestinationAlpha, 8 },
        { BlendFactor.OneMinusDestinationAlpha, 9 },
    };

    // VkBlendOp (Brutal.Vulkan/Generated/Enums/VkBlendOp.gen.cs): ADD 0, SUBTRACT 1, REVERSE_SUBTRACT 2, MIN 3, MAX 4.
    public static TheoryData<BlendOperation, int> Operations => new()
    {
        { BlendOperation.Add, 0 },
        { BlendOperation.Subtract, 1 },
        { BlendOperation.ReverseSubtract, 2 },
        { BlendOperation.Min, 3 },
        { BlendOperation.Max, 4 },
    };

    // VkColorComponentFlagBits (Brutal.Vulkan/Generated/Enums/VkColorComponentFlags.gen.cs): R 0x1, G 0x2, B 0x4, A 0x8.
    // Every one of the 16 channel sets.
    public static TheoryData<ColorWriteMask, int> Masks => new()
    {
        { ColorWriteMask.None, 0x0 },
        { ColorWriteMask.Red, 0x1 },
        { ColorWriteMask.Green, 0x2 },
        { ColorWriteMask.Red | ColorWriteMask.Green, 0x3 },
        { ColorWriteMask.Blue, 0x4 },
        { ColorWriteMask.Red | ColorWriteMask.Blue, 0x5 },
        { ColorWriteMask.Green | ColorWriteMask.Blue, 0x6 },
        { ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue, 0x7 },
        { ColorWriteMask.Alpha, 0x8 },
        { ColorWriteMask.Red | ColorWriteMask.Alpha, 0x9 },
        { ColorWriteMask.Green | ColorWriteMask.Alpha, 0xA },
        { ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Alpha, 0xB },
        { ColorWriteMask.Blue | ColorWriteMask.Alpha, 0xC },
        { ColorWriteMask.Red | ColorWriteMask.Blue | ColorWriteMask.Alpha, 0xD },
        { ColorWriteMask.Green | ColorWriteMask.Blue | ColorWriteMask.Alpha, 0xE },
        { ColorWriteMask.All, 0xF },
    };

    [Fact]
    public void Map_Factors_Ops_Masks()
    {
        foreach ((BlendFactor factor, int expected) in Factors.Select(row => row.Data))
        {
            Assert.Equal(expected, (int)BlendMapping.MapFactor(factor));
        }

        foreach ((BlendOperation operation, int expected) in Operations.Select(row => row.Data))
        {
            Assert.Equal(expected, (int)BlendMapping.MapOperation(operation));
        }

        foreach ((ColorWriteMask mask, int expected) in Masks.Select(row => row.Data))
        {
            Assert.Equal(expected, (int)BlendMapping.MapWriteMask(mask));
        }
    }

    [Fact]
    public void Map_Factors_Ops_Masks_CoverEveryMember()
    {
        Assert.Equal(Enum.GetValues<BlendFactor>(), [.. Factors.Select(row => row.Data.Item1)]);
        Assert.Equal(Enum.GetValues<BlendOperation>(), [.. Operations.Select(row => row.Data.Item1)]);
        Assert.Equal(16, Masks.Select(row => row.Data.Item1).Distinct().Count());
        Assert.All(Masks, row => Assert.Equal(0, (int)row.Data.Item1 & ~(int)ColorWriteMask.All));
    }

    // AC1's portability rule (constant-alpha factors are Unsupported) has nothing to apply to while the interface exposes
    // no constant factor: a constant factor added to BlendFactor fails here, so its author adds that rule too
    // (PortabilityRestrictions.ConstantAlphaColorBlendFactors).
    [Fact]
    public void Factors_HaveNoConstantFactor()
    {
        string[] expected =
        [
            "Zero", "One", "SourceColor", "OneMinusSourceColor", "SourceAlpha", "OneMinusSourceAlpha", "DestinationColor",
            "OneMinusDestinationColor", "DestinationAlpha", "OneMinusDestinationAlpha",
        ];

        Assert.Equal(expected, Enum.GetNames<BlendFactor>());
        Assert.Equal(Enumerable.Range(0, 10), Enum.GetValues<BlendFactor>().Select(factor => (int)factor));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void MapFactor_UndefinedFactor_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BlendMapping.MapFactor((BlendFactor)value));

        Assert.Equal("factor", error.ParamName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void MapOperation_UndefinedOperation_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BlendMapping.MapOperation((BlendOperation)value));

        Assert.Equal("operation", error.ParamName);
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x10 | 0x1)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void MapWriteMask_UndefinedBit_Throws(int value)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BlendMapping.MapWriteMask((ColorWriteMask)value));

        Assert.Equal("mask", error.ParamName);
    }

    // Six distinct factors and two distinct operations, so a swapped source and destination, or color and alpha, shows.
    [Fact]
    public void ToVk_Blended_MapsEveryField()
    {
        var target = new ColorTargetState(
            TextureFormat.Rgba8Unorm,
            new BlendState(
                new(BlendFactor.SourceColor, BlendFactor.OneMinusDestinationAlpha, BlendOperation.Subtract),
                new(BlendFactor.DestinationColor, BlendFactor.OneMinusSourceAlpha, BlendOperation.Max)),
            ColorWriteMask.Red | ColorWriteMask.Blue);

        VkPipelineColorBlendAttachmentState state = BlendMapping.ToVk(target);

        Assert.Equal(1, RawBool(state.BlendEnable));
        Assert.Equal(2, (int)state.SrcColorBlendFactor);
        Assert.Equal(9, (int)state.DstColorBlendFactor);
        Assert.Equal(1, (int)state.ColorBlendOp);
        Assert.Equal(4, (int)state.SrcAlphaBlendFactor);
        Assert.Equal(7, (int)state.DstAlphaBlendFactor);
        Assert.Equal(4, (int)state.AlphaBlendOp);
        Assert.Equal(0x5, (int)state.ColorWriteMask);
    }

    [Fact]
    public void ToVk_AlphaBlendingPreset_MapsEveryField()
    {
        VkPipelineColorBlendAttachmentState state = BlendMapping.ToVk(new ColorTargetState(TextureFormat.Bgra8Unorm, BlendState.AlphaBlending));

        Assert.Equal(1, RawBool(state.BlendEnable));
        Assert.Equal(6, (int)state.SrcColorBlendFactor);
        Assert.Equal(7, (int)state.DstColorBlendFactor);
        Assert.Equal(0, (int)state.ColorBlendOp);
        Assert.Equal(1, (int)state.SrcAlphaBlendFactor);
        Assert.Equal(7, (int)state.DstAlphaBlendFactor);
        Assert.Equal(0, (int)state.AlphaBlendOp);
        Assert.Equal(0xF, (int)state.ColorWriteMask);
    }

    [Fact]
    public void ToVk_Unblended_DisablesBlendingWithPassThroughValues()
    {
        VkPipelineColorBlendAttachmentState state = BlendMapping.ToVk(new ColorTargetState(TextureFormat.Rgba8Unorm, null, ColorWriteMask.Green | ColorWriteMask.Alpha));

        Assert.Equal(0, RawBool(state.BlendEnable));
        Assert.Equal(1, (int)state.SrcColorBlendFactor);
        Assert.Equal(0, (int)state.DstColorBlendFactor);
        Assert.Equal(0, (int)state.ColorBlendOp);
        Assert.Equal(1, (int)state.SrcAlphaBlendFactor);
        Assert.Equal(0, (int)state.DstAlphaBlendFactor);
        Assert.Equal(0, (int)state.AlphaBlendOp);
        Assert.Equal(0xA, (int)state.ColorWriteMask);
    }

    // default(ColorTargetState) has no blend state and writes nothing (the record's documented zero value).
    [Fact]
    public void ToVk_Default_WritesNothingUnblended()
    {
        VkPipelineColorBlendAttachmentState state = BlendMapping.ToVk(default);

        Assert.Equal(0, RawBool(state.BlendEnable));
        Assert.Equal(0x0, (int)state.ColorWriteMask);
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(-1)]
    public void ToVk_UndefinedWriteMask_Throws(int value)
    {
        var target = new ColorTargetState(TextureFormat.Rgba8Unorm, null, (ColorWriteMask)value);

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BlendMapping.ToVk(target));

        Assert.Equal("mask", error.ParamName);
    }

    // One undefined value per blend field, so a field the builder forgets to map (or copies by cast) shows.
    [Theory]
    [InlineData(0, "factor")]
    [InlineData(1, "factor")]
    [InlineData(2, "operation")]
    [InlineData(3, "factor")]
    [InlineData(4, "factor")]
    [InlineData(5, "operation")]
    public void ToVk_UndefinedBlendField_Throws(int field, string parameter)
    {
        var good = new BlendComponent(BlendFactor.One, BlendFactor.Zero);
        const BlendFactor BadFactor = (BlendFactor)(-1);
        const BlendOperation BadOperation = (BlendOperation)(-1);
        (BlendComponent color, BlendComponent alpha) = field switch
        {
            0 => (good with { Source = BadFactor }, good),
            1 => (good with { Destination = BadFactor }, good),
            2 => (good with { Operation = BadOperation }, good),
            3 => (good, good with { Source = BadFactor }),
            4 => (good, good with { Destination = BadFactor }),
            _ => (good, good with { Operation = BadOperation }),
        };

        var target = new ColorTargetState(TextureFormat.Rgba8Unorm, new BlendState(color, alpha));

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => BlendMapping.ToVk(target));

        Assert.Equal(parameter, error.ParamName);
    }

    // The class documents that no member allocates: every factor, operation and mask through its own mapping, and
    // ToVk blended and unblended, each called once before the measured window.
    [Fact]
    public void Members_AllocateNothing()
    {
        BlendFactor[] factors = Enum.GetValues<BlendFactor>();
        BlendOperation[] operations = Enum.GetValues<BlendOperation>();
        var blended = new ColorTargetState(TextureFormat.Rgba8Unorm, BlendState.PremultipliedAlpha);
        var unblended = new ColorTargetState(TextureFormat.Rgba8Unorm, null);
        long checksum = MapAll(factors, operations, blended, unblended);

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += MapAll(factors, operations, blended, unblended);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long MapAll(BlendFactor[] factors, BlendOperation[] operations, in ColorTargetState blended, in ColorTargetState unblended)
    {
        long sum = 0;
        foreach (BlendFactor factor in factors)
        {
            sum += (long)BlendMapping.MapFactor(factor);
        }

        foreach (BlendOperation operation in operations)
        {
            sum += (long)BlendMapping.MapOperation(operation);
        }

        for (int mask = 0; mask <= (int)ColorWriteMask.All; mask++)
        {
            sum += (long)BlendMapping.MapWriteMask((ColorWriteMask)mask);
        }

        sum += (long)BlendMapping.ToVk(blended).DstAlphaBlendFactor + RawBool(BlendMapping.ToVk(blended).BlendEnable);
        sum += (long)BlendMapping.ToVk(unblended).SrcColorBlendFactor;
        return sum;
    }

    // VK_TRUE is 1 and VK_FALSE 0 (Vulkan specification, VkBool32); Bool32 holds the raw int.
    private static int RawBool(Bool32 value) => Unsafe.As<Bool32, int>(ref value);
}
