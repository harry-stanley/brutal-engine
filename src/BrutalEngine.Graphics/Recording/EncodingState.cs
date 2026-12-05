using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;

namespace BrutalEngine.Graphics.Recording;

/// <summary>
/// The open frame's pass state, which checks the pass-order encoding rules of docs/design/graphics.md section 9 and the
/// attachments when a command is encoded and appends the command with resolved ids.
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
/// its attachment list the first time a render pass is begun.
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

    /// <summary>The kinds of pass, and none.</summary>
    internal enum PassKind
    {
        /// <summary>No pass is open.</summary>
        None,

        /// <summary>A render pass.</summary>
        Render,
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

    /// <summary>Starts a frame: no pass.</summary>
    public void BeginFrame()
    {
        ClosePass();
        (_pass, _passCount) = (-1, 0);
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

    /// <summary>The checks and recording of a pass encoder's <c>End</c>.</summary>
    /// <param name="pass">The encoder's pass.</param>
    /// <param name="kind">The encoder's kind.</param>
    /// <param name="stream">The frame's stream; <see langword="null"/> on a lost device.</param>
    /// <param name="api">The calling member, for the messages.</param>
    public void End(int pass, PassKind kind, CommandWriter? stream, string api)
    {
        ThrowIfNotOpen(pass, kind, api);
        stream?.Append(CommandKind.EndRenderPass, new EndPassCommand { TimestampQueryIndex = -1 });
        ClosePass();
    }

    private static InvalidOperationException Rule(string api, string problem) => new($"{api}: {problem}.");

    private void OpenPass(PassKind kind)
    {
        (_kind, _pass) = (kind, _passCount++);
    }

    private void ClosePass()
    {
        _kind = PassKind.None;
    }

    // The encoder's pass must be the open one: an ended pass's encoder, or one of another kind, is refused.
    private void ThrowIfNotOpen(int pass, PassKind kind, string api)
    {
        if (_kind != kind || _pass != pass)
        {
            throw Rule(api, string.Create(CultureInfo.InvariantCulture, $"the encoder's pass {pass} has ended; use the encoder of the open pass"));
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
}
