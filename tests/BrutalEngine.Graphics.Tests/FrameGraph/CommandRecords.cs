using System;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>Records raw passes and copies, with backend ids, into a command stream for the frame-graph rows.</summary>
internal static class CommandRecords
{
    /// <summary>
    /// A render pass over color views and an optional depth view, binding groups 0.., an optional vertex and index buffer,
    /// and one draw.
    /// </summary>
    public static void RenderPass(CommandWriter stream, ulong[] colors, ulong depth = 0, LoadOp load = LoadOp.Clear, ulong[]? groups = null, ulong vertex = 0, ulong index = 0)
    {
        var attachments = new AttachmentCommand[colors.Length + (depth == 0 ? 0 : 1)];
        for (int i = 0; i < colors.Length; i++)
        {
            attachments[i] = new AttachmentCommand { View = colors[i], Load = load, Store = StoreOp.Store };
        }

        if (depth != 0)
        {
            attachments[^1] = new AttachmentCommand { View = depth, Load = load, Store = StoreOp.Store };
        }

        stream.Append(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = colors.Length, HasDepth = depth != 0, TimestampQueryIndex = -1 }, (ReadOnlySpan<AttachmentCommand>)attachments);
        stream.Append(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = 900 });
        Groups(stream, groups ?? []);
        if (vertex != 0)
        {
            stream.Append(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = 0, Buffer = vertex });
        }

        if (index != 0)
        {
            stream.Append(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = IndexFormat.Uint16, Buffer = index });
        }

        stream.Append(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3) });
        stream.Append(CommandKind.EndRenderPass, new EndPassCommand { TimestampQueryIndex = -1 });
    }

    /// <summary>A compute pass binding groups 0.. and dispatching once.</summary>
    public static void ComputePass(CommandWriter stream, params ulong[] groups)
    {
        stream.Append(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = -1 });
        stream.Append(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = 901, IsCompute = true });
        Groups(stream, groups);
        stream.Append(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 1, GroupCountY = 1, GroupCountZ = 1 });
        stream.Append(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });
    }

    public static void CopyBuffer(CommandWriter stream, ulong source, ulong destination) =>
        stream.Append(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = source, Destination = destination, Size = 4 });

    public static void CopyToTexture(CommandWriter stream, ulong buffer, ulong texture, int mip = 0, int layer = 0) =>
        stream.Append(CommandKind.CopyBufferToTexture, new CopyBufferTextureCommand { Buffer = buffer, Texture = texture, MipLevel = mip, ArrayLayer = layer, Region = new TextureRegion(0, 0, 1, 1) });

    public static void CopyToBuffer(CommandWriter stream, ulong texture, ulong buffer, int mip = 0, int layer = 0) =>
        stream.Append(CommandKind.CopyTextureToBuffer, new CopyBufferTextureCommand { Buffer = buffer, Texture = texture, MipLevel = mip, ArrayLayer = layer, Region = new TextureRegion(0, 0, 1, 1) });

    public static void CopyTexture(CommandWriter stream, ulong source, ulong destination, int sourceMip = 0, int destinationMip = 0, int sourceLayer = 0, int destinationLayer = 0) =>
        stream.Append(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand
        {
            Source = source,
            SourceMipLevel = sourceMip,
            SourceArrayLayer = sourceLayer,
            Destination = destination,
            DestinationMipLevel = destinationMip,
            DestinationArrayLayer = destinationLayer,
            SourceRegion = new TextureRegion(0, 0, 1, 1),
        });

    private static void Groups(CommandWriter stream, ulong[] groups)
    {
        for (int i = 0; i < groups.Length; i++)
        {
            stream.Append(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = i, BindGroup = groups[i] });
        }
    }
}
