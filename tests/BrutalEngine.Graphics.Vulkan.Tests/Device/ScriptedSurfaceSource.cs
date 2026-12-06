using System;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;

/// <summary>
/// A window's surface source over a real one, with a scripted extension list or a surface creation that fails or throws,
/// so a device's surface paths can be driven where a real window can't. Counts the surface creations it was asked for.
/// </summary>
internal sealed class ScriptedSurfaceSource(IVulkanSurfaceSource inner) : IVulkanSurfaceSource
{
    public static readonly EngineError Error = new(ErrorKind.Native, "SDL_Vulkan_CreateSurface failed: scripted");

    private byte[][]? _extensions;

    public enum Creation
    {
        Forward,
        Fail,
        Throw,
    }

    public Creation Mode { get; init; }

    /// <summary>Sets the extension names reported instead of the real source's; the real ones when never set.</summary>
    public string[] Extensions
    {
        init => _extensions = Array.ConvertAll(value, Encoding.UTF8.GetBytes);
    }

    public int Calls { get; private set; }

    public int RequiredInstanceExtensionCount => _extensions?.Length ?? inner.RequiredInstanceExtensionCount;

    public ReadOnlySpan<byte> GetRequiredInstanceExtension(int index) => _extensions is null ? inner.GetRequiredInstanceExtension(index) : _extensions[index];

    public Result<nint> CreateVulkanSurface(nint instance)
    {
        Calls++;
        return Mode switch
        {
            Creation.Fail => Error,
            Creation.Throw => throw new ObjectDisposedException("window"),
            _ => inner.CreateVulkanSurface(instance),
        };
    }
}
