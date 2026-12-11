using System.IO;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Shaders;

/// <summary>
/// The suite's cooked SPIR-V, embedded from this folder (shaders.cook.json lists the sources; CI's cook job re-cooks
/// them and fails on any byte difference).
/// </summary>
internal static class ConformanceShaders
{
    /// <summary>The vertex entry point of pass.slang: a float4 position and a float4 colour, passed through.</summary>
    public const string Vertex = "pass.vertMain.spv";

    /// <summary>The vertex entry point of pass.slang that takes one attribute of each integer vertex format.</summary>
    public const string IntegerVertex = "pass.vertInts.spv";

    /// <summary>The fragment entry point of pass.slang, which writes the interpolated colour.</summary>
    public const string Fragment = "pass.fragMain.spv";

    /// <summary>The compute entry point of compute.slang, which writes its push-constant matrices and its group ids.</summary>
    public const string Compute = "compute.csMain.spv";

    /// <summary>
    /// The fragment entry point of sample.slang: samples the texture at binding 0 with the sampler at binding 1, at
    /// <see cref="Vertex"/>'s interpolated colour's x and y, then scales and offsets it by the uniform block at binding 2.
    /// </summary>
    public const string Sample = "sample.fragSample.spv";

    /// <summary>A module description with the embedded module as its one SPIR-V entry.</summary>
    public static ShaderModuleDescription Module(string name) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, Load("Shaders/" + name)) }, DebugName = name };

    /// <summary>Reads an embedded resource of this assembly into a new array.</summary>
    /// <param name="logicalName">The resource's logical name: <c>Shaders/&lt;file&gt;</c> or <c>Golden/&lt;file&gt;</c>.</param>
    public static byte[] Load(string logicalName)
    {
        using Stream? stream = typeof(ConformanceShaders).Assembly.GetManifestResourceStream(logicalName);
        Assert.True(stream is not null, $"{logicalName} isn't embedded");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
