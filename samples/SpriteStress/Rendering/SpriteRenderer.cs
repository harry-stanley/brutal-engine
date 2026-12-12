using System;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;

namespace SpriteStress.Rendering;

/// <summary>
/// The sample's sprite renderer, a frame module (README, "Rendering"): every sprite in one render pass labelled
/// <see cref="PassLabelName"/> with one instanced draw, from per-frame transient memory. The simple instanced path the
/// M1 roadmap names; batching, sorting, atlases and materials are M2's.
/// </summary>
/// <remarks>
/// <para>
/// <b>Frames.</b> <c>Extract</c> copies each entity's <see cref="WorldTransform2D"/> and <see cref="SpriteTint"/> into
/// the renderer's staging memory as <see cref="SpriteInstance"/>s, in query order. <c>Record</c>, for a frame with a
/// swapchain image, allocates <c>32 * n</c> bytes of transient vertex memory, copies the staged instances in, and records
/// one pass over the image that clears it to <see cref="ClearColor"/>, then one draw of 6 vertices and <c>n</c>
/// instances (none when <c>n</c> is 0). The projection maps the view (the window's content size, the scene's bounds)
/// onto the target, so one view unit is one pixel when they match. A failed transient allocation (on a lost device, or
/// out of memory) leaves the pass with no draw, and is logged at Warning.
/// </para>
/// <para>
/// <b>Objects.</b> Two shader modules (<see cref="SpriteShaders"/>), a bind group layout (the sprite texture at binding 0,
/// the sampler at 1), a pipeline layout with 32 bytes of vertex-stage push constants, a linear clamp-to-edge sampler, the
/// <see cref="TextureSize"/>-square sprite texture (a white disc, uploaded once with <c>WriteTexture</c>) with its bind
/// group, and one alpha-blended pipeline per swapchain format.
/// </para>
/// <para>
/// <b>Device loss.</b> An <see cref="IGpuResourceOwner"/> of its device, as the graphics design lists for M1's sprite
/// renderer: <see cref="OnDeviceLost"/> drops every handle without a device call, and <see cref="OnDeviceRecreated"/>
/// makes every object again (the texture, the sampler, the pipelines and the bind group among them) and uploads the
/// texture again, so the next frame draws again.
/// </para>
/// <para>
/// Main thread only, as the host calls it. Start-up allocates; <c>Extract</c> and <c>Record</c> allocate nothing, except
/// the exceptions, the failed allocation's log line, and the device's first transient allocation in each frame slot, which
/// makes the slot's upload ring: the renderer marks the frame of its first draw in each frame slot, after start-up and
/// again after a device loss, as not steady (<see cref="EngineContext.MarkFrameNonSteady"/>). Without a graphics device
/// (<c>--no-graphics</c>) it does nothing.
/// </para>
/// </remarks>
/// <param name="capacity">The most sprites the world will hold: the staging memory's size, in instances; at least 1.</param>
/// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is less than 1.</exception>
internal sealed unsafe class SpriteRenderer(int capacity) : EngineModule(new ModuleInfo { Name = ModuleName }), IGpuResourceOwner
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "SpriteStress.Sprites";

    /// <summary>The name of the sprites' render pass, whose GPU time the benchmark reads.</summary>
    public const string PassLabelName = "SpriteStress.Sprites";

    /// <summary>A sprite's side in view units at unit scale (the shader's <c>SpriteSize</c>).</summary>
    public const int SpriteSize = 8;

    /// <summary>The sprite texture's side in texels.</summary>
    public const int TextureSize = 16;

    // The four swapchain formats in enum order from Rgba8Unorm; a format's slot is its value minus Rgba8Unorm's.
    private const int FormatCount = 4;
    private const int VertexCount = 6;

    private readonly int _capacity = capacity >= 1 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "A sprite renderer holds at least 1 sprite.");
    private readonly GraphicsPipelineHandle[] _pipelines = new GraphicsPipelineHandle[FormatCount];
    private EngineContext? _context;
    private GraphicsDevice? _device;
    private INativeAllocator? _allocator;
    private Query? _query;
    private SpriteInstance* _staging;
    private int _count;
    private int _ringSlots;
    private SceneBounds _view;
    private DebugLabel _label;
    private LogCategory _log;
    private GpuOwnerRegistration? _registration;
    private ShaderModuleHandle _vertex;
    private ShaderModuleHandle _fragment;
    private BindGroupLayoutHandle _groupLayout;
    private PipelineLayoutHandle _layout;
    private SamplerHandle _sampler;
    private TextureHandle _texture;
    private BindGroupHandle _group;

    /// <summary>The colour each frame's pass clears to: a dark blue, opaque.</summary>
    public static ColorValue ClearColor => new(0.0625f, 0.0625f, 0.125f, 1f);

    /// <summary>The frames the renderer has marked as not steady (its first draw in each frame slot); for tests.</summary>
    internal int MarkedFrames { get; private set; }

    /// <summary>The instances the last <c>Extract</c> staged, in query order.</summary>
    /// <remarks>Sound: the staging memory holds the capacity's instances, and <c>Extract</c> keeps the count within it.</remarks>
    internal ReadOnlySpan<SpriteInstance> Staged => new(_staging, _count);

    /// <summary>
    /// With a graphics device, takes the engine allocator (or a heap allocator), the window's content size as the view
    /// and the world's sprites, then creates every object and registers as an owner of the device (<see cref="Initialize"/>).
    /// </summary>
    /// <param name="context">The run's services.</param>
    /// <returns>Success; or the first creation's failure, with nothing left allocated, created or registered.</returns>
    public override Result Start(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        return context.Graphics is not { } device
            ? Result.Success
            : Initialize(device, context.World, context.Options.Allocator ?? new HeapAllocator(), SceneBounds.FromContentSize(context.Options.Window.ContentSize), context.Logger.CreateCategory(ModuleName));
    }

    /// <summary>Unregisters from the device, destroys every object, and frees the staging memory and the query.</summary>
    /// <param name="context">The run's services; not read.</param>
    public override void Stop(EngineContext context) => Release();

    /// <summary>Stages the world's sprites: the only phase that reads the world.</summary>
    /// <param name="frame">The frame; not read.</param>
    /// <exception cref="InvalidOperationException">
    /// The world holds more sprites than the capacity; the chunks before the one that didn't fit stay staged.
    /// </exception>
    /// <remarks>The host calls it only with a graphics device, so after <see cref="Initialize"/>.</remarks>
    public override void Extract(in FrameContext frame)
    {
        _count = 0;
        foreach (ChunkView chunk in _query!)
        {
            ReadOnlySpan<WorldTransform2D> transforms = chunk.Read<WorldTransform2D>();
            ReadOnlySpan<SpriteTint> tints = chunk.Read<SpriteTint>();
            if (transforms.Length > _capacity - _count)
            {
                throw new InvalidOperationException($"{ModuleName}: the world holds more than the {_capacity} sprites the renderer was made for.");
            }

            // Sound: the check above keeps _count + i below the capacity the staging memory was allocated for.
            for (int i = 0; i < transforms.Length; i++)
            {
                _staging[_count + i] = new SpriteInstance(transforms[i].Matrix, tints[i].Rgba);
            }

            _count += transforms.Length;
        }
    }

    /// <summary>Records the sprites' pass when the frame has a swapchain image (acquired or recreated); otherwise nothing.</summary>
    /// <param name="frame">The frame; not read.</param>
    /// <param name="commands">The frame's command list.</param>
    /// <param name="target">The swapchain image: one of the four swapchain formats.</param>
    /// <exception cref="ArgumentOutOfRangeException">The image's format isn't a swapchain format; nothing is recorded.</exception>
    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        if (target.Status is not (AcquireStatus.Acquired or AcquireStatus.Recreated))
        {
            return;
        }

        int slot = Slot(target.Image.Format);
        TransientAllocation instances = default;
        bool draw = _count > 0;
        if (draw && commands.AllocateTransient((long)_count * SpriteInstance.Size, TransientUsage.Vertex, out instances).TryGetError(out EngineError error))
        {
            draw = false;
            _log.Warning($"{ModuleName}: no sprites this frame; the transient allocation failed: {error.Message}");
        }

        var attachment = new ColorAttachment(target.Image.View, LoadOp.Clear, StoreOp.Store, ClearColor);
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = new ReadOnlySpan<ColorAttachment>(in attachment), Label = _label });
        pass.SetPipeline(_pipelines[slot]);
        pass.SetBindGroup(0, _group);
        pass.PushConstants(new PushData(new Matrix3x2(2f / _view.Width, 0f, 0f, -2f / _view.Height, -1f, 1f), (slot & 1) != 0 ? 1u : 0u, 0u));
        if (draw)
        {
            MemoryMarshal.AsBytes(Staged).CopyTo(instances.Data);
            pass.SetVertexBuffer(0, instances.Buffer, instances.Offset);
            pass.Draw(new DrawArguments(VertexCount, _count));

            // The first draw in each frame slot, since the start or the last loss, makes the slot's upload ring, which
            // allocates: load-time work, so the host leaves that frame out of its steady-state count. A frame that drew
            // nothing (no image, no sprites) made no ring, so its slot waits for its own first draw.
            if (_context is { } context)
            {
                int frameSlot = 1 << (int)(_device!.FrameNumber % context.Options.Graphics.FramesInFlight);
                if ((_ringSlots & frameSlot) == 0)
                {
                    _ringSlots |= frameSlot;
                    context.MarkFrameNonSteady();
                    MarkedFrames++;
                }
            }
        }

        pass.End();
    }

    /// <summary>Drops every handle without a device call: the device's recovery discards the objects.</summary>
    /// <param name="device">The renderer's device, which is lost.</param>
    /// <remarks>
    /// The recovered device makes new upload rings, so the renderer's next first draw in each frame slot marks its frame
    /// as not steady again.
    /// </remarks>
    public void OnDeviceLost(GraphicsDevice device)
    {
        DropHandles();
        _ringSlots = 0;
    }

    /// <summary>Makes every object again on the recreated device and queues the texture's upload for the next frame.</summary>
    /// <param name="device">The renderer's device, recovered.</param>
    /// <returns>Success, or the first creation's or the upload's failure after destroying every object already made.</returns>
    public Result OnDeviceRecreated(GraphicsDevice device) => CreateObjects();

    /// <summary>
    /// <see cref="Start"/>'s work, for a device, world and allocator of the caller's: allocates the staging memory, builds
    /// the world query, interns the pass label, creates every object on <paramref name="device"/> (queuing the texture's
    /// upload), and registers as an owner of the device.
    /// </summary>
    /// <returns>Success; or the first creation's or the upload's failure, after releasing everything (<see cref="Release"/>).</returns>
    internal Result Initialize(GraphicsDevice device, EcsWorld world, INativeAllocator allocator, SceneBounds view, LogCategory log)
    {
        (_device, _allocator, _view, _log) = (device, allocator, view, log);
        _staging = (SpriteInstance*)allocator.Allocate((nuint)_capacity * SpriteInstance.Size, 16);
        _query = world.Query().Read<WorldTransform2D>().Read<SpriteTint>().Build();
        _label = device.CreateDebugLabel(PassLabelName);
        Result created = CreateObjects();
        if (created.IsFailure)
        {
            Release();
            return created;
        }

        _registration = device.RegisterOwner(this);
        return Result.Success;
    }

    /// <summary>Unregisters, destroys every object, and frees the staging memory and the query. A second call does nothing.</summary>
    internal void Release()
    {
        _registration?.Dispose();
        _registration = null;
        DestroyObjects();
        _query?.Dispose();
        _query = null;
        if (_staging is not null)
        {
            _allocator!.Free(_staging);
            _staging = null;
            _count = 0;
        }
    }

    // A swapchain format's pipeline slot.
    private static int Slot(TextureFormat format) => format is >= TextureFormat.Rgba8Unorm and <= TextureFormat.Bgra8UnormSrgb
        ? format - TextureFormat.Rgba8Unorm
        : throw new ArgumentOutOfRangeException(nameof(format), format, $"{ModuleName} draws into Rgba8Unorm, Rgba8UnormSrgb, Bgra8Unorm or Bgra8UnormSrgb targets.");

    // A white disc with an antialiased edge one texel wide: RGBA, the alpha its coverage.
    private static byte[] Texels()
    {
        byte[] texels = new byte[TextureSize * TextureSize * 4];
        const float Radius = TextureSize / 2f;
        for (int i = 0; i < TextureSize * TextureSize; i++)
        {
            (int y, int x) = Math.DivRem(i, TextureSize);
            float coverage = Math.Clamp(Radius - new Vector2(x + 0.5f - Radius, y + 0.5f - Radius).Length(), 0f, 1f);
            texels.AsSpan(i * 4, 3).Fill(byte.MaxValue);
            texels[(i * 4) + 3] = (byte)((coverage * byte.MaxValue) + 0.5f);
        }

        return texels;
    }

    // All or nothing: the first failure destroys what came before it and is returned unchanged.
    private Result CreateObjects()
    {
        GraphicsDevice device = _device!;
        EngineError error = default;
        bool created = Take(device.CreateShaderModule(SpriteShaders.Module(SpriteShaders.VertexResourceName, "SpriteStress vertex shader")), out _vertex, ref error)
            && Take(device.CreateShaderModule(SpriteShaders.Module(SpriteShaders.FragmentResourceName, "SpriteStress fragment shader")), out _fragment, ref error)
            && Take(device.CreateBindGroupLayout(new BindGroupLayoutDescription
            {
                Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture), new(1, ShaderStages.Fragment, BindingType.Sampler) },
                DebugName = "SpriteStress bind group layout",
            }), out _groupLayout, ref error)
            && Take(device.CreatePipelineLayout(new PipelineLayoutDescription
            {
                BindGroupLayouts = new[] { _groupLayout },
                PushConstants = new PushConstantRange(ShaderStages.Vertex, sizeof(PushData)),
                DebugName = "SpriteStress pipeline layout",
            }), out _layout, ref error)
            && Take(device.CreateSampler(new SamplerDescription { MinFilter = Filter.Linear, MagFilter = Filter.Linear, DebugName = "SpriteStress sampler" }), out _sampler, ref error)
            && Take(device.CreateTexture(new TextureDescription
            {
                Format = TextureFormat.Rgba8Unorm,
                Width = TextureSize,
                Height = TextureSize,
                Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
                DebugName = "SpriteStress sprite",
            }), out _texture, ref error)
            && !device.WriteTexture(new TextureWrite { Target = new TextureLocation(_texture), Region = new TextureRegion(0, 0, TextureSize, TextureSize) }, Texels()).TryGetError(out error)
            && Take(device.CreateBindGroup(new BindGroupDescription
            {
                Layout = _groupLayout,
                Entries = [BindGroupEntry.FromTexture(0, device.GetDefaultView(_texture)), BindGroupEntry.FromSampler(1, _sampler)],
                DebugName = "SpriteStress bind group",
            }), out _group, ref error);
        for (int slot = 0; slot < FormatCount && created; slot++)
        {
            created = Take(device.CreateGraphicsPipeline(Pipeline(TextureFormat.Rgba8Unorm + slot)), out _pipelines[slot], ref error);
        }

        if (!created)
        {
            DestroyObjects();
            return error;
        }

        return Result.Success;
    }

    // A pipeline for one target format; internal for the row that pins its instance layout.
    internal GraphicsPipelineDescription Pipeline(TextureFormat format) => new()
    {
        Layout = _layout,
        Vertex = new ShaderStage(_vertex, SpriteShaders.EntryPoint),
        Fragment = new ShaderStage(_fragment, SpriteShaders.EntryPoint),
        VertexBuffers = new VertexBufferLayout[]
        {
            new(SpriteInstance.Size, VertexStepMode.Instance, new VertexAttribute[]
            {
                new(0, VertexFormat.Float32x2, 0),
                new(1, VertexFormat.Float32x2, 8),
                new(2, VertexFormat.Float32x2, 16),
                new(3, VertexFormat.Unorm8x4, 24),
            }),
        },
        ColorTargets = new ColorTargetState[] { new(format, BlendState.AlphaBlending) },
        DebugName = "SpriteStress pipeline",
    };

    // Newest first, every live object; no handle is left.
    private void DestroyObjects()
    {
        if (_device is null)
        {
            return;
        }

        foreach (GraphicsPipelineHandle pipeline in _pipelines)
        {
            if (!pipeline.IsNull)
            {
                _device.Destroy(pipeline);
            }
        }

        if (!_group.IsNull)
        {
            _device.Destroy(_group);
        }

        if (!_texture.IsNull)
        {
            _device.Destroy(_texture);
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
    }

    // A creation's result: its value, or false with its error.
    private static bool Take<T>(Result<T> result, out T value, ref EngineError error)
    {
        if (result.TryGetValue(out value!))
        {
            return true;
        }

        error = result.Error;
        return false;
    }

    // The push constants sprite.slang declares, 32 bytes: the view-to-clip projection, the sRGB flag, 4 reserved bytes.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PushData(Matrix3x2 ViewToClip, uint DecodeSrgb, uint Reserved);
}
