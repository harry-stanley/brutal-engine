using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// Draws one splash logo through the render interface (docs/design/runtime.md section 5, "Drawing through the render
/// interface"): the logo is composited onto black once, uploaded once into a sampled texture, and drawn as a textured
/// quad into <see cref="SplashLayout.Fit"/>'s rectangle of any colour target, after clearing it to opaque black.
/// </summary>
/// <remarks>
/// <para>
/// <b>Objects.</b> Two shader modules (<see cref="SplashShaders"/>), one bind group layout (the texture at binding 0 and
/// the sampler at binding 1, fragment stage), one pipeline layout with 24 bytes of vertex-stage push constants, one
/// linear clamp-to-edge sampler, one <c>Sampled | CopyDestination</c> texture of the logo's size with its bind group,
/// and one pipeline per target format, each opaque, with no vertex buffer. The texture is
/// <see cref="TextureFormat.Rgba8UnormSrgb"/> while the targets are sRGB and <see cref="TextureFormat.Rgba8Unorm"/>
/// while they are UNORM, so a 1:1 draw at the fitted (integer) rectangle samples texel centres and reproduces the
/// composited bytes.
/// </para>
/// <para>
/// <b>Device loss.</b> The renderer registers itself with its device as an <see cref="IGpuResourceOwner"/>:
/// <see cref="GraphicsDevice.Recover"/> has it drop its handles and then make every object again, re-uploading the logo.
/// </para>
/// <para>
/// Owner thread of the device: every member calls it. Owns its objects and the registration; dispose it before the
/// device. Creation, a new target format, a change of encoding and recovery allocate; a <see cref="Record"/> with a
/// format already seen, whose encoding matches the texture's, allocates nothing, except the exceptions and the command
/// stream's growth.
/// </para>
/// </remarks>
internal sealed class SplashRenderer : IGpuResourceOwner, IDisposable
{
    /// <summary>The minimum space in pixels between the logo and each edge of the target (M0's 32-pixel margin).</summary>
    public const int Margin = 32;

    // The four target formats, the swapchain's, in enum order from Rgba8Unorm: Rgba8Unorm, Rgba8UnormSrgb, Bgra8Unorm,
    // Bgra8UnormSrgb. A format's slot is its value minus Rgba8Unorm's.
    private const int FormatCount = 4;
    private const int VertexCount = 6;

    private readonly GraphicsDevice _device;
    private readonly PixelSize _logoSize;
    private readonly byte[] _pixels;
    private readonly GraphicsPipelineHandle[] _pipelines = new GraphicsPipelineHandle[FormatCount];
    private GpuOwnerRegistration? _registration;

    // Bit n set: CreateObjects makes the pipeline of slot n (the creation's format, then those alive at a loss).
    private int _formats;
    private bool _srgb;
    private bool _ready;
    private bool _disposed;
    private ShaderModuleHandle _vertex;
    private ShaderModuleHandle _fragment;
    private BindGroupLayoutHandle _groupLayout;
    private PipelineLayoutHandle _layout;
    private SamplerHandle _sampler;
    private TextureHandle _texture;
    private BindGroupHandle _group;

    private SplashRenderer(GraphicsDevice device, SplashLogo logo, int slot)
    {
        _device = device;
        _logoSize = new PixelSize(logo.Width, logo.Height);
        _pixels = new byte[logo.Rgba.Length];
        LogoCompositor.Composite(logo.Rgba, _pixels, Rgb8.Black, LogoPixelOrder.Rgba);
        _formats = 1 << slot;
        _srgb = IsSrgb(slot);
    }

    /// <summary>
    /// Composites the logo onto black, creates every object for targets of <paramref name="format"/>, queues the logo's
    /// upload for the next submitted frame, and registers the renderer as an owner of <paramref name="device"/>.
    /// </summary>
    /// <param name="device">The device. Not owned.</param>
    /// <param name="logo">The logo. Its pixels are copied, composited.</param>
    /// <param name="format">
    /// The first target format: <see cref="TextureFormat.Rgba8Unorm"/>, <see cref="TextureFormat.Rgba8UnormSrgb"/>,
    /// <see cref="TextureFormat.Bgra8Unorm"/> or <see cref="TextureFormat.Bgra8UnormSrgb"/>.
    /// </param>
    /// <returns>
    /// The renderer, owned by the caller; or the first creation's or the upload's failure, as the device reports it,
    /// after destroying every object already made (nothing is registered then).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> or <paramref name="logo"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> isn't one of the four formats; nothing is created.</exception>
    public static Result<SplashRenderer> Create(GraphicsDevice device, SplashLogo logo, TextureFormat format)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(logo);
        SplashRenderer renderer = new(device, logo, Slot(format));
        Result created = renderer.CreateObjects();
        if (created.TryGetError(out EngineError error))
        {
            return error;
        }

        renderer._registration = device.RegisterOwner(renderer);
        return renderer;
    }

    /// <summary>
    /// Gets or sets the size of the logo whose fitted area caps this one's: <see langword="null"/> (the default) for the
    /// BRUTAL logo, the BRUTAL logo's size for a game logo (<see cref="GameLogoScaling.Fit"/>).
    /// </summary>
    public PixelSize? AreaCap { get; set; }

    /// <summary>
    /// Records the splash into an open frame: one render pass on <paramref name="target"/> that clears it to opaque
    /// black, then one 6-vertex draw of the logo into <see cref="SplashLayout.Fit"/>'s rectangle for
    /// <paramref name="size"/> with <see cref="Margin"/>, or <see cref="GameLogoScaling.Fit"/>'s when
    /// <see cref="AreaCap"/> is set.
    /// </summary>
    /// <param name="commands">The open frame's command list.</param>
    /// <param name="target">A colour-target view of the target, of <paramref name="size"/> and <paramref name="format"/>.</param>
    /// <param name="size">The target's size in pixels, at least 1x1.</param>
    /// <param name="format">The target's format, one of the four <see cref="Create"/> takes.</param>
    /// <returns>
    /// Success once the pass is recorded. Before recording anything: <see cref="ErrorKind.Unavailable"/> when the
    /// renderer has no objects (a recovery failed after <see cref="OnDeviceLost"/>), with no device call; or the device's
    /// failure to create the pipeline of a new format, or the texture of a new encoding.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="target"/> is the null handle.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="size"/> is less than 1x1, or <paramref name="format"/> isn't one of the four formats.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The renderer has been disposed.</exception>
    /// <remarks>
    /// The other arguments are checked first, so their throws record and create nothing; <paramref name="commands"/> is
    /// checked only by <see cref="CommandList.BeginRenderPass"/>, after the steps below. A format not seen before gets
    /// its pipeline first; a format whose encoding (sRGB or UNORM) differs from the texture's replaces the texture and
    /// its bind group and uploads the logo again, before the frame's commands. The pass and the command list's own checks
    /// and exceptions apply as <see cref="CommandList.BeginRenderPass"/> documents them.
    /// </remarks>
    public Result Record(CommandList commands, TextureViewHandle target, PixelSize size, TextureFormat format)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(Math.Min(size.Width, size.Height), 1, nameof(size));
        int slot = Slot(format);
        if (target.IsNull)
        {
            throw new ArgumentException("The target view is the null handle.", nameof(target));
        }

        PixelRect rect = AreaCap is { } cap ? GameLogoScaling.Fit(_logoSize, cap, size, Margin) : SplashLayout.Fit(_logoSize, size, Margin);
        if (!_ready)
        {
            return new EngineError(ErrorKind.Unavailable, "SplashRenderer.Record: the splash has no GPU objects; the device's recovery failed.");
        }

        Result prepared = Prepare(slot);
        if (prepared.IsFailure)
        {
            return prepared;
        }

        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = [new ColorAttachment(target, LoadOp.Clear, StoreOp.Store, new ColorValue(0f, 0f, 0f, 1f))],
        });
        pass.SetPipeline(_pipelines[slot]);
        pass.SetBindGroup(0, _group);
        pass.PushConstants(new PushData(rect, size));
        pass.Draw(new DrawArguments(VertexCount));
        pass.End();
        return Result.Success;
    }

    /// <summary>Drops every handle without calling the device: the device's recovery discards the objects.</summary>
    /// <param name="device">The renderer's device, which is lost.</param>
    /// <remarks>The formats with a pipeline are remembered for <see cref="OnDeviceRecreated"/>. Allocates nothing.</remarks>
    public void OnDeviceLost(GraphicsDevice device)
    {
        _formats = 0;
        for (int slot = 0; slot < FormatCount; slot++)
        {
            _formats |= _pipelines[slot].IsNull ? 0 : 1 << slot;
        }

        DropHandles();
    }

    /// <summary>
    /// Makes every object again on the recreated device, with the texture's last encoding and a pipeline for each format
    /// that had one at the loss, and queues the logo's upload for the next submitted frame.
    /// </summary>
    /// <param name="device">The renderer's device, recovered.</param>
    /// <returns>Success, or the first creation's or the upload's failure after destroying every object already made.</returns>
    public Result OnDeviceRecreated(GraphicsDevice device) => CreateObjects();

    /// <summary>Destroys every object and unregisters the renderer from its device. A second call does nothing.</summary>
    /// <exception cref="ObjectDisposedException">The device has been disposed first.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        DestroyObjects();
        _registration?.Dispose();
        _disposed = true;
    }

    // A target format's pipeline slot; the four formats are the swapchain's (SwapchainFormat).
    private static int Slot(TextureFormat format) => format is >= TextureFormat.Rgba8Unorm and <= TextureFormat.Bgra8UnormSrgb
        ? format - TextureFormat.Rgba8Unorm
        : throw new ArgumentOutOfRangeException(nameof(format), format, "The splash draws into Rgba8Unorm, Rgba8UnormSrgb, Bgra8Unorm or Bgra8UnormSrgb targets.");

    // Slots 1 and 3 are the sRGB formats.
    private static bool IsSrgb(int slot) => (slot & 1) != 0;

    // The texture for the slot's encoding (replaced when it changes, made again after a failed replacement) and the slot's
    // pipeline.
    private Result Prepare(int slot)
    {
        if (IsSrgb(slot) != _srgb)
        {
            DestroyTexture();
            _srgb = IsSrgb(slot);
        }

        Result result = _group.IsNull ? CreateTexture() : Result.Success;
        return result.IsSuccess && _pipelines[slot].IsNull ? CreatePipeline(slot) : result;
    }

    // All or nothing: every object, the texture's upload and the pipelines _formats names.
    private Result CreateObjects()
    {
        Result result = CreateShared();
        result = result.IsSuccess ? CreateTexture() : result;
        for (int slot = 0; slot < FormatCount && result.IsSuccess; slot++)
        {
            result = (_formats & (1 << slot)) != 0 ? CreatePipeline(slot) : result;
        }

        if (result.IsFailure)
        {
            DestroyObjects();
            return result;
        }

        _ready = true;
        return result;
    }

    private Result CreateShared()
    {
        Result<ShaderModuleHandle> vertex = _device.CreateShaderModule(SplashShaders.Module(SplashShaders.VertexResourceName, "splash vertex"));
        if (!vertex.TryGetValue(out _vertex))
        {
            return vertex.Error;
        }

        Result<ShaderModuleHandle> fragment = _device.CreateShaderModule(SplashShaders.Module(SplashShaders.FragmentResourceName, "splash fragment"));
        if (!fragment.TryGetValue(out _fragment))
        {
            return fragment.Error;
        }

        Result<BindGroupLayoutHandle> groupLayout = _device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture), new(1, ShaderStages.Fragment, BindingType.Sampler) },
            DebugName = "splash group layout",
        });
        if (!groupLayout.TryGetValue(out _groupLayout))
        {
            return groupLayout.Error;
        }

        Result<PipelineLayoutHandle> layout = _device.CreatePipelineLayout(new PipelineLayoutDescription
        {
            BindGroupLayouts = new[] { _groupLayout },
            PushConstants = new PushConstantRange(ShaderStages.Vertex, Unsafe.SizeOf<PushData>()),
            DebugName = "splash layout",
        });
        if (!layout.TryGetValue(out _layout))
        {
            return layout.Error;
        }

        Result<SamplerHandle> sampler = _device.CreateSampler(new SamplerDescription { MinFilter = Filter.Linear, MagFilter = Filter.Linear, DebugName = "splash sampler" });
        return sampler.TryGetValue(out _sampler) ? Result.Success : sampler.Error;
    }

    // The texture in the current encoding, the logo's upload and the bind group; on a failure, none of them.
    private Result CreateTexture()
    {
        Result<TextureHandle> texture = _device.CreateTexture(new TextureDescription
        {
            Format = _srgb ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Rgba8Unorm,
            Width = _logoSize.Width,
            Height = _logoSize.Height,
            Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
            DebugName = "splash logo",
        });
        if (!texture.TryGetValue(out _texture))
        {
            return texture.Error;
        }

        TextureWrite write = new() { Target = new TextureLocation(_texture), Region = new TextureRegion(0, 0, _logoSize.Width, _logoSize.Height) };
        Result written = _device.WriteTexture(write, _pixels);
        Result<BindGroupHandle> group = written.IsFailure ? written.Error : _device.CreateBindGroup(new BindGroupDescription
        {
            Layout = _groupLayout,
            Entries = [BindGroupEntry.FromTexture(0, _device.GetDefaultView(_texture)), BindGroupEntry.FromSampler(1, _sampler)],
            DebugName = "splash group",
        });
        if (!group.TryGetValue(out _group))
        {
            DestroyTexture();
            return group.Error;
        }

        return Result.Success;
    }

    private Result CreatePipeline(int slot)
    {
        Result<GraphicsPipelineHandle> pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = _layout,
            Vertex = new ShaderStage(_vertex, SplashShaders.EntryPoint),
            Fragment = new ShaderStage(_fragment, SplashShaders.EntryPoint),
            ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm + slot, null) },
            DebugName = "splash",
        });
        return pipeline.TryGetValue(out _pipelines[slot]) ? Result.Success : pipeline.Error;
    }

    private void DestroyTexture()
    {
        if (!_group.IsNull)
        {
            _device.Destroy(_group);
        }

        if (!_texture.IsNull)
        {
            _device.Destroy(_texture);
        }

        (_group, _texture) = (default, default);
    }

    // Every live object, newest kinds first, and no handle left; _formats is kept.
    private void DestroyObjects()
    {
        DestroyTexture();
        foreach (GraphicsPipelineHandle pipeline in _pipelines)
        {
            if (!pipeline.IsNull)
            {
                _device.Destroy(pipeline);
            }
        }

        if (!_sampler.IsNull)
        {
            _device.Destroy(_sampler);
        }

        if (!_layout.IsNull)
        {
            _device.Destroy(_layout);
        }

        if (!_groupLayout.IsNull)
        {
            _device.Destroy(_groupLayout);
        }

        if (!_fragment.IsNull)
        {
            _device.Destroy(_fragment);
        }

        if (!_vertex.IsNull)
        {
            _device.Destroy(_vertex);
        }

        DropHandles();
    }

    private void DropHandles()
    {
        Array.Clear(_pipelines);
        (_vertex, _fragment, _groupLayout, _layout, _sampler, _texture, _group) = (default, default, default, default, default, default, default);
        _ready = false;
    }

    // The push constants splash.slang declares: the destination rectangle in pixels, then the target's size; 24 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PushData(PixelRect rect, PixelSize target)
    {
        public readonly float X = rect.X;
        public readonly float Y = rect.Y;
        public readonly float Width = rect.Width;
        public readonly float Height = rect.Height;
        public readonly float TargetWidth = target.Width;
        public readonly float TargetHeight = target.Height;
    }
}
