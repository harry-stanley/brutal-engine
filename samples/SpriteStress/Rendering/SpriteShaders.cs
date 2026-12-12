using System;
using System.IO;
using BrutalEngine.Graphics;

namespace SpriteStress.Rendering;

/// <summary>
/// The sprite shader's SPIR-V modules, cooked from <c>Shaders/sprite.slang</c> (listed in <c>Shaders/shaders.cook.json</c>)
/// and embedded in the sample's assembly.
/// </summary>
/// <remarks>Stateless and thread-safe; every call reads the embedded resource again, and allocates.</remarks>
internal static class SpriteShaders
{
    /// <summary>The vertex module's manifest resource name.</summary>
    public const string VertexResourceName = "SpriteStress.Shaders.sprite.vertexMain.spv";

    /// <summary>The fragment module's manifest resource name.</summary>
    public const string FragmentResourceName = "SpriteStress.Shaders.sprite.fragmentMain.spv";

    /// <summary>The entry point of both modules: the cook tool names every entry point <c>main</c>.</summary>
    public const string EntryPoint = "main";

    /// <summary>Describes one embedded module as a single SPIR-V code entry.</summary>
    /// <param name="resourceName"><see cref="VertexResourceName"/> or <see cref="FragmentResourceName"/>.</param>
    /// <param name="debugName">The module's debug name.</param>
    /// <returns>The description, owning a new array with the module's bytes.</returns>
    /// <exception cref="InvalidOperationException">The assembly has no resource of that name.</exception>
    public static ShaderModuleDescription Module(string resourceName, string debugName)
    {
        using Stream resource = typeof(SpriteShaders).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"SpriteStress is missing its embedded resource {resourceName}.");
        byte[] code = new byte[resource.Length];
        resource.ReadExactly(code);
        return new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = debugName };
    }
}
