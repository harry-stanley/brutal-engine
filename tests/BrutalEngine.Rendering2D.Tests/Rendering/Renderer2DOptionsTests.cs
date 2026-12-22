using System;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

public sealed class Renderer2DOptionsTests
{
    [Fact]
    public void Defaults()
    {
        using RendererRig rig = new();
        Renderer2DOptions options = new() { Device = rig.Device, Logger = rig.Options.Logger };

        Assert.Null(options.Allocator);
        Assert.Equal(262_144, options.MaxInstancesPerFrame);
        Assert.Equal(32, options.MaxViews);
        Assert.Equal(Filter.Nearest, options.SpriteFilter);
        options.Validate();
    }

    [Theory]
    [InlineData("MaxInstancesPerFrame", -1, false)]
    [InlineData("MaxInstancesPerFrame", 0, false)]
    [InlineData("MaxInstancesPerFrame", 1, true)]
    [InlineData("MaxInstancesPerFrame", 16_777_216, true)]
    [InlineData("MaxInstancesPerFrame", 16_777_217, false)]
    [InlineData("MaxViews", -1, false)]
    [InlineData("MaxViews", 0, false)]
    [InlineData("MaxViews", 1, true)]
    [InlineData("MaxViews", 256, true)]
    [InlineData("MaxViews", 257, false)]
    [InlineData("SpriteFilter", -1, false)]
    [InlineData("SpriteFilter", 0, true)]
    [InlineData("SpriteFilter", 1, true)]
    [InlineData("SpriteFilter", 2, false)]
    public void Limits_BothSides(string option, int value, bool accepted)
    {
        using RendererRig rig = new();
        Renderer2DOptions options = option switch
        {
            "MaxInstancesPerFrame" => rig.Options with { MaxInstancesPerFrame = value },
            "MaxViews" => rig.Options with { MaxViews = value },
            _ => rig.Options with { SpriteFilter = (Filter)value },
        };

        if (accepted)
        {
            options.Validate();
            return;
        }

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
        Assert.Equal("options", e.ParamName);
        Assert.Contains($"Renderer2DOptions.{option} must be ", e.Message, StringComparison.Ordinal);
        Assert.Equal(value, Convert.ToInt32(e.ActualValue, null));
    }

    [Theory]
    [InlineData("Device")]
    [InlineData("Logger")]
    public void Nulls_Throw(string option)
    {
        using RendererRig rig = new();
        Renderer2DOptions options = option == "Device" ? rig.Options with { Device = null! } : rig.Options with { Logger = null! };

        ArgumentNullException e = Assert.Throws<ArgumentNullException>(options.Validate);

        Assert.Equal("options", e.ParamName);
        Assert.Contains($"Renderer2DOptions.{option} must not be null", e.Message, StringComparison.Ordinal);
    }
}
