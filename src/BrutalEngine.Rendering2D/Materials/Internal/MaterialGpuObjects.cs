using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The GPU objects of a custom <see cref="Material"/>, and its hold on the shader's modules
/// (docs/design/rendering2d-materials.md, sections 3 and 8).
/// </summary>
/// <remarks>On the device's owner thread; the device checks that on every call.</remarks>
/// <param name="device">The device; not owned.</param>
/// <param name="modules">The modules of the material's shader.</param>
internal sealed class MaterialGpuObjects(GraphicsDevice device, ShaderModules modules)
{
    // Room for all 16 parameters, a slot of 16 bytes each.
    private const int ParameterBytes = 256;

    // What destroys each object that exists, the newest on top. The lowest one lets go of the shader's modules.
    private readonly Stack<Action> _made = new();

    /// <summary>
    /// Makes the layout of the material's bind group, which has exactly the shader's bindings of set 1; then the buffer of
    /// the parameters and the sampler, each when the shader binds one. All or nothing. The modules are held from here on.
    /// </summary>
    /// <param name="shader">The shader, which keeps <see cref="ReflectionRules"/>.</param>
    /// <param name="name">The material's name, for the objects' debug names.</param>
    /// <param name="filter">The sampler's filter.</param>
    /// <returns>Success; or the device's first error unchanged, with everything before it undone.</returns>
    /// <remarks>
    /// An exception also undoes it. Reporting a loss runs the handlers of <see cref="GraphicsDevice.DeviceLost"/>, which may
    /// recover or dispose the device, or dispose the shader, before this returns the loss.
    /// </remarks>
    internal Result Make(Shader2D shader, string name, Filter filter)
    {
        List<BindGroupLayoutEntry> entries = [];
        for (int i = 0; i < shader.BindingCount; i++)
        {
            ShaderBinding2D binding = shader.GetBinding(i);
            if (binding.Set == ReflectionRules.MaterialSet)
            {
                entries.Add(new BindGroupLayoutEntry(binding.Binding, ShaderStages.Fragment, binding.Type));
            }
        }

        string debugName = $"Rendering2D material {Shader2D.Shown(name)}";
        bool complete = false;
        try
        {
            modules.Hold();
            _made.Push(modules.Release);
            Result made = Take(
                device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = entries.ToArray(), DebugName = debugName + " (layout)" }),
                device.Destroy);
            if (made.IsSuccess && entries.Exists(entry => entry.Binding == ReflectionRules.ParametersBinding))
            {
                BufferDescription buffer = new()
                {
                    Size = ParameterBytes,
                    Usage = BufferUsage.Uniform | BufferUsage.CopyDestination,
                    DebugName = debugName + " (parameters)",
                };
                made = Take(device.CreateBuffer(buffer), device.Destroy);
            }

            if (made.IsSuccess && entries.Exists(entry => entry.Binding == ReflectionRules.SamplerBinding))
            {
                SamplerDescription sampler = new()
                {
                    MinFilter = filter,
                    MagFilter = filter,
                    AddressU = AddressMode.ClampToEdge,
                    AddressV = AddressMode.ClampToEdge,
                    DebugName = debugName + " (sampler)",
                };
                made = Take(device.CreateSampler(sampler), device.Destroy);
            }

            complete = made.IsSuccess;
            return made;
        }
        finally
        {
            if (!complete)
            {
                Destroy();
            }
        }
    }

    /// <summary>Destroys the objects that exist, the newest first, and lets go of the shader's modules.</summary>
    /// <remarks>
    /// As <see cref="ShaderModules.Release"/>: also on a lost device, passing over what is gone already. When the device has
    /// no memory to queue an object, its exception comes out, and another call goes on with that object.
    /// </remarks>
    internal void Destroy()
    {
        while (_made.TryPeek(out Action? destroy))
        {
            try
            {
                destroy();
            }
            catch (Exception exception) when (exception is StaleHandleException or ObjectDisposedException)
            {
                // Gone already.
            }

            _ = _made.Pop();
        }
    }

    /// <summary>
    /// Forgets the objects without a call to the device, whose recovery discards them. The hold on the shader's modules never
    /// ends then, so nothing destroys those either.
    /// </summary>
    internal void Forget() => _made.Clear();

    // A creation's result, with what it made noted for Destroy.
    private Result Take<T>(Result<T> created, Action<T> destroy)
    {
        if (!created.TryGetValue(out T? made))
        {
            return created.Error;
        }

        _made.Push(() => destroy(made));
        return Result.Success;
    }
}
