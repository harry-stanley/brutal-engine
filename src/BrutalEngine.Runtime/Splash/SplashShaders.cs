using System;
using System.IO;
using BrutalEngine.Graphics;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// The splash quad's SPIR-V modules, cooked from <c>Shaders/splash.slang</c> and embedded in this assembly
/// (docs/design/runtime.md section 5; ADR-0012).
/// </summary>
/// <remarks>Stateless and thread-safe; every call reads the embedded resource again.</remarks>
internal static class SplashShaders
{
    /// <summary>The vertex module's manifest resource name.</summary>
    public const string VertexResourceName = "BrutalEngine.Runtime.Shaders.splash.vertexMain.spv";

    /// <summary>The fragment module's manifest resource name.</summary>
    public const string FragmentResourceName = "BrutalEngine.Runtime.Shaders.splash.fragmentMain.spv";

    /// <summary>The entry point of both modules: the cook tool names every entry point <c>main</c>.</summary>
    public const string EntryPoint = "main";

    /// <summary>Describes one embedded module as a single SPIR-V code entry.</summary>
    /// <param name="resourceName"><see cref="VertexResourceName"/> or <see cref="FragmentResourceName"/>.</param>
    /// <param name="debugName">The module's debug name.</param>
    /// <returns>The description, owning a new array with the module's bytes.</returns>
    /// <exception cref="InvalidOperationException">The assembly has no resource of that name.</exception>
    /// <remarks>Allocates the code array and the description's entry array.</remarks>
    public static ShaderModuleDescription Module(string resourceName, string debugName) => new()
    {
        Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, Load(typeof(SplashShaders).Assembly.GetManifestResourceStream(resourceName), resourceName)) },
        DebugName = debugName,
    };

    /// <summary>Reads a resource stream to its end and disposes it.</summary>
    /// <param name="resource">The stream, or <see langword="null"/> when the resource is missing. Owned: disposed here.</param>
    /// <param name="resourceName">The resource's name, for the error.</param>
    /// <returns>A new array with the stream's bytes.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="resource"/> is <see langword="null"/>.</exception>
    internal static byte[] Load(Stream? resource, string resourceName)
    {
        if (resource is null)
        {
            throw new InvalidOperationException($"BrutalEngine.Runtime is missing its embedded resource {resourceName}.");
        }

        using (resource)
        {
            byte[] bytes = new byte[resource.Length];
            resource.ReadExactly(bytes);
            return bytes;
        }
    }
}
