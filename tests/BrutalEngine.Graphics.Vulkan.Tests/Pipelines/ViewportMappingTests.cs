using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using CsCheck;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

public sealed class ViewportMappingTests
{
    // Any rectangle and depth range, special values included (CsCheck's float generator draws NaN, infinities, zeros
    // and subnormals): x, width and the depths are copied bit for bit, y moves to the bottom edge (Y + Height) and the
    // height is negated (docs/design/graphics-vulkan.md section 9, "Coordinate conventions").
    [Fact]
    public void ToVk_NegativeHeight()
    {
        Gen.Select(Gen.Float, Gen.Float, Gen.Float, Gen.Float, Gen.Float, Gen.Float).Sample((x, y, width, height, minDepth, maxDepth) =>
        {
            var viewport = new Viewport(x, y, width, height, minDepth, maxDepth);

            VkViewport vk = ViewportMapping.ToVk(viewport);

            Assert.Equal(Bits(x), Bits(vk.X));
            Assert.Equal(Bits(y + height), Bits(vk.Y));
            Assert.Equal(Bits(width), Bits(vk.Width));
            Assert.Equal(Bits(-height), Bits(vk.Height));
            Assert.Equal(Bits(minDepth), Bits(vk.MinDepth));
            Assert.Equal(Bits(maxDepth), Bits(vk.MaxDepth));
        });
    }

    [Fact]
    public void ToVk_Viewport_ShiftsOriginToTheBottomEdge()
    {
        VkViewport vk = ViewportMapping.ToVk(new Viewport(10, 20, 640, 480, 0.25f, 0.75f));

        Assert.Equal(10f, vk.X);
        Assert.Equal(500f, vk.Y);
        Assert.Equal(640f, vk.Width);
        Assert.Equal(-480f, vk.Height);
        Assert.Equal(0.25f, vk.MinDepth);
        Assert.Equal(0.75f, vk.MaxDepth);
    }

    // The constructor's default depth range, 0 to 1, the convention's depth range.
    [Fact]
    public void ToVk_DefaultDepthRange_IsZeroToOne()
    {
        VkViewport vk = ViewportMapping.ToVk(new Viewport(0, 0, 800, 600));

        Assert.Equal(0f, vk.X);
        Assert.Equal(600f, vk.Y);
        Assert.Equal(800f, vk.Width);
        Assert.Equal(-600f, vk.Height);
        Assert.Equal(0f, vk.MinDepth);
        Assert.Equal(1f, vk.MaxDepth);
    }

    [Fact]
    public void ToVk_Scissor_IsUnchanged()
    {
        Gen.Select(Gen.Int, Gen.Int, Gen.Int, Gen.Int).Sample((x, y, width, height) =>
        {
            VkRect2D vk = ViewportMapping.ToVk(new ScissorRect(x, y, width, height));

            Assert.Equal(x, vk.Offset.X);
            Assert.Equal(y, vk.Offset.Y);
            Assert.Equal(width, vk.Extent.Width);
            Assert.Equal(height, vk.Extent.Height);
        });
    }

    // Four distinct values, so a swapped offset or extent shows; the scissor keeps the top-left origin.
    [Fact]
    public void ToVk_Scissor_KeepsTopLeftOrigin()
    {
        VkRect2D vk = ViewportMapping.ToVk(new ScissorRect(3, 5, 640, 480));

        Assert.Equal(3, vk.Offset.X);
        Assert.Equal(5, vk.Offset.Y);
        Assert.Equal(640, vk.Extent.Width);
        Assert.Equal(480, vk.Extent.Height);
    }

    // The class documents that no member allocates: both mappings, each called once before the measured window.
    [Fact]
    public void Members_AllocateNothing()
    {
        var viewport = new Viewport(1, 2, 3, 4);
        var scissor = new ScissorRect(1, 2, 3, 4);
        float checksum = ViewportMapping.ToVk(viewport).Y + ViewportMapping.ToVk(scissor).Extent.Height;

        long before = GC.GetAllocatedBytesForCurrentThread();
        checksum += ViewportMapping.ToVk(viewport).Y + ViewportMapping.ToVk(scissor).Extent.Height;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(20f, checksum);
    }

    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);
}
