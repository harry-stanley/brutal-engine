using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;

namespace BrutalEngine.Graphics.Recording;

/// <summary>
/// The open frame's pass and debug-group state, which checks the pass-order, pipeline and debug-group encoding rules of
/// docs/design/graphics.md section 9 when a command is encoded and appends the command with resolved ids.
/// </summary>
/// <remarks>
/// <para>
/// Each call checks everything first, then appends (unless the stream is <see langword="null"/>: a lost device, where
/// the rules still hold and the state still moves on), then changes the state; so a call that throws, the stream's
/// growth included, leaves both unchanged. The device guards each call (owner thread, disposal, the open frame) before
/// it gets here.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread only. Allocates no managed memory, except the exceptions and the growth of
/// its lists past the most an earlier frame needed: attachments and nested debug groups.
/// </para>
/// </remarks>
internal sealed class EncodingState
{
    private GraphicsDevice? _device;
    private HandleTables? _handles;

    private PassKind _kind;
    private int _pass = -1;
    private int _passCount;
    private AttachmentCommand[] _attachmentCommands = [];

    private bool _hasPipeline;
    private bool _indexBound;

    private DebugLabel[] _labels = new DebugLabel[8];
    private int _frameDepth;
    private int _passDepth;

    /// <summary>The kinds of pass, and none.</summary>
    internal enum PassKind
    {
        /// <summary>No pass is open.</summary>
        None,

        /// <summary>A render pass.</summary>
        Render,

        /// <summary>A compute pass.</summary>
        Compute,
    }

    private HandleTables Handles => _handles!;

    private GraphicsDevice Device => _device!;

    /// <summary>Ties the state to its device on first use; later calls only return it. Allocates nothing.</summary>
    /// <param name="device">The device that owns the state.</param>
    /// <param name="handles">The device's handle tables.</param>
    /// <returns>This state.</returns>
    public EncodingState Bind(GraphicsDevice device, HandleTables handles)
    {
        _device ??= device;
        _handles ??= handles;
        return this;
    }

    /// <summary>Starts a frame: no pass and no debug group.</summary>
    public void BeginFrame()
    {
        ClosePass();
        (_pass, _passCount, _frameDepth) = (-1, 0, 0);
    }

    /// <summary>Throws when the open frame can't be submitted: a pass is open, or a frame debug group is.</summary>
    /// <param name="api">The calling member, for the message.</param>
    /// <exception cref="InvalidOperationException">A pass or a debug group is open.</exception>
    public void ThrowIfUnfinished(string api)
    {
        ThrowIfPassOpen(api);
        if (_frameDepth > 0)
        {
            throw Rule(api, $"{_frameDepth} debug group(s) pushed in the frame aren't popped; call PopDebugGroup first");
        }
    }

    /// <summary>Throws while a pass is open, for a command that only runs between passes (a copy, a submission).</summary>
    /// <param name="api">The calling member, for the message.</param>
    /// <exception cref="InvalidOperationException">A pass is open.</exception>
    public void ThrowIfPassOpen(string api)
    {
        if (_kind != PassKind.None)
        {
            throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"pass {_pass} is open; call End on its encoder first"));
        }
    }

    /// <summary>The checks and recording of <see cref="CommandList.BeginRenderPass"/>, whose documentation is the contract.</summary>
    /// <param name="description">The pass.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <returns>The pass's index in the frame.</returns>
    public int BeginRenderPass(in RenderPassDescription description, CommandWriter? stream)
    {
        const string Api = nameof(CommandList) + "." + nameof(CommandList.BeginRenderPass);
        const string Param = nameof(description);
        ThrowIfPassOpen(Api);
        ReadOnlySpan<ColorAttachment> colors = description.ColorAttachments;
        int maxColors = Device.Capabilities.Limits.MaxColorTargets;
        if (colors.Length > maxColors)
        {
            throw new ArgumentOutOfRangeException(Param, string.Create(CultureInfo.InvariantCulture, $"{Api}: {colors.Length} color attachments are above the device's MaxColorTargets ({maxColors})."));
        }

        if (colors.IsEmpty && description.Depth is null)
        {
            throw new ArgumentException($"{Api}: a render pass needs at least one color or depth attachment.", Param);
        }

        Device.ThrowIfLabelInvalid(description.Label);
        EnsureAttachmentRoom(maxColors + 1);
        int samples = 0;
        for (int i = 0; i < colors.Length; i++)
        {
            ColorAttachment color = colors[i];
            _attachmentCommands[i] = Attachment(i, depth: false, color.View, color.Load, color.Store, ref samples, Param) with { ClearColor = color.Clear };
        }

        if (description.Depth is { } depth)
        {
            if (!(depth.Clear >= 0 && depth.Clear <= 1))
            {
                throw new ArgumentOutOfRangeException(Param, string.Create(CultureInfo.InvariantCulture, $"{Api}: the depth attachment's clear depth {depth.Clear} isn't from 0 to 1."));
            }

            _attachmentCommands[colors.Length] = Attachment(colors.Length, depth: true, depth.View, depth.Load, depth.Store, ref samples, Param) with { ClearDepth = depth.Clear };
        }

        int count = colors.Length + (description.Depth is null ? 0 : 1);
        stream?.Append(CommandKind.BeginRenderPass, new BeginRenderPassCommand
        {
            ColorCount = colors.Length,
            HasDepth = description.Depth is not null,
            Label = description.Label,
            TimestampQueryIndex = -1,
        }, (ReadOnlySpan<AttachmentCommand>)_attachmentCommands.AsSpan(0, count));
        OpenPass(PassKind.Render);
        return _pass;
    }

    /// <summary>The checks and recording of <see cref="CommandList.BeginComputePass"/>, whose documentation is the contract.</summary>
    /// <param name="label">The pass's label.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <returns>The pass's index in the frame.</returns>
    public int BeginComputePass(DebugLabel label, CommandWriter? stream)
    {
        const string Api = nameof(CommandList) + "." + nameof(CommandList.BeginComputePass);
        ThrowIfPassOpen(Api);
        Device.ThrowIfLabelInvalid(label);
        stream?.Append(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = label, TimestampQueryIndex = -1 });
        OpenPass(PassKind.Compute);
        return _pass;
    }

    /// <summary>The checks and recording of a pass encoder's <c>SetPipeline</c>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="kind">The encoder's kind.</param>
    /// <param name="pipeline">The pipeline's handle, of the kind's pipeline type.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void SetPipeline(int pass, PassKind kind, Handle pipeline, CommandWriter? stream, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        BackendObjectKind objectKind = kind == PassKind.Render ? BackendObjectKind.GraphicsPipeline : BackendObjectKind.ComputePipeline;
        ulong id = Handles.GetId(objectKind, pipeline, nameof(pipeline));
        stream?.Append(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = id, IsCompute = kind == PassKind.Compute });
        _hasPipeline = true;
    }

    /// <summary>The checks and recording of a pass encoder's <c>SetBindGroup</c>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="kind">The encoder's kind.</param>
    /// <param name="index">The group index.</param>
    /// <param name="group">The group.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void SetBindGroup(int pass, PassKind kind, int index, BindGroupHandle group, CommandWriter? stream, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ulong id = Handles.GetId(BackendObjectKind.BindGroup, group.Value, nameof(group));
        Device.ThrowIfBindGroupUnusable(group);
        if (!_hasPipeline)
        {
            throw Rule(api, "no pipeline is set in the pass; call SetPipeline first");
        }

        stream?.Append(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = index, BindGroup = id });
    }

    /// <summary>The checks and recording of <see cref="RenderPassEncoder.SetVertexBuffer"/>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="slot">The vertex buffer slot.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="offset">The byte offset.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void SetVertexBuffer(int pass, int slot, BufferHandle buffer, long offset, CommandWriter? stream)
    {
        const string Api = nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.SetVertexBuffer);
        ThrowIfNotOpen(pass, PassKind.Render, Api);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ulong id = BufferId(buffer, BufferUsage.Vertex, Api);
        stream?.Append(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = slot, Buffer = id, Offset = offset });
    }

    /// <summary>The checks and recording of <see cref="RenderPassEncoder.SetIndexBuffer"/>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="buffer">The buffer.</param>
    /// <param name="format">The index format.</param>
    /// <param name="offset">The byte offset, recorded as given.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void SetIndexBuffer(int pass, BufferHandle buffer, IndexFormat format, long offset, CommandWriter? stream)
    {
        const string Api = nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.SetIndexBuffer);
        ThrowIfNotOpen(pass, PassKind.Render, Api);
        if ((uint)format > (uint)IndexFormat.Uint32)
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, $"{Api}: the format isn't an IndexFormat member.");
        }

        ulong id = BufferId(buffer, BufferUsage.Index, Api);
        stream?.Append(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = format, Buffer = id, Offset = offset });
        _indexBound = true;
    }

    /// <summary>The recording of <see cref="RenderPassEncoder.SetViewport"/>, which takes the viewport as given.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="viewport">The viewport.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void SetViewport(int pass, in Viewport viewport, CommandWriter? stream)
    {
        ThrowIfNotOpen(pass, PassKind.Render, nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.SetViewport));
        stream?.Append(CommandKind.SetViewport, new SetViewportCommand { Viewport = viewport });
    }

    /// <summary>The recording of <see cref="RenderPassEncoder.SetScissor"/>, which takes the rectangle as given.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="scissor">The rectangle.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void SetScissor(int pass, in ScissorRect scissor, CommandWriter? stream)
    {
        ThrowIfNotOpen(pass, PassKind.Render, nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.SetScissor));
        stream?.Append(CommandKind.SetScissor, new SetScissorCommand { Scissor = scissor });
    }

    /// <summary>The checks and recording of <see cref="RenderPassEncoder.Draw"/>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="arguments">The arguments, recorded as given.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void Draw(int pass, in DrawArguments arguments, CommandWriter? stream)
    {
        ThrowIfNotDrawable(pass, PassKind.Render, nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.Draw));
        stream?.Append(CommandKind.Draw, new DrawCommand { Arguments = arguments });
    }

    /// <summary>The checks and recording of <see cref="RenderPassEncoder.DrawIndexed"/>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="arguments">The arguments, recorded as given.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void DrawIndexed(int pass, in DrawIndexedArguments arguments, CommandWriter? stream)
    {
        const string Api = nameof(RenderPassEncoder) + "." + nameof(RenderPassEncoder.DrawIndexed);
        ThrowIfNotDrawable(pass, PassKind.Render, Api);
        if (!_indexBound)
        {
            throw Rule(Api, "no index buffer is set in the pass; call SetIndexBuffer first");
        }

        stream?.Append(CommandKind.DrawIndexed, new DrawIndexedCommand { Arguments = arguments });
    }

    /// <summary>The checks and recording of <see cref="ComputePassEncoder.Dispatch"/>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="command">The group counts, recorded as given.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    public void Dispatch(int pass, in DispatchCommand command, CommandWriter? stream)
    {
        ThrowIfNotDrawable(pass, PassKind.Compute, nameof(ComputePassEncoder) + "." + nameof(ComputePassEncoder.Dispatch));
        stream?.Append(CommandKind.Dispatch, command);
    }

    /// <summary>The checks and recording of a debug group push, in the frame or in a render pass.</summary>
    /// <param name="pass">The encoder's pass, or -1 for the command list.</param>
    /// <param name="label">The group's label.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void PushDebugGroup(int pass, DebugLabel label, CommandWriter? stream, string api)
    {
        if (pass < 0)
        {
            ThrowIfPassOpen(api);
        }
        else
        {
            ThrowIfNotOpen(pass, PassKind.Render, api);
        }

        if (label.IsNull)
        {
            throw new ArgumentException($"{api}: a debug group needs a label; default(DebugLabel) names nothing.", nameof(label));
        }

        Device.ThrowIfLabelInvalid(label);
        int depth = _frameDepth + _passDepth;
        if (depth == _labels.Length)
        {
            Array.Resize(ref _labels, depth * 2);
        }

        stream?.Append(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = label });
        _labels[depth] = label;
        if (pass < 0)
        {
            _frameDepth++;
        }
        else
        {
            _passDepth++;
        }
    }

    /// <summary>The checks and recording of a debug group pop, in the frame or in a render pass.</summary>
    /// <param name="pass">The encoder's pass, or -1 for the command list.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void PopDebugGroup(int pass, CommandWriter? stream, string api)
    {
        if (pass < 0)
        {
            ThrowIfPassOpen(api);
        }
        else
        {
            ThrowIfNotOpen(pass, PassKind.Render, api);
        }

        if ((pass < 0 ? _frameDepth : _passDepth) == 0)
        {
            throw Rule(api, pass < 0 ? "no debug group pushed in the frame is open" : "no debug group pushed in the pass is open");
        }

        int top = _frameDepth + _passDepth - 1;
        stream?.Append(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = _labels[top] });
        _labels[top] = default;
        if (pass < 0)
        {
            _frameDepth--;
        }
        else
        {
            _passDepth--;
        }
    }

    /// <summary>The checks and recording of a pass encoder's <c>End</c>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="kind">The encoder's kind.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void End(int pass, PassKind kind, CommandWriter? stream, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        if (_passDepth > 0)
        {
            throw Rule(api, $"{_passDepth} debug group(s) pushed in the pass aren't popped; call PopDebugGroup first");
        }

        stream?.Append(kind == PassKind.Render ? CommandKind.EndRenderPass : CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });
        ClosePass();
    }

    private static InvalidOperationException Rule(string api, string problem) => new($"{api}: {problem}.");

    private void OpenPass(PassKind kind)
    {
        (_kind, _pass, _hasPipeline, _indexBound, _passDepth) = (kind, _passCount++, false, false, 0);
    }

    private void ClosePass()
    {
        (_kind, _hasPipeline, _passDepth) = (PassKind.None, false, 0);
    }

    // The encoder's pass must be the open one: an ended pass's encoder, or one of another kind, is refused.
    private void ThrowIfNotOpen(int pass, PassKind kind, string api)
    {
        if (_kind != kind || _pass != pass)
        {
            throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"the encoder's pass {pass} has ended; use the encoder of the open pass"));
        }
    }

    // A draw or dispatch needs the pass's pipeline.
    private void ThrowIfNotDrawable(int pass, PassKind kind, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        if (!_hasPipeline)
        {
            throw Rule(api, "no pipeline is set in the pass; call SetPipeline first");
        }
    }

    // One attachment's checks and command: a live view of a texture with the usage, defined operations, and the same
    // sample count as the attachments before it.
    private AttachmentCommand Attachment(int index, bool depth, TextureViewHandle view, LoadOp load, StoreOp store, ref int samples, string paramName)
    {
        TextureUsage usage = depth ? TextureUsage.DepthStencilTarget : TextureUsage.ColorTarget;
        ulong id = Handles.GetId(BackendObjectKind.TextureView, view.Value, paramName);
        Handle texture = Handles.GetLink(BackendObjectKind.TextureView, view.Value);
        ref readonly TextureDescription target = ref Handles.GetTexture(texture);
        if ((uint)load > (uint)LoadOp.DontCare || (uint)store > (uint)StoreOp.DontCare)
        {
            throw new ArgumentOutOfRangeException(paramName, $"BeginRenderPass: {Name(index, depth)}'s load or store operation isn't a LoadOp or StoreOp member.");
        }

        if ((target.Usage & usage) == 0)
        {
            throw new ArgumentException($"BeginRenderPass: {Name(index, depth)} is a view of texture '{target.DebugName}', which lacks {usage} usage (it has {target.Usage}).", paramName);
        }

        if (samples != 0 && target.SampleCount != samples)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"BeginRenderPass: {Name(index, depth)} has {target.SampleCount} sample(s), but the attachments before it have {samples}; every attachment needs the same count."), paramName);
        }

        samples = target.SampleCount;
        return new AttachmentCommand { View = id, Load = load, Store = store };
    }

    // An attachment's name for a message, made only on the throw path.
    private static string Name(int index, bool depth) =>
        depth ? "the depth attachment" : string.Create(CultureInfo.InvariantCulture, $"color attachment {index}");

    // The attachment array holds the most attachments a pass can have: the color targets, then the depth one.
    private void EnsureAttachmentRoom(int count)
    {
        if (_attachmentCommands.Length < count)
        {
            _attachmentCommands = new AttachmentCommand[count];
        }
    }

    private ulong BufferId(BufferHandle buffer, BufferUsage usage, string api)
    {
        ulong id = Handles.GetId(BackendObjectKind.Buffer, buffer.Value, nameof(buffer));
        BufferUsage has = Handles.GetBuffer(buffer.Value).Usage;
        if ((has & usage) == 0)
        {
            throw new ArgumentException($"{api}: buffer '{Handles.GetDebugName(BackendObjectKind.Buffer, buffer.Value)}' lacks {usage} usage (it has {has}).", nameof(buffer));
        }

        return id;
    }
}
