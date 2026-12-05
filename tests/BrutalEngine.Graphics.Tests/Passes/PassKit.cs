
namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// The objects the pass tests record with, made on one device: attachments, resources and labels. The main pass renders
/// to <see cref="ColorView"/> and <see cref="DepthView"/>.
/// </summary>
internal sealed class PassKit
{
    private readonly ColorAttachment[] _colors;

    public PassKit(GraphicsDevice device)
    {
        Device = device;
        Color = Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget | TextureUsage.Sampled, "color");
        ColorView = device.GetDefaultView(Color);
        Depth = Texture(TextureFormat.Depth32Float, TextureUsage.DepthStencilTarget | TextureUsage.Sampled, "depth");
        DepthView = device.GetDefaultView(Depth);
        Sampled = Texture(TextureFormat.Rgba8Unorm, TextureUsage.Sampled, "sampled");
        SampledView = device.GetDefaultView(Sampled);
        Copies = Buffer(BufferUsage.CopySource | BufferUsage.CopyDestination, "copies");
        Label = device.CreateDebugLabel("Main pass");
        _colors = [new ColorAttachment(ColorView, LoadOp.Clear, StoreOp.Store, new ColorValue(0.25f, 0.5f, 0.75f, 1))];
    }

    public GraphicsDevice Device { get; }

    public TextureHandle Color { get; }

    public TextureViewHandle ColorView { get; }

    public TextureHandle Depth { get; }

    public TextureViewHandle DepthView { get; }

    public TextureHandle Sampled { get; }

    public TextureViewHandle SampledView { get; }

    public BufferHandle Copies { get; }

    public DebugLabel Label { get; }

    /// <summary>The main pass: the color attachment cleared, the depth attachment cleared to 0.5, labelled.</summary>
    public RenderPassDescription Pass() => new()
    {
        ColorAttachments = _colors,
        Depth = new DepthAttachment(DepthView, LoadOp.Clear, StoreOp.DontCare, 0.5f),
        Label = Label,
    };

    /// <summary>A 64x32 texture.</summary>
    public TextureHandle Texture(TextureFormat format, TextureUsage usage, string name, int samples = 1) =>
        Device.CreateTexture(new TextureDescription { Format = format, Width = 64, Height = 32, Usage = usage, SampleCount = samples, DebugName = name }).Value;

    private BufferHandle Buffer(BufferUsage usage, string name) =>
        Device.CreateBuffer(new BufferDescription { Size = 256, Usage = usage, DebugName = name }).Value;
}
