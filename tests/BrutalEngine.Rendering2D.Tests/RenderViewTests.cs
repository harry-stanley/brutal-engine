using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class RenderViewTests
{
    [Fact]
    public void Target_Equality()
    {
        var first = RenderTarget2D.Swapchain(Swapchain(0x1_0000_0002));
        var same = RenderTarget2D.Swapchain(Swapchain(0x1_0000_0002));

        // Another generation of the same slot, then another slot.
        RenderTarget2D[] others = [default, RenderTarget2D.Swapchain(Swapchain(0x2_0000_0002)), RenderTarget2D.Swapchain(Swapchain(0x1_0000_0003))];

        Assert.True(first.Equals(same) && first.Equals((object)same) && first == same);
        Assert.False(first != same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.All(others, other => Assert.False(first.Equals(other) || first.Equals((object)other) || first == other));
        Assert.All(others, other => Assert.True(first != other));
        Assert.All(others, other => Assert.NotEqual(first.GetHashCode(), other.GetHashCode()));
        Assert.False(first.Equals(Swapchain(0x1_0000_0002)));
        Assert.Equal(default, default(RenderTarget2D));
    }

    [Fact]
    public void Target_Swapchain_HoldsItsHandle()
    {
        var target = RenderTarget2D.Swapchain(Swapchain(0x1_0000_0002));

        Assert.True(target.IsSwapchain);
        Assert.Equal(Swapchain(0x1_0000_0002), target.SwapchainHandle);
        Assert.Equal(("RenderTarget2D(Swapchain(2:1))", "RenderTarget2D(none)"), (target.ToString(), default(RenderTarget2D).ToString()));
    }

    [Fact]
    public void Target_WithoutASwapchain_Throws()
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => RenderTarget2D.Swapchain(default));
        Assert.Equal("swapchain", e.ParamName);

        Assert.False(default(RenderTarget2D).IsSwapchain);
        Assert.Throws<InvalidOperationException>(() => default(RenderTarget2D).SwapchainHandle);
    }

    [Fact]
    public void View_Defaults()
    {
        using FramePacket2D packet = new(new FramePacket2DOptions { InitialCapacity = 1 });
        RenderView2D view = new()
        {
            Camera = Camera2D.Default,
            Target = RenderTarget2D.Swapchain(Swapchain(1)),
            Packet = packet,
        };

        Assert.True(view.Viewport.IsEmpty);
        Assert.Equal((default, 0UL, null, 0, default), (view.Viewport, view.Layers, view.Clear, view.Order, view.Label));

        // One row for the two records' equality: every property counts, the packet by reference.
        Assert.Equal(view, view with { });
        using FramePacket2D other = new(new FramePacket2DOptions { InitialCapacity = 1 });
        Assert.NotEqual(view, view with { Packet = other });
        Assert.NotEqual(view, view with { Camera = Camera2D.Default with { Zoom = 2f } });
        SwapchainFrame2D frame = new(Swapchain(1), new SwapchainImage { Width = 4 });
        Assert.Equal(frame, new SwapchainFrame2D(Swapchain(1), new SwapchainImage { Width = 4 }));
        Assert.NotEqual(frame, frame with { Swapchain = Swapchain(2) });
    }

    // A handle as a device would issue it: a slot index in the low half, a generation in the high one.
    private static SwapchainHandle Swapchain(ulong value) => Unsafe.BitCast<ulong, SwapchainHandle>(value);
}
