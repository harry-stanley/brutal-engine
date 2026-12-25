using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The GPU objects of a <see cref="Shader2D"/>: a shader module for each of its entry points
/// (docs/design/rendering2d-materials.md, section 8).
/// </summary>
/// <remarks>
/// The shader holds them from the start, and each material that uses the shader does too. They are destroyed with the last
/// hold. On the device's owner thread; the device checks that on every call.
/// </remarks>
/// <param name="device">The device; not owned.</param>
/// <param name="count">The number of entry points.</param>
internal sealed class ShaderModules(GraphicsDevice device, int count)
{
    // The first _made of them exist.
    private readonly ShaderModuleHandle[] _modules = new ShaderModuleHandle[count];
    private int _made;
    private int _holds = 1;

    /// <summary>Makes the modules, in the order of the entry points. All or nothing.</summary>
    /// <param name="name">The shader's name, for the modules' debug names.</param>
    /// <param name="payload">The whole payload. It is only read during the call.</param>
    /// <param name="content">What <see cref="ShaderPayload.Read"/> has read from it.</param>
    /// <returns>Success; or the device's first error unchanged, with the modules before it destroyed.</returns>
    /// <remarks>
    /// An exception also destroys them. Reporting a loss runs the handlers of <see cref="GraphicsDevice.DeviceLost"/>, which
    /// may recover or dispose the device before this returns the loss.
    /// </remarks>
    internal Result Make(string name, ReadOnlySpan<byte> payload, ShaderPayload content)
    {
        try
        {
            while (_made < _modules.Length)
            {
                ShaderCodeRange code = content.Code[_made];
                Result<ShaderModuleHandle> created = device.CreateShaderModule(new ShaderModuleDescription
                {
                    Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, payload.Slice(code.Offset, code.Length).ToArray()) },
                    DebugName = $"Rendering2D shader {Shader2D.Shown(name)} ({Shader2D.Shown(content.EntryPoints[_made].Name)})",
                });
                if (!created.TryGetValue(out ShaderModuleHandle module))
                {
                    return created.Error;
                }

                _modules[_made++] = module;
            }

            return Result.Success;
        }
        finally
        {
            if (_made < _modules.Length)
            {
                Destroy();
            }
        }
    }

    /// <summary>Keeps the modules for one more user, until its <see cref="Release"/>.</summary>
    internal void Hold() => _holds++;

    /// <summary>Ends one hold. The last one destroys the modules that exist, the newest first. Allocates nothing.</summary>
    /// <remarks>
    /// Also on a lost device, which still counts them. One that is gone already is passed over: a device that was disposed
    /// first has destroyed its objects, and so has one that recovered while <see cref="Make"/> was running. When the device
    /// has no memory to queue a module, its exception comes out; the hold stays, and another call goes on with that module.
    /// </remarks>
    internal void Release()
    {
        if (_holds == 1)
        {
            Destroy();
        }

        _holds--;
    }

    /// <summary>Forgets the modules without a call to the device, whose recovery discards them.</summary>
    internal void Forget() => _made = 0;

    private void Destroy()
    {
        while (_made > 0)
        {
            try
            {
                device.Destroy(_modules[_made - 1]);
            }
            catch (Exception exception) when (exception is StaleHandleException or ObjectDisposedException)
            {
                // Gone already.
            }

            _made--;
        }
    }
}
