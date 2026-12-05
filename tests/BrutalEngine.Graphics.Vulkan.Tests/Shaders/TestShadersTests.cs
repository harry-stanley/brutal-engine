using System;
using System.Buffers.Binary;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Shaders;

public sealed class TestShadersTests
{
    // The cook tool targets the spirv_1_6 profile, which only the header's version word shows: byte-identity checks stay
    // green if the target changes, because the output changes consistently. Word 0 is the magic number 0x07230203 and
    // word 1 the version, 0x00MMmm00 (SPIR-V specification 2.3, "Physical Layout of a SPIR-V Module and Instruction").
    [Theory]
    [InlineData(TestShaders.Vertex)]
    [InlineData(TestShaders.Fragment)]
    [InlineData(TestShaders.Compute)]
    [InlineData(TestShaders.Dispatch)]
    [InlineData(TestShaders.Matrices)]
    public void Embedded_EachModule_IsSpirV16(string name)
    {
        byte[] bytes = TestShaders.Load(name);

        Assert.True(bytes.Length > 20 && bytes.Length % 4 == 0, $"{name}: {bytes.Length} bytes");
        Assert.Equal(0x07230203u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.Equal(0x00010600u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
    }
}
