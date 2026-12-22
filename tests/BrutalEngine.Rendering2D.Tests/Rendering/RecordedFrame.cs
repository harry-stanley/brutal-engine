using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Internal.Rendering;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>What <see cref="Renderer2D.Record"/> returned, and the render passes of the frame the fake device then ran.</summary>
internal sealed record RecordedFrame(Result Result, RecordedPass[] Passes)
{
    /// <summary>Decodes a plan. Every draw gets the state it runs with, whatever the order it was set in.</summary>
    public static unsafe RecordedPass[] Decode(RecordedPlan plan, RecordingBackend backend)
    {
        List<RecordedPass> passes = [];
        SetPipelineCommand pipeline = default;
        SetBindGroupCommand group = default;
        SetVertexBufferCommand vertices = default;
        Viewport viewport = default;
        ScissorRect scissor = default;
        SpritePushData push = default;
        for (var reader = new CommandReader(plan.Commands); reader.MoveNext();)
        {
            switch (reader.Kind)
            {
                case CommandKind.BeginRenderPass:
                    passes.Add(new RecordedPass(reader.Trailing<AttachmentCommand>().ToArray().Single(), reader.Payload<BeginRenderPassCommand>().Label, []));
                    (pipeline, group, vertices, viewport, scissor, push) = (default, default, default, default, default, default);
                    break;
                case CommandKind.SetPipeline:
                    pipeline = reader.Payload<SetPipelineCommand>();
                    break;
                case CommandKind.SetBindGroup:
                    group = reader.Payload<SetBindGroupCommand>();
                    break;
                case CommandKind.SetVertexBuffer:
                    vertices = reader.Payload<SetVertexBufferCommand>();
                    break;
                case CommandKind.SetViewport:
                    viewport = reader.Payload<SetViewportCommand>().Viewport;
                    break;
                case CommandKind.SetScissor:
                    scissor = reader.Payload<SetScissorCommand>().Scissor;
                    break;
                case CommandKind.PushConstants:
                    push = MemoryMarshal.Read<SpritePushData>(reader.Trailing<byte>());
                    break;
                case CommandKind.Draw:
                    DrawArguments draw = reader.Payload<DrawCommand>().Arguments;
                    (_, TextureViewHandle texture, SamplerDescription sampler) = backend.BindGroups.Last(made => made.Id == group.BindGroup);

                    // Sound: the buffer's memory outlives the frame, and the instances were allocated in it.
                    var instances = new ReadOnlySpan<byte>((byte*)backend.Mapped[vertices.Buffer] + vertices.Offset, (draw.FirstInstance + draw.InstanceCount) * SpriteInstance.Size);
                    passes[^1].Draws.Add(new RecordedDraw(
                        ((GraphicsPipelineDescription)backend.Made[pipeline.Pipeline]).ColorTargets.Span[0],
                        group.BindGroup,
                        texture,
                        sampler.MagFilter,
                        viewport,
                        scissor,
                        push,
                        draw,
                        MemoryMarshal.Cast<byte, SpriteInstance>(instances)[draw.FirstInstance..].ToArray()));
                    break;
                default:
                    break;
            }
        }

        return [.. passes];
    }
}

/// <summary>One render pass: its colour attachment, its label and its draws.</summary>
internal sealed record RecordedPass(AttachmentCommand Target, DebugLabel Label, List<RecordedDraw> Draws);

/// <summary>One draw with the state it runs with and the instances it reads.</summary>
internal sealed record RecordedDraw(
    ColorTargetState Pipeline,
    ulong BindGroup,
    TextureViewHandle Texture,
    Filter Filter,
    Viewport Viewport,
    ScissorRect Scissor,
    SpritePushData Push,
    DrawArguments Arguments,
    SpriteInstance[] Instances);
