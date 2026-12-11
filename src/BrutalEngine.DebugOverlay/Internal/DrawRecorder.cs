using System;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Records ImGui's draw data as the overlay's render pass: the geometry in transient memory and the pass's state
/// (docs/design/debug-overlay.md section 4, "Draw data").
/// </summary>
/// <remarks>
/// <see cref="Overlay.Record"/>'s documentation is the contract. Called inside the overlay's ImGui scope, after the
/// texture step, on the device's owner thread. Allocates no managed memory itself, except to throw.
/// </remarks>
internal static class DrawRecorder
{
    /// <summary>The index buffer's element size: ImGui's <c>ImDrawIdx</c> is 16-bit.</summary>
    private const int IndexSize = sizeof(ushort);

    /// <summary>Allocates and fills the geometry, then records the pass over <paramref name="target"/>.</summary>
    /// <param name="commands">The device's open frame.</param>
    /// <param name="target">The checked target.</param>
    /// <param name="drawData">The draw data, with vertices and indices.</param>
    /// <param name="pipeline">The pipeline for the target's format.</param>
    /// <param name="gpu">The overlay's GPU objects: the pass label.</param>
    /// <returns>Success; or a transient allocation's failure, unchanged, with nothing recorded.</returns>
    public static Result Record(CommandList commands, in OverlayTarget target, ImDrawDataPtr drawData, GraphicsPipelineHandle pipeline, OverlayGpuObjects gpu)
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
        pass.SetViewport(new Viewport(0, 0, target.Width, target.Height));
        pass.SetVertexBuffer(0, vertices.Buffer, vertices.Offset);
        pass.SetIndexBuffer(indices.Buffer, IndexFormat.Uint16, indices.Offset);
        pass.End();
        return Result.Success;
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
}
