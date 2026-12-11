using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;

namespace BrutalEngine.Graphics.Recording;

/// <summary>
/// The open frame's pass and debug-group state, which checks every encoding rule of docs/design/graphics.md section 9
/// when a command is encoded and appends the command with resolved ids, and the labelled passes of each frame slot,
/// which section 11's timings read.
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
/// its lists past the most an earlier frame needed: attachments, vertex slots, bind group indices, nested debug groups,
/// and the labelled passes, whose lists grow in every slot at once.
/// </para>
/// </remarks>
internal sealed class EncodingState
{
    private const int NoQuery = -1;

    private readonly SlotPasses[] _slots = [new(), new(), new()];
    private GraphicsDevice? _device;
    private HandleTables? _handles;

    private PassKind _kind;
    private int _pass = -1;
    private int _passCount;
    private int _slot;
    private int _endQuery = NoQuery;
    private TextureFormat[] _colorFormats = [];
    private int _colorCount;
    private TextureFormat _depthFormat;
    private int _sampleCount;
    private Handle[] _attachments = [];
    private int _attachmentCount;
    private AttachmentCommand[] _attachmentCommands = [];

    private PipelineTracking? _pipeline;
    private Handle[] _groups = [];
    private int[] _vertexSlots = new int[8];
    private int _vertexSlotCount;
    private bool _indexBound;

    private DebugLabel[] _labels = new DebugLabel[8];
    private ulong[] _ticks = new ulong[16];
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

    /// <summary>Starts a frame: no pass, no debug group, and an empty list of labelled passes in its slot.</summary>
    /// <param name="slot">The frame's slot, from 0 to 2.</param>
    /// <param name="frameNumber">The frame's number.</param>
    public void BeginFrame(int slot, long frameNumber)
    {
        ClosePass();
        (_pass, _passCount, _slot, _frameDepth) = (-1, 0, slot, 0);
        _slots[slot].Begin(frameNumber);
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
    /// <param name="timestamps">Whether the device has <see cref="GraphicsFeatures.TimestampQueries"/> enabled.</param>
    /// <returns>The pass's index in the frame.</returns>
    public int BeginRenderPass(in RenderPassDescription description, CommandWriter? stream, bool timestamps)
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
            _attachmentCommands[i] = Attachment(i, depth: false, color.View, color.Load, color.Store, ref samples, out _colorFormats[i], Param) with { ClearColor = color.Clear };
        }

        TextureFormat depthFormat = TextureFormat.Undefined;
        if (description.Depth is { } depth)
        {
            if (!(depth.Clear >= 0 && depth.Clear <= 1))
            {
                throw new ArgumentOutOfRangeException(Param, string.Create(CultureInfo.InvariantCulture, $"{Api}: the depth attachment's clear depth {depth.Clear} isn't from 0 to 1."));
            }

            _attachmentCommands[colors.Length] = Attachment(colors.Length, depth: true, depth.View, depth.Load, depth.Store, ref samples, out depthFormat, Param) with { ClearDepth = depth.Clear };
        }

        int count = colors.Length + (description.Depth is null ? 0 : 1);
        int query = Query(description.Label, timestamps);
        stream?.Append(CommandKind.BeginRenderPass, new BeginRenderPassCommand
        {
            ColorCount = colors.Length,
            HasDepth = description.Depth is not null,
            Label = description.Label,
            TimestampQueryIndex = query,
        }, (ReadOnlySpan<AttachmentCommand>)_attachmentCommands.AsSpan(0, count));
        OpenPass(PassKind.Render, description.Label, query);
        (_colorCount, _depthFormat, _sampleCount, _attachmentCount) = (colors.Length, depthFormat, samples, count);
        return _pass;
    }

    /// <summary>The checks and recording of <see cref="CommandList.BeginComputePass"/>, whose documentation is the contract.</summary>
    /// <param name="label">The pass's label.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="timestamps">Whether the device has <see cref="GraphicsFeatures.TimestampQueries"/> enabled.</param>
    /// <returns>The pass's index in the frame.</returns>
    public int BeginComputePass(DebugLabel label, CommandWriter? stream, bool timestamps)
    {
        const string Api = nameof(CommandList) + "." + nameof(CommandList.BeginComputePass);
        ThrowIfPassOpen(Api);
        Device.ThrowIfLabelInvalid(label);
        int query = Query(label, timestamps);
        stream?.Append(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = label, TimestampQueryIndex = query });
        OpenPass(PassKind.Compute, label, query);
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
        PipelineTracking tracking = Handles.GetPipeline(objectKind, pipeline);
        if (kind == PassKind.Render && !MatchesAttachments(tracking))
        {
            throw Rule(api, string.Create(
                CultureInfo.InvariantCulture,
                $"pipeline '{Handles.GetDebugName(objectKind, pipeline)}' targets {Formats(tracking.ColorFormats, tracking.DepthFormat, tracking.SampleCount)}, but the pass's attachments are {Formats(_colorFormats.AsSpan(0, _colorCount), _depthFormat, _sampleCount)}"));
        }

        stream?.Append(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = id, IsCompute = kind == PassKind.Compute });
        if (_pipeline is null || _pipeline.Layout != tracking.Layout)
        {
            // A different pipeline layout disturbs every bound group, as Vulkan does.
            Array.Clear(_groups);
            EnsureGroupRoom(tracking.Groups.Length);
        }

        _pipeline = tracking;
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
        PipelineTracking pipeline = _pipeline ?? throw Rule(api, "no pipeline is set in the pass; call SetPipeline first");
        ReadOnlySpan<BindGroupLayoutHandle> layouts = pipeline.Groups;
        if (index >= layouts.Length || layouts[index].Value != Handles.GetGroup(group.Value).Layout)
        {
            throw Rule(api, string.Create(
                CultureInfo.InvariantCulture,
                $"bind group '{Handles.GetDebugName(BackendObjectKind.BindGroup, group.Value)}' wasn't created from the bind group layout the pipeline layout has at index {index} (it has {layouts.Length} group(s))"));
        }

        Handle sampled = Device.FindGroupTexture(group.Value, _attachments.AsSpan(0, _attachmentCount));
        if (!sampled.IsNull)
        {
            throw Rule(api, $"bind group '{Handles.GetDebugName(BackendObjectKind.BindGroup, group.Value)}' binds texture '{Handles.GetDebugName(BackendObjectKind.Texture, sampled)}', an attachment of the pass; a texture can't be both in one pass");
        }

        stream?.Append(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = index, BindGroup = id });
        _groups[index] = group.Value;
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
        bool known = _vertexSlots.AsSpan(0, _vertexSlotCount).Contains(slot);
        if (!known && _vertexSlotCount == _vertexSlots.Length)
        {
            Array.Resize(ref _vertexSlots, _vertexSlots.Length * 2);
        }

        stream?.Append(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = slot, Buffer = id, Offset = offset });
        if (!known)
        {
            _vertexSlots[_vertexSlotCount++] = slot;
        }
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

    /// <summary>The checks and recording of a pass encoder's <c>PushConstants</c>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="kind">The encoder's kind.</param>
    /// <param name="data">The value's bytes.</param>
    /// <param name="offset">The byte offset in the push-constant range.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void PushConstants(int pass, PassKind kind, ReadOnlySpan<byte> data, int offset, CommandWriter? stream, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        PipelineTracking pipeline = _pipeline ?? throw Rule(api, "no pipeline is set in the pass; call SetPipeline first");
        PushConstantRange range = pipeline.PushConstants;
        if ((long)offset + data.Length > range.Size)
        {
            throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"{data.Length} byte(s) at offset {offset} don't lie inside the pipeline layout's {range.Size}-byte push-constant range"));
        }

        stream?.Append(CommandKind.PushConstants, new PushConstantsCommand { Stages = range.Stages, Offset = offset, Size = data.Length }, data);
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

        stream?.Append(kind == PassKind.Render ? CommandKind.EndRenderPass : CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = _endQuery });
        ClosePass();
    }

    /// <summary>Returns the labelled passes a frame recorded in its slot, while no later frame has begun there.</summary>
    /// <param name="frameNumber">The frame's number.</param>
    /// <param name="slot">The frame's slot.</param>
    /// <param name="passes">Each labelled pass's index in the frame, in order; pass <c>i</c>'s queries are <c>2i</c> and <c>2i + 1</c>.</param>
    /// <param name="labels">Each labelled pass's label, in the same order.</param>
    /// <returns><see langword="false"/> when the slot's last frame isn't <paramref name="frameNumber"/>.</returns>
    public bool TryGetPasses(long frameNumber, int slot, out ReadOnlySpan<int> passes, out ReadOnlySpan<DebugLabel> labels)
    {
        SlotPasses entry = _slots[slot];
        bool found = entry.Frame == frameNumber;
        passes = found ? entry.Passes.AsSpan(0, entry.Count) : default;
        labels = found ? entry.Labels.AsSpan(0, entry.Count) : default;
        return found;
    }

    /// <summary>Returns the device's tick buffer, grown to hold a count of ticks.</summary>
    /// <param name="count">The ticks needed.</param>
    /// <returns>The first <paramref name="count"/> ticks of the buffer. Allocates only when the buffer grows.</returns>
    public Span<ulong> Ticks(int count)
    {
        if (_ticks.Length < count)
        {
            _ticks = new ulong[count];
        }

        return _ticks.AsSpan(0, count);
    }

    private static InvalidOperationException Rule(string api, string problem) => new($"{api}: {problem}.");

    private static string Formats(ReadOnlySpan<TextureFormat> colors, TextureFormat depth, int samples) =>
        string.Create(CultureInfo.InvariantCulture, $"color [{string.Join(", ", colors.ToArray())}], depth {depth}, {samples} sample(s)");

    // The query index of a pass's start, or none; its end is the next index. Makes room for the pass in the slot's list
    // first, so nothing can fail once the pass is recorded.
    private int Query(DebugLabel label, bool timestamps)
    {
        if (!timestamps || label.IsNull)
        {
            return NoQuery;
        }

        SlotPasses slot = _slots[_slot];
        if (slot.Count == slot.Capacity)
        {
            GrowSlots(slot.Capacity * 2);
        }

        return slot.Count * 2;
    }

    // Grows every slot's list, not only the open frame's, to at least a capacity: a run that records the same passes each
    // frame then allocates in the frame that needs the room, not again in the first frame of each other slot. Every
    // array is made before any list takes one, so a failure leaves every list as it was.
    private void GrowSlots(int capacity)
    {
        var grown = new (int[] Passes, DebugLabel[] Labels)[_slots.Length];
        for (int i = 0; i < grown.Length; i++)
        {
            grown[i] = _slots[i].Capacity < capacity ? (new int[capacity], new DebugLabel[capacity]) : default;
        }

        for (int i = 0; i < grown.Length; i++)
        {
            if (grown[i].Passes is not null)
            {
                _slots[i].MoveTo(grown[i].Passes, grown[i].Labels);
            }
        }
    }

    private void OpenPass(PassKind kind, DebugLabel label, int query)
    {
        if (query != NoQuery)
        {
            _slots[_slot].Add(_passCount, label);
        }

        (_kind, _pass, _endQuery, _pipeline, _vertexSlotCount, _indexBound, _passDepth) = (kind, _passCount++, query == NoQuery ? NoQuery : query + 1, null, 0, false, 0);
        Array.Clear(_groups);
    }

    private void ClosePass()
    {
        (_kind, _pipeline, _attachmentCount, _colorCount, _passDepth) = (PassKind.None, null, 0, 0, 0);
        Array.Clear(_groups);
    }

    // The encoder's pass must be the open one: an ended pass's encoder, or one of another kind, is refused.
    private void ThrowIfNotOpen(int pass, PassKind kind, string api)
    {
        if (_kind != kind || _pass != pass)
        {
            throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"the encoder's pass {pass} has ended; use the encoder of the open pass"));
        }
    }

    // A draw or dispatch needs the pass's pipeline and a group at every index its layout declares; a draw also needs a
    // vertex buffer at every slot the pipeline declares.
    private void ThrowIfNotDrawable(int pass, PassKind kind, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        PipelineTracking pipeline = _pipeline ?? throw Rule(api, "no pipeline is set in the pass; call SetPipeline first");
        for (int i = 0; i < pipeline.Groups.Length; i++)
        {
            if (_groups[i].IsNull)
            {
                throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"no bind group is set at index {i}, which the pipeline layout declares; call SetBindGroup after SetPipeline"));
            }
        }

        for (int slot = 0; slot < pipeline.VertexBufferCount; slot++)
        {
            if (!_vertexSlots.AsSpan(0, _vertexSlotCount).Contains(slot))
            {
                throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"no vertex buffer is set at slot {slot}, which the pipeline declares; call SetVertexBuffer first"));
            }
        }
    }

    private bool MatchesAttachments(PipelineTracking pipeline)
    {
        ReadOnlySpan<TextureFormat> colors = pipeline.ColorFormats;
        bool matches = colors.Length == _colorCount && pipeline.DepthFormat == _depthFormat && pipeline.SampleCount == _sampleCount;
        for (int i = 0; matches && i < colors.Length; i++)
        {
            matches = colors[i] == _colorFormats[i];
        }

        return matches;
    }

    // One attachment's checks and command: a live view of a texture with the usage, defined operations, and the same
    // sample count as the attachments before it. Records the texture for the sampling rule.
    private AttachmentCommand Attachment(int index, bool depth, TextureViewHandle view, LoadOp load, StoreOp store, ref int samples, out TextureFormat format, string paramName)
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
        format = target.Format;
        _attachments[index] = texture;
        return new AttachmentCommand { View = id, Load = load, Store = store };
    }

    // An attachment's name for a message, made only on the throw path.
    private static string Name(int index, bool depth) =>
        depth ? "the depth attachment" : string.Create(CultureInfo.InvariantCulture, $"color attachment {index}");

    // The attachment arrays hold the most attachments a pass can have: the color targets, then the depth one at the end.
    private void EnsureAttachmentRoom(int count)
    {
        if (_attachmentCommands.Length < count)
        {
            (_attachmentCommands, _attachments, _colorFormats) = (new AttachmentCommand[count], new Handle[count], new TextureFormat[count - 1]);
        }
    }

    private void EnsureGroupRoom(int count)
    {
        if (_groups.Length < count)
        {
            _groups = new Handle[count];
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

    /// <summary>One frame slot's labelled passes, from its last <see cref="BeginFrame"/>.</summary>
    private sealed class SlotPasses
    {
        private int[] _passes = new int[8];
        private DebugLabel[] _labels = new DebugLabel[8];

        public long Frame { get; private set; } = -1;

        public int Count { get; private set; }

        public int Capacity => _labels.Length;

        public int[] Passes => _passes;

        public DebugLabel[] Labels => _labels;

        public void Begin(long frameNumber) => (Frame, Count) = (frameNumber, 0);

        // Copies the list into larger arrays, which it keeps from then on; allocates nothing.
        public void MoveTo(int[] passes, DebugLabel[] labels)
        {
            _passes.CopyTo(passes, 0);
            _labels.CopyTo(labels, 0);
            (_passes, _labels) = (passes, labels);
        }

        public void Add(int pass, DebugLabel label)
        {
            _passes[Count] = pass;
            _labels[Count++] = label;
        }
    }
}
