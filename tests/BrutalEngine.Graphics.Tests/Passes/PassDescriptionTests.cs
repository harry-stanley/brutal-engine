using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>The pass description and timing value types: their documented defaults and their culture-proof text forms.</summary>
public sealed class PassDescriptionTests
{
    private static readonly TextureViewHandle _view = new(new Handle(3, 2));

    [Fact]
    public void DepthAttachment_ClearDefaults()
    {
        // The constructor's default is the far plane; default(T) and an initializer that leaves it out give 0.
        Assert.Equal(1f, new DepthAttachment(_view, LoadOp.Clear, StoreOp.Store).Clear);
        Assert.Equal(0f, default(DepthAttachment).Clear);
        Assert.Equal(0f, new DepthAttachment { View = _view }.Clear);
    }

    [Fact]
    public void ColorAttachment_ClearDefaultsToTransparentBlack()
    {
        Assert.Equal(default, new ColorAttachment(_view, LoadOp.Clear, StoreOp.Store).Clear);
        Assert.Equal(default, default(ColorAttachment).Clear);
    }

    [Fact]
    public void RenderPassDescription_Defaults()
    {
        var description = new RenderPassDescription { ColorAttachments = [] };

        Assert.Null(description.Depth);
        Assert.True(description.Label.IsNull);
    }

    [Fact]
    public void ToString_IgnoresCulture()
    {
        string depth = CultureProbe.Format(() => new DepthAttachment(_view, LoadOp.Clear, (StoreOp)(-3), -0.5f).ToString());
        string color = CultureProbe.Format(() => new ColorAttachment(_view, LoadOp.DontCare, StoreOp.Store, new ColorValue(-0.5f, 1, 0, 1)).ToString());
        string timing = CultureProbe.Format(() => new PassTiming(-1, default, -1.25).ToString());

        // An undefined enum value prints its number as Enum.ToString does, with the current culture's sign.
        Assert.Equal("DepthAttachment { View = TextureView(3:2), Load = Clear, Store = ~3, Clear = -0.5 }", depth);
        Assert.Equal("ColorAttachment { View = TextureView(3:2), Load = DontCare, Store = Store, Clear = ColorValue { R = -0.5, G = 1, B = 0, A = 1 } }", color);
        Assert.Equal("PassTiming { PassIndex = -1, Label = DebugLabel(null), Milliseconds = -1.25 }", timing);
    }
}
