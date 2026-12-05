using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Validation;

namespace BrutalEngine.Graphics;

/// <content>Shader module, layout and pipeline creation (docs/design/graphics.md sections 7 and 8).</content>
public sealed partial class GraphicsDevice
{
    private const string CreateShaderModuleApi = nameof(GraphicsDevice) + "." + nameof(CreateShaderModule);
    private const string CreateBindGroupLayoutApi = nameof(GraphicsDevice) + "." + nameof(CreateBindGroupLayout);
    private const string CreatePipelineLayoutApi = nameof(GraphicsDevice) + "." + nameof(CreatePipelineLayout);
    private const string CreateGraphicsPipelineApi = nameof(GraphicsDevice) + "." + nameof(CreateGraphicsPipeline);
    private const string CreateComputePipelineApi = nameof(GraphicsDevice) + "." + nameof(CreateComputePipeline);

    /// <summary>Creates a shader module from cooked shader code.</summary>
    /// <param name="description">The module's code, one entry per format, and its debug name.</param>
    /// <returns>
    /// The module's handle; the device owns the module until <see cref="Destroy(ShaderModuleHandle)"/> or
    /// <see cref="Dispose"/>. Fails with <see cref="ErrorKind.Unsupported"/> when no entry has a format the backend
    /// consumes, or <see cref="ErrorKind.InvalidData"/> when the driver rejects valid-looking code. Other backend failures
    /// are returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/> after device
    /// loss, reported as for <see cref="CreateBuffer"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Two entries have the same format, or SPIR-V code is empty, isn't a whole number of 4-byte words, or doesn't start
    /// with the magic number <c>0x07230203</c>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">An entry's format isn't a <see cref="ShaderCodeFormat"/> member.</exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend module is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every shader module handle slot is live or retired (the kind's handle allocator is exhausted); the new backend module
    /// is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The code is checked structurally before the backend sees it, and read during the call only. A non-empty debug name
    /// names the backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<ShaderModuleHandle> CreateShaderModule(in ShaderModuleDescription description)
    {
        ThrowIfUnusable(CreateShaderModuleApi);
        PipelineValidator.Validate(description);
        if (IsLostCore)
        {
            return LostError(CreateShaderModuleApi);
        }

        Result<ulong> created = _backend.CreateShaderModule(description);
        return created.TryGetValue(out ulong id)
            ? new ShaderModuleHandle(Register(BackendObjectKind.ShaderModule, id, description.DebugName, link: default))
            : CreationFailed(CreateShaderModuleApi, created.Error);
    }

    /// <summary>Creates a bind group layout.</summary>
    /// <param name="description">The layout's bindings and debug name.</param>
    /// <returns>
    /// The layout's handle; the device owns the layout until <see cref="Destroy(BindGroupLayoutHandle)"/> or
    /// <see cref="Dispose"/>. A backend failure is returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or
    /// <see cref="ErrorKind.Unavailable"/> after device loss, reported as for <see cref="CreateBuffer"/>.
    /// </returns>
    /// <exception cref="ArgumentException">Two entries have the same binding number.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A binding number is negative, a count is below 1, a visibility has flags that aren't <see cref="ShaderStages"/>
    /// members, or a type isn't a <see cref="BindingType"/> member.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend layout is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every bind group layout handle slot is live or retired (the kind's handle allocator is exhausted); the new backend
    /// layout is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// Destroying the layout doesn't affect pipeline layouts already created from it. A non-empty debug name names the
    /// backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<BindGroupLayoutHandle> CreateBindGroupLayout(in BindGroupLayoutDescription description)
    {
        ThrowIfUnusable(CreateBindGroupLayoutApi);
        PipelineValidator.Validate(description);
        if (IsLostCore)
        {
            return LostError(CreateBindGroupLayoutApi);
        }

        Result<ulong> created = _backend.CreateBindGroupLayout(description);
        return created.TryGetValue(out ulong id)
            ? new BindGroupLayoutHandle(Register(BackendObjectKind.BindGroupLayout, id, description.DebugName, link: default))
            : CreationFailed(CreateBindGroupLayoutApi, created.Error);
    }

    /// <summary>Creates a pipeline layout: the bind group layouts of each group number and the push-constant range.</summary>
    /// <param name="description">The bind group layouts (index = group number), the push-constant range and the debug name.</param>
    /// <returns>
    /// The layout's handle; the device owns the layout until <see cref="Destroy(PipelineLayoutHandle)"/> or
    /// <see cref="Dispose"/>. A backend failure is returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or
    /// <see cref="ErrorKind.Unavailable"/> after device loss, reported as for <see cref="CreateBuffer"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A bind group layout is the null handle; the push-constant size isn't a multiple of 4, or is above 0 with no stages.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// A bind group layout isn't a live bind group layout of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live layout here.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// There are more bind group layouts than <see cref="GraphicsLimits.MaxBindGroups"/>, the push-constant size is negative
    /// or above <see cref="GraphicsLimits.MaxPushConstantBytes"/>, or its stages have flags that aren't
    /// <see cref="ShaderStages"/> members.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend layout is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every pipeline layout handle slot is live or retired (the kind's handle allocator is exhausted); the new backend
    /// layout is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The description is checked against <see cref="Capabilities"/> before the backend sees it. Destroying the layout, or
    /// one of its bind group layouts, doesn't affect pipelines already created from it. Misuse throws on a lost device too:
    /// the description, the limits and the handles are checked before a lost device's refusal. A non-empty debug name names
    /// the backend object. Owner thread. Allocates.
    /// </remarks>
    public Result<PipelineLayoutHandle> CreatePipelineLayout(in PipelineLayoutDescription description)
    {
        ThrowIfUnusable(CreatePipelineLayoutApi);
        PipelineValidator.Validate(description);
        GraphicsLimits limits = Capabilities.Limits;
        ReadOnlySpan<BindGroupLayoutHandle> layouts = description.BindGroupLayouts.Span;
        if (layouts.Length > limits.MaxBindGroups)
        {
            throw OverLimit(nameof(description), nameof(PipelineLayoutDescription.BindGroupLayouts), layouts.Length, nameof(GraphicsLimits.MaxBindGroups), limits.MaxBindGroups, description.DebugName);
        }

        if (description.PushConstants.Size > limits.MaxPushConstantBytes)
        {
            throw OverLimit(nameof(description), "PushConstants.Size", description.PushConstants.Size, nameof(GraphicsLimits.MaxPushConstantBytes), limits.MaxPushConstantBytes, description.DebugName);
        }

        foreach (BindGroupLayoutHandle layout in layouts)
        {
            _handles.ThrowIfNotLive(BackendObjectKind.BindGroupLayout, layout.Value, nameof(description));
        }

        if (IsLostCore)
        {
            return LostError(CreatePipelineLayoutApi);
        }

        Result<ulong> created = _backend.CreatePipelineLayout(description);
        return created.TryGetValue(out ulong id)
            ? new PipelineLayoutHandle(Register(BackendObjectKind.PipelineLayout, id, description.DebugName, link: default))
            : CreationFailed(CreatePipelineLayoutApi, created.Error);
    }

    /// <summary>Creates a graphics pipeline: its shaders, vertex layout, fixed-function state and target formats.</summary>
    /// <param name="description">The pipeline's layout, stages, state, target formats, sample count and debug name.</param>
    /// <returns>
    /// The pipeline's handle; the device owns the pipeline until <see cref="Destroy(GraphicsPipelineHandle)"/> or
    /// <see cref="Dispose"/>. Fails with <see cref="ErrorKind.Unsupported"/> when <see cref="GetFormatSupport"/> lacks a
    /// use a target needs: <see cref="FormatSupport.ColorTarget"/> for each color target, also
    /// <see cref="FormatSupport.Blendable"/> for one that blends, <see cref="FormatSupport.DepthStencilTarget"/> for the
    /// depth format, and <see cref="FormatSupport.Multisample"/> for each target when the sample count is above 1; or when
    /// a sample count above 1 with color targets isn't in <see cref="GraphicsLimits.ColorSampleCounts"/>. The message names
    /// the target, its format and what is missing. Fails with <see cref="ErrorKind.InvalidData"/> when the driver rejects
    /// the shaders. Other backend failures are returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or
    /// <see cref="ErrorKind.Unavailable"/> after device loss, reported as for <see cref="CreateBuffer"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The layout or a stage's module is the null handle; an entry point is <see langword="null"/> or empty; there is
    /// neither a color target nor a depth state; a target's format is of the wrong kind; or two vertex attributes share a
    /// location.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// The layout or a stage's module isn't a live object of this device: it was destroyed already, or was never issued
    /// here. A handle from another device is detected only when its index or generation doesn't match a live one here.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// There are more color targets than <see cref="GraphicsLimits.MaxColorTargets"/>; a value is outside its enum; the
    /// sample count isn't 1, 2, 4, 8 or 16; a stride, location or offset is negative; or an attribute ends past its
    /// buffer's stride.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend pipeline is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every graphics pipeline handle slot is live or retired (the kind's handle allocator is exhausted); the new backend
    /// pipeline is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The description is checked, then the handles and limits, then (on a device that isn't lost) the format support;
    /// only then does the backend see it. Compiling may take milliseconds: create pipelines at load time. Destroying the
    /// layout or the modules afterwards doesn't affect the pipeline. A non-empty debug name names the backend object.
    /// Owner thread. Allocates.
    /// </remarks>
    public Result<GraphicsPipelineHandle> CreateGraphicsPipeline(GraphicsPipelineDescription description)
    {
        ThrowIfUnusable(CreateGraphicsPipelineApi);
        PipelineValidator.Validate(description);
        _handles.ThrowIfNotLive(BackendObjectKind.PipelineLayout, description.Layout.Value, nameof(description));
        _handles.ThrowIfNotLive(BackendObjectKind.ShaderModule, description.Vertex.Module.Value, nameof(description));
        if (description.Fragment is { } fragment)
        {
            _handles.ThrowIfNotLive(BackendObjectKind.ShaderModule, fragment.Module.Value, nameof(description));
        }

        ReadOnlySpan<ColorTargetState> targets = description.ColorTargets.Span;
        int maxTargets = Capabilities.Limits.MaxColorTargets;
        if (targets.Length > maxTargets)
        {
            throw OverLimit(nameof(description), nameof(GraphicsPipelineDescription.ColorTargets), targets.Length, nameof(GraphicsLimits.MaxColorTargets), maxTargets, description.DebugName);
        }

        if (IsLostCore)
        {
            return LostError(CreateGraphicsPipelineApi);
        }

        if (TryRefuseTargets(description, out EngineError unsupported))
        {
            return unsupported;
        }

        Result<ulong> created = _backend.CreateGraphicsPipeline(description);
        return created.TryGetValue(out ulong id)
            ? new GraphicsPipelineHandle(Register(BackendObjectKind.GraphicsPipeline, id, description.DebugName, link: default))
            : CreationFailed(CreateGraphicsPipelineApi, created.Error);
    }

    /// <summary>Creates a compute pipeline.</summary>
    /// <param name="description">The pipeline's layout, compute stage and debug name.</param>
    /// <returns>
    /// The pipeline's handle; the device owns the pipeline until <see cref="Destroy(ComputePipelineHandle)"/> or
    /// <see cref="Dispose"/>. Fails with <see cref="ErrorKind.InvalidData"/> when the driver rejects the shader. Other
    /// backend failures are returned unchanged: <see cref="ErrorKind.OutOfMemory"/>, or <see cref="ErrorKind.Unavailable"/>
    /// after device loss, reported as for <see cref="CreateBuffer"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The layout or the module is the null handle, or the entry point is <see langword="null"/> or empty.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// The layout or the module isn't a live object of this device: it was destroyed already, or was never issued here. A
    /// handle from another device is detected only when its index or generation doesn't match a live one here.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The device's handle table couldn't grow; the new backend pipeline is destroyed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every compute pipeline handle slot is live or retired (the kind's handle allocator is exhausted); the new backend
    /// pipeline is destroyed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// The description is checked, then the handles; misuse throws on a lost device too, before the lost refusal.
    /// Destroying the layout or the module afterwards doesn't affect the pipeline. A non-empty debug name names the backend
    /// object. Owner thread. Allocates.
    /// </remarks>
    public Result<ComputePipelineHandle> CreateComputePipeline(ComputePipelineDescription description)
    {
        ThrowIfUnusable(CreateComputePipelineApi);
        PipelineValidator.Validate(description);
        _handles.ThrowIfNotLive(BackendObjectKind.PipelineLayout, description.Layout.Value, nameof(description));
        _handles.ThrowIfNotLive(BackendObjectKind.ShaderModule, description.Compute.Module.Value, nameof(description));
        if (IsLostCore)
        {
            return LostError(CreateComputePipelineApi);
        }

        Result<ulong> created = _backend.CreateComputePipeline(description);
        return created.TryGetValue(out ulong id)
            ? new ComputePipelineHandle(Register(BackendObjectKind.ComputePipeline, id, description.DebugName, link: default))
            : CreationFailed(CreateComputePipelineApi, created.Error);
    }

    // The format support each target needs (color: ColorTarget, Blendable when it blends; depth: DepthStencilTarget;
    // Multisample for both above 1 sample), then the color sample count; the first gap is the Unsupported error.
    private bool TryRefuseTargets(GraphicsPipelineDescription description, out EngineError error)
    {
        FormatSupport multisample = description.SampleCount > 1 ? FormatSupport.Multisample : FormatSupport.None;
        ReadOnlySpan<ColorTargetState> targets = description.ColorTargets.Span;
        for (int i = 0; i < targets.Length; i++)
        {
            FormatSupport blend = targets[i].Blend is null ? FormatSupport.None : FormatSupport.Blendable;
            FormatSupport needed = FormatSupport.ColorTarget | blend | multisample;
            if (TryRefuseFormat(description, string.Create(CultureInfo.InvariantCulture, $"ColorTargets[{i}]"), targets[i].Format, needed, out error))
            {
                return true;
            }
        }

        if (description.Depth is { } depth && TryRefuseFormat(description, "Depth", depth.Format, FormatSupport.DepthStencilTarget | multisample, out error))
        {
            return true;
        }

        SampleCounts counts = Capabilities.Limits.ColorSampleCounts;
        if (description.SampleCount > 1 && !targets.IsEmpty && (counts & (SampleCounts)description.SampleCount) == 0)
        {
            error = new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"CreateGraphicsPipeline '{description.DebugName}': {description.SampleCount} samples aren't supported for color targets on this device (supported counts: {counts})."));
            return true;
        }

        error = default;
        return false;
    }

    private bool TryRefuseFormat(GraphicsPipelineDescription description, string target, TextureFormat format, FormatSupport needed, out EngineError error)
    {
        FormatSupport missing = needed & ~_backend.GetFormatSupport(format);
        error = missing == FormatSupport.None ? default : new EngineError(ErrorKind.Unsupported, string.Create(
            CultureInfo.InvariantCulture,
            $"CreateGraphicsPipeline '{description.DebugName}': {target} format {format} lacks {missing} support on this device."));
        return missing != FormatSupport.None;
    }

    // A description value above one of the device's limits; the message names the field, the limit and the debug name.
    private static ArgumentOutOfRangeException OverLimit(string paramName, string field, long actual, string limit, long maximum, string? debugName) =>
        new(paramName, string.Create(
            CultureInfo.InvariantCulture,
            $"{field} is {actual}, above the device's {limit} ({maximum}) (debug name '{debugName}')."));
}
