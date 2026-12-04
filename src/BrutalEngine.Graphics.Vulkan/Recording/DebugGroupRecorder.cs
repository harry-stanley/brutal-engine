using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the debug groups and pass labels of a frame's command stream (docs/design/graphics-vulkan.md section 11,
/// "Timestamps", its "Labels" bullet): <c>vkCmdBeginDebugUtilsLabelEXT</c> and <c>vkCmdEndDebugUtilsLabelEXT</c>
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:423-424</c>), when labels are on.
/// </summary>
/// <remarks>
/// <para>
/// <b>Labels.</b> With labels on, every debug group becomes a begin label at its push and an end label at its pop, and
/// a pass with a label a begin label before the pass begins and an end label after it ends; a group with the default
/// label gets an empty name, and a pass with the default label gets no label. A label's name is its UTF-8 bytes from
/// <see cref="BackendObjectTable.GetLabel"/>, copied into a <see cref="DebugNames.BufferSize"/>-byte stack buffer with a
/// terminating NUL and cut at a character when longer (<see cref="DebugNames.Copy"/>), with no color. A label the
/// handle table never interned throws <see cref="StaleHandleException"/> from it, before any call of its record. With
/// labels off, nothing is called and no label is read.
/// </para>
/// <para>
/// <b>Balance.</b> The front end rejects groups that don't balance within a pass and within the frame, so this is a
/// check against its bugs, made whether labels are on or not: a pop with no group open, or with only groups opened
/// before the open pass, is the <see cref="ErrorKind.Native"/> error <see cref="Unbalanced"/> with no call; so is a pass
/// end while a group opened in the pass is still open (<see cref="CheckPassEnd"/>, before the pass's end is recorded),
/// and a frame that ends with a group open (<see cref="Finish"/>, after its last record).
/// </para>
/// <para>
/// A value on the stack of one <see cref="FrameRecorder.Record"/> call, which owns its group depth; the device's owner
/// thread uses it. No member allocates managed memory, except to throw.
/// </para>
/// </remarks>
internal unsafe struct DebugGroupRecorder
{
    /// <summary>The message for debug groups that don't balance within a pass or the frame.</summary>
    internal const string Unbalanced = "debug group records don't balance within the pass or the frame";

    private readonly FrameRecorder.INative _native;
    private readonly VkCommandBuffer _commands;
    private readonly bool _labels;
    private int _depth;
    private int _passDepth;
    private bool _passLabelled;

    /// <summary>Starts with no group and no pass open.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="labels">Whether labels are recorded: the device enabled <c>VK_EXT_debug_utils</c>.</param>
    public DebugGroupRecorder(FrameRecorder.INative native, VkCommandBuffer commands, bool labels)
    {
        _native = native;
        _commands = commands;
        _labels = labels;
    }

    /// <summary>Opens a debug group, with a begin label when labels are on.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables; the label is read from <see cref="RecorderContext.Objects"/>.</param>
    /// <returns>Success.</returns>
    /// <exception cref="StaleHandleException">Labels are on, and the label was never interned.</exception>
    public Result Push(in DebugGroupCommand command, in RecorderContext context)
    {
        if (_labels)
        {
            BeginLabel(command.Label, context);
        }

        _depth++;
        return Result.Success;
    }

    /// <summary>Closes the innermost debug group, with an end label when labels are on.</summary>
    /// <returns>Success, or <see cref="Unbalanced"/> with no call.</returns>
    public Result Pop()
    {
        if (_depth <= _passDepth)
        {
            return new EngineError(ErrorKind.Native, Unbalanced);
        }

        _depth--;
        if (_labels)
        {
            _native.EndLabel(_commands);
        }

        return Result.Success;
    }

    /// <summary>Opens a pass's groups, with a begin label when labels are on and the pass has a label.</summary>
    /// <param name="label">The pass's label; <c>default</c> for none.</param>
    /// <param name="context">The device's tables; the label is read from <see cref="RecorderContext.Objects"/>.</param>
    /// <exception cref="StaleHandleException">Labels are on, and the label isn't null and was never interned.</exception>
    public void BeginPass(DebugLabel label, in RecorderContext context)
    {
        bool labelled = _labels && !label.IsNull;
        if (labelled)
        {
            BeginLabel(label, context);
        }

        _passDepth = _depth;
        _passLabelled = labelled;
    }

    /// <summary>Checks that every group opened in the pass is closed, before the pass's end is recorded.</summary>
    /// <returns>Success, or <see cref="Unbalanced"/>.</returns>
    public readonly Result CheckPassEnd() => _depth == _passDepth ? Result.Success : new EngineError(ErrorKind.Native, Unbalanced);

    /// <summary>Closes the pass's groups after its end is recorded, with the end label of a labelled pass.</summary>
    public void EndPass()
    {
        if (_passLabelled)
        {
            _native.EndLabel(_commands);
        }

        _passDepth = 0;
    }

    /// <summary>Checks that the frame closed every group, after its last record.</summary>
    /// <returns>Success, or <see cref="Unbalanced"/>.</returns>
    public readonly Result Finish() => _depth == 0 ? Result.Success : new EngineError(ErrorKind.Native, Unbalanced);

    private readonly void BeginLabel(DebugLabel label, in RecorderContext context)
    {
        ReadOnlySpan<byte> utf8Name = context.Objects.GetLabel(label);

        // Sound: the name buffer and the label are stack locals, valid for the whole call, which copies the name.
        byte* name = stackalloc byte[DebugNames.BufferSize];
        _ = DebugNames.Copy(utf8Name, new Span<byte>(name, DebugNames.BufferSize));
        VkDebugUtilsLabelEXT info = new() { LabelName = name };
        _native.BeginLabel(_commands, &info);
    }
}
