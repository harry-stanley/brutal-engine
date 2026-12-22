using System;
using System.Collections.Generic;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D.Internal.Rendering;

/// <summary>
/// Records planned views, each as one render pass that clears its target and draws its batches as instanced quads
/// (docs/design/rendering2d.md, sections 4 and 6).
/// </summary>
/// <param name="device">The device. Not owned.</param>
/// <param name="gpu">The objects every sprite draw shares, on that device. Not owned.</param>
/// <param name="filter">How sprites sample their textures: <see cref="Renderer2DOptions.SpriteFilter"/>.</param>
/// <remarks>
/// Everything that can fail for a view comes before its pass begins: its bind groups, then the memory of its instances. Owner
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
    /// Success; or the device's error for a bind group or the instances' memory. The view then has its pass with its clear and
    /// no sprite, but no pass when the error is the loss of the device.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">The image's format isn't one that sprites are drawn into. No pass was begun.</exception>
    /// <remarks>
    /// A view with an empty area records nothing. The exceptions of the device's calls propagate, with the pass ended if it
    /// had begun.
    /// </remarks>
    public Result Record(CommandList commands, in PlannedView planned, in SpritePlan sprites, in SwapchainImage image)
    {
        if (planned.Camera.Area.Width == 0 || planned.Camera.Area.Height == 0)
        {
            return Result.Success;
        }

        GraphicsPipelineHandle pipeline = gpu.GetPipeline(image.Format, opaque: false);
        TransientAllocation instances = default;
        Result result = MakeBindGroups(sprites.Batches);
        if (result.IsSuccess && !sprites.Order.IsEmpty)
        {
            result = commands.AllocateTransient((long)sprites.Order.Length * SpriteInstance.Size, TransientUsage.Vertex, out instances);
        }

        // A DeviceLost handler has run, which may have planned other views or disposed the renderer.
        if (device.IsLost)
        {
            return result;
        }

        ColorAttachment target = new(image.View, planned.View.Clear is null ? LoadOp.Load : LoadOp.Clear, StoreOp.Store, planned.View.Clear ?? default);
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = new ReadOnlySpan<ColorAttachment>(in target),
            Label = planned.View.Label,
        });
        try
        {
            if (!instances.Data.IsEmpty)
            {
                sprites.WriteInstances(instances.Data);
                pass.SetPipeline(pipeline);
                pass.SetVertexBuffer(0, instances.Buffer, instances.Offset);
                DrawBatches(pass, planned.Camera, sprites.Batches);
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

    // One bind group for each texture that has none yet, up to the first failure.
    private Result MakeBindGroups(ReadOnlySpan<SpriteBatch> batches)
    {
        foreach (ref readonly SpriteBatch batch in batches)
        {
            if (_groups.ContainsKey(batch.Texture))
            {
                continue;
            }

            Result<BindGroupHandle> made = device.CreateBindGroup(new BindGroupDescription
            {
                Layout = gpu.BindGroupLayout,
                Entries =
                [
                    BindGroupEntry.FromTexture(0, batch.Texture),
                    BindGroupEntry.FromSampler(1, filter == Filter.Nearest ? gpu.NearestSampler : gpu.LinearSampler),
                ],
                Lifetime = BindGroupLifetime.Frame,
            });
            if (!made.TryGetValue(out BindGroupHandle group))
            {
                return made.Error;
            }

            _groups.Add(batch.Texture, group);
        }

        return Result.Success;
    }

    private void DrawBatches(RenderPassEncoder pass, in CameraView2D camera, ReadOnlySpan<SpriteBatch> batches)
    {
        ScissorRect drawn = camera.Viewport;
        pass.SetViewport(new Viewport(drawn.X, drawn.Y, drawn.Width, drawn.Height));
        pass.SetScissor(drawn);
        pass.PushConstants(new SpritePushData(camera.WorldToClip, Matrix3x2.Identity, new ColorValue(1, 1, 1, 1)));

        // No batch has the null handle: no bind group can be made for it.
        TextureViewHandle bound = default;
        foreach (ref readonly SpriteBatch batch in batches)
        {
            if (batch.Texture != bound)
            {
                pass.SetBindGroup(0, _groups[batch.Texture]);
                bound = batch.Texture;
            }

            pass.Draw(new DrawArguments(VerticesPerSprite, batch.Count, 0, batch.FirstInstance));
        }
    }
}
