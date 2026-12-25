using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D.Internal.Rendering;

/// <summary>
/// Records planned views, each as one render pass that clears the view's area and draws its batches of sprites as instanced
/// quads (docs/design/rendering2d.md, sections 4 and 6). It leaves out retained draws, which nothing uploads yet.
/// </summary>
/// <param name="device">The device. Not owned.</param>
/// <param name="gpu">The objects every sprite draw shares, on that device. Not owned.</param>
/// <param name="filter">How sprites sample their textures: <see cref="Renderer2DOptions.SpriteFilter"/>.</param>
/// <remarks>
/// Everything that can fail for a view comes before its pass begins: its bind groups and the memory of its instances. Owner
/// thread. The table of bind groups grows with the most textures the views of one frame drew; apart from that and the
/// exceptions, only the device allocates.
/// </remarks>
internal sealed class ViewRecorder(GraphicsDevice device, SpriteGpuObjects gpu, Filter filter)
{
    // Two triangles, whose corners the vertex shader makes.
    private const int VerticesPerSprite = 6;

    // One bind group per texture the frame has drawn so far.
    private readonly Dictionary<TextureViewHandle, BindGroupHandle> _groups = [];

    /// <summary>Records one view.</summary>
    /// <param name="commands">The open frame's command list.</param>
    /// <param name="planned">The view. Not read again once a device call has lost the device.</param>
    /// <param name="sprites">What it draws; as <paramref name="planned"/>.</param>
    /// <param name="image">What it draws into, of the size it was planned for.</param>
    /// <returns>
    /// Success; or the device's error for a bind group or memory. The view then has its pass with its clear and no sprite. It has
    /// no pass when the clear needs a quad and the error is the quad's, or when the device is lost.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The image's format isn't one that sprites are drawn into. No pass was begun.</exception>
    /// <remarks>
    /// A view with an empty area records nothing. The pass itself clears a view that covers its whole target. A smaller area is
    /// covered by an opaque quad instead, because a pass clears all of its target. The exceptions of the device's calls
    /// propagate, with the pass ended if it had begun, unless there is no memory to record its end.
    /// </remarks>
    public Result Record(CommandList commands, in PlannedView planned, in SpritePlan sprites, in SwapchainImage image)
    {
        ScissorRect area = planned.Camera.Area;
        if (area.Width == 0 || area.Height == 0)
        {
            return Result.Success;
        }

        GraphicsPipelineHandle pipeline = gpu.GetPipeline(image.Format, opaque: false);
        bool isWhole = area == new ScissorRect(0, 0, image.Width, image.Height);
        TransientAllocation quad = default;
        TransientAllocation instances = default;
        Result result = Result.Success;
        if (planned.View.Clear is not null && !isWhole)
        {
            result = MakeBindGroup(gpu.WhiteTexture);
            if (result.IsSuccess)
            {
                result = commands.AllocateTransient(SpriteInstance.Size, TransientUsage.Vertex, out quad);
            }

            // An empty pass isn't harmless: the device clears an image to black only if no pass has written it.
            if (result.IsFailure)
            {
                return result;
            }
        }

        if (!sprites.Order.IsEmpty)
        {
            result = MakeBindGroups(sprites.Batches);
            if (result.IsSuccess)
            {
                result = commands.AllocateTransient((long)sprites.Order.Length * SpriteInstance.Size, TransientUsage.Vertex, out instances);
            }
        }

        // A DeviceLost handler has run, which may have planned other views or disposed the renderer.
        if (device.IsLost)
        {
            return result;
        }

        ColorValue clear = planned.View.Clear ?? default;
        ColorAttachment target = new(image.View, planned.View.Clear is not null && isWhole ? LoadOp.Clear : LoadOp.Load, StoreOp.Store, clear);
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = new ReadOnlySpan<ColorAttachment>(in target),
            Label = planned.View.Label,
        });
        try
        {
            if (!quad.Data.IsEmpty)
            {
                // From corner to corner of clip space, which the viewport maps to the area.
                MemoryMarshal.Write(quad.Data, new SpriteInstance(new Vector2(2, 0), new Vector2(0, 2), new Vector2(-1, -1), new Vector4(0, 0, 1, 1), 0xFFFFFFFF, 0));
                SetState(pass, gpu.GetPipeline(image.Format, opaque: true), quad, area, new SpritePushData(Matrix3x2.Identity, Matrix3x2.Identity, clear));
                pass.SetBindGroup(0, _groups[gpu.WhiteTexture]);
                pass.Draw(new DrawArguments(VerticesPerSprite));
            }

            if (!instances.Data.IsEmpty)
            {
                sprites.WriteInstances(instances.Data);
                SetState(pass, pipeline, instances, planned.Camera.Viewport, new SpritePushData(planned.Camera.WorldToClip, Matrix3x2.Identity, new ColorValue(1, 1, 1, 1)));
                DrawBatches(pass, sprites.Batches);
            }
        }
        finally
        {
            pass.End();
        }

        return result;
    }

    /// <summary>Forgets the frame's bind groups, which go stale when it is submitted.</summary>
    public void Clear() => _groups.Clear();

    // One bind group for each texture of the sprites that has none yet, up to the first failure.
    private Result MakeBindGroups(ReadOnlySpan<SpriteBatch> batches)
    {
        foreach (ref readonly SpriteBatch batch in batches)
        {
            if (batch.Kind != BatchKind.Sprites)
            {
                continue;
            }

            Result result = MakeBindGroup(batch.Texture);
            if (result.IsFailure)
            {
                return result;
            }
        }

        return Result.Success;
    }

    private Result MakeBindGroup(TextureViewHandle texture)
    {
        if (_groups.ContainsKey(texture))
        {
            return Result.Success;
        }

        Result<BindGroupHandle> made = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = gpu.BindGroupLayout,
            Entries =
            [
                BindGroupEntry.FromTexture(0, texture),
                BindGroupEntry.FromSampler(1, filter == Filter.Nearest ? gpu.NearestSampler : gpu.LinearSampler),
            ],
            Lifetime = BindGroupLifetime.Frame,
        });
        if (!made.TryGetValue(out BindGroupHandle group))
        {
            return made.Error;
        }

        _groups.Add(texture, group);
        return Result.Success;
    }

    private static void SetState(
        RenderPassEncoder pass, GraphicsPipelineHandle pipeline, in TransientAllocation instances, ScissorRect drawn, in SpritePushData push)
    {
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, instances.Buffer, instances.Offset);
        pass.SetViewport(new Viewport(drawn.X, drawn.Y, drawn.Width, drawn.Height));
        pass.SetScissor(drawn);
        pass.PushConstants(push);
    }

    private void DrawBatches(RenderPassEncoder pass, ReadOnlySpan<SpriteBatch> batches)
    {
        // No batch has the null handle: no bind group can be made for it.
        TextureViewHandle bound = default;
        foreach (ref readonly SpriteBatch batch in batches)
        {
            if (batch.Kind != BatchKind.Sprites)
            {
                continue;
            }

            if (batch.Texture != bound)
            {
                pass.SetBindGroup(0, _groups[batch.Texture]);
                bound = batch.Texture;
            }

            pass.Draw(new DrawArguments(VerticesPerSprite, batch.Count, 0, batch.FirstInstance));
        }
    }
}
