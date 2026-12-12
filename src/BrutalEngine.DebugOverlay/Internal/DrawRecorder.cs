using System;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Records ImGui's draw data as the overlay's render pass: the geometry in transient memory, the projection, and one
/// scissored indexed draw per command (docs/design/debug-overlay.md section 4, "Draw data" and "Projection").
/// </summary>
/// <remarks>
/// <see cref="Overlay.Record"/>'s documentation is the contract. Called inside the overlay's ImGui scope, after the
/// texture step, on the device's owner thread.
/// </remarks>
internal static class DrawRecorder
{
    /// <summary>The index buffer's element size: ImGui's <c>ImDrawIdx</c> is 16-bit.</summary>
    private const int IndexSize = sizeof(ushort);

    /// <summary>Throws when a draw command can't be drawn: it has a user callback, or names a texture id the table didn't issue.</summary>
    /// <param name="drawData">The laid-out frame's draw data.</param>
    /// <param name="textures">The overlay's texture table, after the frame's texture step.</param>
    /// <exception cref="InvalidOperationException">A command has a non-zero <c>UserCallback</c>, or an unknown texture id.</exception>
    public static void CheckCommands(ImDrawDataPtr drawData, TextureTable textures)
    {
        foreach (ImDrawListPtr list in drawData.CmdLists.Span)
        {
            foreach (ref readonly ImDrawCmd command in list.CmdBuffer.Span)
            {
                if (command.UserCallback != 0)
                {
                    throw new InvalidOperationException("Overlay.Record: a draw command has a user callback, which the overlay's renderer doesn't run.");
                }

                _ = textures.Lookup(TextureId(command));
            }
        }
    }

    /// <summary>Allocates and fills the geometry, then records the pass over <paramref name="target"/>.</summary>
    /// <param name="commands">The device's open frame.</param>
    /// <param name="target">The checked target.</param>
    /// <param name="drawData">The draw data, with vertices and indices, its commands checked.</param>
    /// <param name="pipeline">The pipeline for the target's format.</param>
    /// <param name="gpu">The overlay's GPU objects: the texture table and the pass label.</param>
    /// <returns>The draws recorded; or a transient allocation's failure, unchanged, with nothing recorded.</returns>
    public static Result<int> Record(CommandList commands, in OverlayTarget target, ImDrawDataPtr drawData, GraphicsPipelineHandle pipeline, OverlayGpuObjects gpu)
    {
        long vertexBytes = (long)drawData.TotalVtxCount * PipelineTable.VertexStride;
        long indexBytes = (((long)drawData.TotalIdxCount * IndexSize) + 3) & ~3L;
        if (commands.AllocateTransient(vertexBytes, TransientUsage.Vertex, out TransientAllocation vertices).TryGetError(out EngineError error)
            || commands.AllocateTransient(indexBytes, TransientUsage.Index, out TransientAllocation indices).TryGetError(out error))
        {
            return error;
        }

        Copy(drawData, vertices.Data, indices.Data);
        var attachment = new ColorAttachment(target.View, LoadOp.Load, StoreOp.Store);
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = new ReadOnlySpan<ColorAttachment>(in attachment),
            Label = gpu.PassLabel,
        });
        pass.SetPipeline(pipeline);
        pass.SetViewport(DisplayViewport(drawData));
        pass.SetVertexBuffer(0, vertices.Buffer, vertices.Offset);
        pass.SetIndexBuffer(indices.Buffer, IndexFormat.Uint16, indices.Offset);
        pass.PushConstants(Project(drawData, target.Format));
        int draws = Draw(pass, target, drawData, gpu.Textures);
        pass.End();
        return draws;
    }

    // Every list's vertices and indices, each after the previous list's. The index allocation's padding isn't read.
    private static void Copy(ImDrawDataPtr drawData, Span<byte> vertices, Span<byte> indices)
    {
        foreach (ImDrawListPtr list in drawData.CmdLists.Span)
        {
            ReadOnlySpan<byte> listVertices = MemoryMarshal.AsBytes(list.VtxBuffer.Span);
            ReadOnlySpan<byte> listIndices = MemoryMarshal.AsBytes(list.IdxBuffer.Span);
            listVertices.CopyTo(vertices);
            listIndices.CopyTo(indices);
            vertices = vertices[listVertices.Length..];
            indices = indices[listIndices.Length..];
        }
    }

    // ImGui's display in framebuffer pixels, from the origin: the projection maps the whole display onto the viewport, so
    // the panels draw at 1:1 whatever the target's size, and rasterisation cuts them at the target's edge.
    private static Viewport DisplayViewport(ImDrawDataPtr drawData) =>
        new(0, 0, drawData.DisplaySize.X * drawData.FramebufferScale.X, drawData.DisplaySize.Y * drawData.FramebufferScale.Y);

    // The y-up projection of ImGui's display rectangle, and the sRGB flag of the target's format.
    private static Projection Project(ImDrawDataPtr drawData, TextureFormat format)
    {
        float2 position = drawData.DisplayPos;
        float2 size = drawData.DisplaySize;
        float scaleX = 2f / size.X;
        float scaleY = -2f / size.Y;
        uint decode = format is TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8UnormSrgb ? 1u : 0u;
        return new Projection(scaleX, scaleY, -1f - (position.X * scaleX), 1f - (position.Y * scaleY), decode, 0);
    }

    // One draw per command with a non-empty scissor; a bind group only when the texture changes.
    private static int Draw(RenderPassEncoder pass, in OverlayTarget target, ImDrawDataPtr drawData, TextureTable textures)
    {
        float2 position = drawData.DisplayPos;
        float2 scale = drawData.FramebufferScale;
        nint bound = 0;
        int draws = 0;
        int firstVertex = 0;
        int firstIndex = 0;
        foreach (ImDrawListPtr list in drawData.CmdLists.Span)
        {
            foreach (ref readonly ImDrawCmd command in list.CmdBuffer.Span)
            {
                if (!TryScissor(command.ClipRect, position, scale, target, out ScissorRect scissor))
                {
                    continue;
                }

                pass.SetScissor(scissor);
                nint texture = TextureId(command);
                if (texture != bound)
                {
                    pass.SetBindGroup(0, textures.Lookup(texture));
                    bound = texture;
                }

                pass.DrawIndexed(new DrawIndexedArguments((int)command.ElemCount, 1, (int)command.IdxOffset + firstIndex, (int)command.VtxOffset + firstVertex));
                draws++;
            }

            firstVertex += list.VtxBuffer.Count;
            firstIndex += list.IdxBuffer.Count;
        }

        return draws;
    }

    // The clip rectangle in the target's pixels, clamped to it, with floor and ceiling edges; false when it is empty.
    private static bool TryScissor(float4 clip, float2 position, float2 scale, in OverlayTarget target, out ScissorRect scissor)
    {
        float minX = Math.Max((clip.X - position.X) * scale.X, 0f);
        float minY = Math.Max((clip.Y - position.Y) * scale.Y, 0f);
        float maxX = Math.Min((clip.Z - position.X) * scale.X, target.Width);
        float maxY = Math.Min((clip.W - position.Y) * scale.Y, target.Height);
        if (maxX <= minX || maxY <= minY)
        {
            scissor = default;
            return false;
        }

        int x = (int)MathF.Floor(minX);
        int y = (int)MathF.Floor(minY);
        scissor = new ScissorRect(x, y, (int)MathF.Ceiling(maxX) - x, (int)MathF.Ceiling(maxY) - y);
        return true;
    }

    // The texture a command draws with, read as ImDrawCmd::GetTexID does, without its native assertion: an ImTextureData's
    // current id, or the plain id.
    private static nint TextureId(in ImDrawCmd command) =>
        command.TexRef._TexData.IsNull() ? command.TexRef._TexID.Value : command.TexRef._TexData.TexID.Value;

    /// <summary>The 24-byte push-constant block, as the shader declares it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Projection(float ScaleX, float ScaleY, float TranslateX, float TranslateY, uint DecodeSrgb, uint Reserved);
}
