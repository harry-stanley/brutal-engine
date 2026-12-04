using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Pipelines;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the compute passes, dispatches and push constants of a frame's command stream (docs/design/graphics-vulkan.md
/// section 9, "Shader modules and pipelines", its "Push constants" bullet, and section 13, rule 3): <c>vkCmdDispatch</c>
/// and <c>vkCmdPushConstants</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs</c>: 126 and 131), one raw call per
/// record.
/// </summary>
/// <remarks>
/// <para>
/// <b>Passes.</b> A compute pass has no native begin or end: its records only open and close the pass this recorder
/// tracks. A dispatch outside a compute pass, and a compute pass end with none open, are the
/// <see cref="ErrorKind.Native"/> error <see cref="NoComputePass"/> with no call.
/// </para>
/// <para>
/// <b>Pipelines.</b> <see cref="OnPipeline"/> sees every pipeline record the draw recorder has bound, and keeps the last
/// one's layout and whether any of them was a compute pipeline. A dispatch in a compute pass before any compute pipeline
/// record is <see cref="NoComputePipeline"/> with no call (the pass is checked first), and a push before any pipeline
/// record <see cref="NoPipeline"/>: the front end's encoders already reject both, and drivers crash on a dispatch with no
/// pipeline bound instead of reporting it.
/// </para>
/// <para>
/// <b>Push constants.</b> A push record's bytes go to the driver straight from the stream's trailing part, on the last
/// pipeline's layout, with its stages mapped to flags and its offset as given (Vulkan requires, among others, an offset
/// and a size that are multiples of 4 and inside the layout's range). A record whose
/// <see cref="PushConstantsCommand.Size"/> isn't the length of its trailing part, or which has no bytes, is
/// <see cref="MalformedPushConstants"/> with no call, so the driver never reads outside the record. Stages with a bit that
/// isn't a <see cref="ShaderStages"/> member throw <see cref="ArgumentOutOfRangeException"/>, as
/// <see cref="BindingTypeMapping.MapStages"/> does. Group counts are recorded as given.
/// </para>
/// <para>
/// A value on the stack of one <see cref="FrameRecorder.Record"/> call, which owns its pass and pipeline state; the
/// device's owner thread uses it. No member allocates managed memory, except to throw.
/// </para>
/// </remarks>
internal unsafe struct ComputeRecorder
{
    /// <summary>The message for a dispatch, or a compute pass end, with no compute pass open.</summary>
    internal const string NoComputePass = "dispatch or compute pass end record comes outside a compute pass";

    /// <summary>The message for a dispatch with no compute pipeline bound before it.</summary>
    internal const string NoComputePipeline = "dispatch record comes before any compute pipeline record";

    /// <summary>The message for a push record with no pipeline bound before it.</summary>
    internal const string NoPipeline = "push constants record comes before any pipeline record";

    /// <summary>The message for a push record whose size isn't its byte count, or which has no bytes.</summary>
    internal const string MalformedPushConstants = "push constants record's size doesn't match its bytes";

    private readonly FrameRecorder.INative _native;
    private readonly VkCommandBuffer _commands;
    private VkPipelineLayout _layout;
    private bool _hasPipeline;
    private bool _hasComputePipeline;
    private bool _inPass;

    /// <summary>Starts outside a compute pass, with no pipeline bound.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording.</param>
    public ComputeRecorder(FrameRecorder.INative native, VkCommandBuffer commands)
    {
        _native = native;
        _commands = commands;
    }

    /// <summary>Keeps the layout of a pipeline record the draw recorder has just bound, and whether it is compute.</summary>
    /// <param name="command">The record's payload, whose id is live in the table its kind names.</param>
    /// <param name="context">The device's tables.</param>
    public void OnPipeline(in SetPipelineCommand command, in RecorderContext context)
    {
        // The draw recorder bound this id from the same table during this record, so the lookup finds it.
        _ = (command.IsCompute ? context.ComputePipelines : context.GraphicsPipelines).TryGet(command.Pipeline, out PipelineCache.Entry pipeline);
        _layout = pipeline.Layout;
        _hasPipeline = true;
        _hasComputePipeline |= command.IsCompute;
    }

    /// <summary>Opens a compute pass.</summary>
    /// <returns>Success.</returns>
    public Result BeginPass()
    {
        _inPass = true;
        return Result.Success;
    }

    /// <summary>Closes the open compute pass.</summary>
    /// <returns>Success, or <see cref="NoComputePass"/>.</returns>
    public Result EndPass()
    {
        if (!_inPass)
        {
            return new EngineError(ErrorKind.Native, NoComputePass);
        }

        _inPass = false;
        return Result.Success;
    }

    /// <summary>Records a push of the record's bytes on the last pipeline's layout.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="bytes">The record's trailing part.</param>
    /// <returns>Success after the call, or <see cref="NoPipeline"/> or <see cref="MalformedPushConstants"/> with no call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The stages have a bit that isn't a <see cref="ShaderStages"/> member.</exception>
    public readonly Result PushConstants(in PushConstantsCommand command, ReadOnlySpan<byte> bytes)
    {
        if (!_hasPipeline)
        {
            return new EngineError(ErrorKind.Native, NoPipeline);
        }

        if (bytes.IsEmpty || bytes.Length != command.Size)
        {
            return new EngineError(ErrorKind.Native, MalformedPushConstants);
        }

        VkShaderStageFlags stages = BindingTypeMapping.MapStages(command.Stages);

        // Sound: the bytes are the record's trailing part, Size of them, in the stream the caller keeps valid for the
        // call; the command copies them.
        fixed (byte* values = bytes)
        {
            _native.PushConstants(_commands, _layout, stages, command.Offset, command.Size, values);
        }

        return Result.Success;
    }

    /// <summary>Records a dispatch of the record's group counts.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>Success after the call, or <see cref="NoComputePass"/> or <see cref="NoComputePipeline"/> with no call.</returns>
    public readonly Result Dispatch(in DispatchCommand command)
    {
        if (!_inPass)
        {
            return new EngineError(ErrorKind.Native, NoComputePass);
        }

        if (!_hasComputePipeline)
        {
            return new EngineError(ErrorKind.Native, NoComputePipeline);
        }

        _native.Dispatch(_commands, command.GroupCountX, command.GroupCountY, command.GroupCountZ);
        return Result.Success;
    }
}
