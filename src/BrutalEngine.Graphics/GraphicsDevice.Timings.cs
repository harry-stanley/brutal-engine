using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics;

/// <content>Pass encoding state (docs/design/graphics.md section 9).</content>
public sealed partial class GraphicsDevice
{
    // The open frame's passes and debug groups; made with the device.
    private readonly EncodingState _passes = new();

    /// <summary>
    /// The pass state of the open frame for a pass or debug-group call, after the owner-thread and disposal guards and a
    /// check that the caller belongs to the open frame.
    /// </summary>
    /// <param name="frameNumber">The frame the caller (a command list or a pass encoder) belongs to.</param>
    /// <param name="api">The calling member, for the exceptions.</param>
    /// <param name="stream">The frame's command stream; <see langword="null"/> on a lost device, where nothing is recorded.</param>
    /// <returns>The state, tied to this device.</returns>
    /// <exception cref="InvalidOperationException">No frame is open, or the caller belongs to another frame.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    internal EncodingState PassState(long frameNumber, string api, out CommandWriter? stream)
    {
        ThrowIfUnusable(api);
        if (!_frameOpen || frameNumber != _frameNumber)
        {
            throw new InvalidOperationException(
                $"{api}: the caller belongs to frame {frameNumber}, which isn't the open frame (open frame: {(_frameOpen ? _frameNumber : -1)}). Use the command list the last BeginFrame returned, and its encoders.");
        }

        stream = IsLostCore ? null : _slots[CurrentSlot()].Commands;
        return _passes.Bind(this, _handles);
    }

    /// <summary>Begins a pass of the open frame: <see cref="CommandList.BeginRenderPass"/>'s device side.</summary>
    /// <param name="commands">The open frame's list.</param>
    /// <param name="description">The pass.</param>
    /// <returns>The pass's encoder.</returns>
    internal RenderPassEncoder BeginRenderPass(CommandList commands, in RenderPassDescription description)
    {
        EncodingState state = PassState(commands.FrameNumber, nameof(CommandList) + "." + nameof(CommandList.BeginRenderPass), out CommandWriter? stream);
        return new RenderPassEncoder(this, commands.FrameNumber, state.BeginRenderPass(description, stream));
    }

    /// <summary>Begins a compute pass of the open frame: <see cref="CommandList.BeginComputePass"/>'s device side.</summary>
    /// <param name="commands">The open frame's list.</param>
    /// <param name="label">The pass's label.</param>
    /// <returns>The pass's encoder.</returns>
    internal ComputePassEncoder BeginComputePass(CommandList commands, DebugLabel label)
    {
        EncodingState state = PassState(commands.FrameNumber, nameof(CommandList) + "." + nameof(CommandList.BeginComputePass), out CommandWriter? stream);
        return new ComputePassEncoder(this, commands.FrameNumber, state.BeginComputePass(label, stream));
    }

    /// <summary>Throws unless a label is the null label or one this device interned.</summary>
    /// <param name="label">The label.</param>
    /// <exception cref="StaleHandleException"><paramref name="label"/> isn't null and isn't a label of this device.</exception>
    internal void ThrowIfLabelInvalid(DebugLabel label)
    {
        if (!label.IsNull && !_labels.IsValid(label.Value))
        {
            throw new StaleHandleException(label.Value);
        }
    }

    /// <summary>Finds the first of some textures that a live, usable bind group binds a view of.</summary>
    /// <param name="group">A live bind group whose references are live.</param>
    /// <param name="textures">The textures to look for.</param>
    /// <returns>The texture found, or the null handle.</returns>
    internal Handle FindGroupTexture(Handle group, ReadOnlySpan<Handle> textures) => _bindGroups.FindTexture(_handles, group, textures);
}
