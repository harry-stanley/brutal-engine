using System.IO;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Shaders;

/// <summary>
/// The test shaders' cooked SPIR-V, embedded from this folder (shaders.cook.json lists the sources; CI's cook job
/// re-cooks them and fails on any byte difference).
/// </summary>
internal static class TestShaders
{
    /// <summary>The vertex entry point of triangle.slang.</summary>
    public const string Vertex = "triangle.vertMain.spv";

    /// <summary>The fragment entry point of triangle.slang.</summary>
    public const string Fragment = "triangle.fragMain.spv";

    /// <summary>The compute entry point of bindings.slang, which reads every binding type in two sets.</summary>
    public const string Compute = "bindings.csMain.spv";

    /// <summary>The compute entry point of dispatch.slang, which writes its push constants and its group ids.</summary>
    public const string Dispatch = "dispatch.csMain.spv";

    /// <summary>The compute entry point of matrices.slang, which writes the push-constant matrices it sees.</summary>
    public const string Matrices = "matrices.csMain.spv";

    /// <summary>
    /// Gets the names of the modules the shader module factory's tests create: every embedded module but
    /// <see cref="Dispatch"/> and <see cref="Matrices"/>, which the recorder's compute and push-constant layout tests create.
    /// </summary>
    public static string[] All => [Vertex, Fragment, Compute];

    /// <summary>Reads an embedded module's bytes into a new array.</summary>
    public static byte[] Load(string name)
    {
        using Stream? stream = typeof(TestShaders).Assembly.GetManifestResourceStream("Shaders/" + name);
        Assert.True(stream is not null, $"Shaders/{name} isn't embedded");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>A module description with the embedded module as its one SPIR-V entry.</summary>
    public static ShaderModuleDescription Module(string name, string? debugName = null) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, Load(name)) }, DebugName = debugName };
}
