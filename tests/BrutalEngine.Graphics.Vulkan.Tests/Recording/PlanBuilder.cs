using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Builds a frame plan's command stream with the front end's own command writer (<see cref="GraphicsInternals"/>), in a
/// tracked block that <see cref="Dispose"/> frees and checks for leaks. The plan's spans point into the writer's block:
/// valid until the next append or <see cref="Dispose"/>.
/// </summary>
internal sealed class PlanBuilder : IDisposable
{
    private readonly TrackingAllocator _allocator = new(new HeapAllocator(), "plan");
    private readonly object _writer;

    public PlanBuilder(int initialCapacity = 4096) => _writer = GraphicsInternals.NewWriter(_allocator, initialCapacity);

    /// <summary>Gets the stream written so far.</summary>
    public ReadOnlySpan<byte> Commands => GraphicsInternals.Written(_writer);

    /// <summary>Gets a plan over the stream written so far, in slot 0 with no acquired image.</summary>
    public FramePlan Plan => GraphicsInternals.NewFramePlan(0, 0, Commands, []);

    public PlanBuilder Add<T>(CommandKind kind, in T payload)
        where T : unmanaged
    {
        GraphicsInternals.Append(_writer, kind, in payload);
        return this;
    }

    public PlanBuilder Add<T, TTrailing>(CommandKind kind, in T payload, ReadOnlySpan<TTrailing> trailing)
        where T : unmanaged
        where TTrailing : unmanaged
    {
        GraphicsInternals.Append(_writer, kind, in payload, trailing);
        return this;
    }

    /// <summary>Appends a begin record with the given color attachments and, if given, the depth one after them.</summary>
    public PlanBuilder BeginPass(ReadOnlySpan<AttachmentCommand> colors, AttachmentCommand? depth = null)
    {
        AttachmentCommand[] attachments = depth is { } d ? [.. colors, d] : colors.ToArray();
        BeginRenderPassCommand pass = new() { ColorCount = colors.Length, HasDepth = depth is not null, TimestampQueryIndex = -1 };
        return Add(CommandKind.BeginRenderPass, pass, (ReadOnlySpan<AttachmentCommand>)attachments);
    }

    public PlanBuilder EndPass() => Add(CommandKind.EndRenderPass, new EndPassCommand { TimestampQueryIndex = -1 });

    /// <summary>Appends a record of a kind with its payload's default value and an empty trailing part.</summary>
    public PlanBuilder AddDefault(CommandKind kind) => kind switch
    {
        CommandKind.Barrier => Add(kind, default(BarrierCommand), ReadOnlySpan<ResourceTransition>.Empty),
        CommandKind.CopyBufferToBuffer => Add(kind, default(CopyBufferToBufferCommand)),
        CommandKind.CopyBufferToTexture or CommandKind.CopyTextureToBuffer => Add(kind, default(CopyBufferTextureCommand)),
        CommandKind.CopyTextureToTexture => Add(kind, default(CopyTextureToTextureCommand)),
        CommandKind.BeginRenderPass => Add(kind, default(BeginRenderPassCommand), ReadOnlySpan<AttachmentCommand>.Empty),
        CommandKind.EndRenderPass or CommandKind.EndComputePass => Add(kind, default(EndPassCommand)),
        CommandKind.BeginComputePass => Add(kind, default(BeginComputePassCommand)),
        CommandKind.SetPipeline => Add(kind, default(SetPipelineCommand)),
        CommandKind.SetBindGroup => Add(kind, default(SetBindGroupCommand)),
        CommandKind.SetVertexBuffer => Add(kind, default(SetVertexBufferCommand)),
        CommandKind.SetIndexBuffer => Add(kind, default(SetIndexBufferCommand)),
        CommandKind.SetViewport => Add(kind, default(SetViewportCommand)),
        CommandKind.SetScissor => Add(kind, default(SetScissorCommand)),
        CommandKind.PushConstants => Add(kind, default(PushConstantsCommand), ReadOnlySpan<byte>.Empty),
        CommandKind.Draw => Add(kind, default(DrawCommand)),
        CommandKind.DrawIndexed => Add(kind, default(DrawIndexedCommand)),
        CommandKind.Dispatch => Add(kind, default(DispatchCommand)),
        CommandKind.PushDebugGroup or CommandKind.PopDebugGroup => Add(kind, default(DebugGroupCommand)),
        CommandKind.ClearSwapchainImage => Add(kind, default(ClearSwapchainImageCommand)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public void Dispose()
    {
        ((IDisposable)_writer).Dispose();
        _allocator.ThrowIfLeaks();
    }
}
