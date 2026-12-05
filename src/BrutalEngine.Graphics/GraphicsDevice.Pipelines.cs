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

    // A description value above one of the device's limits; the message names the field, the limit and the debug name.
    private static ArgumentOutOfRangeException OverLimit(string paramName, string field, long actual, string limit, long maximum, string? debugName) =>
        new(paramName, string.Create(
            CultureInfo.InvariantCulture,
            $"{field} is {actual}, above the device's {limit} ({maximum}) (debug name '{debugName}')."));
}
