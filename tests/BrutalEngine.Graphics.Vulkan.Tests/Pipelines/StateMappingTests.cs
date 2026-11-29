using System;
using System.Diagnostics;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Undefined enum values in the vertex and stage mappings: the front end validated every value, so an
/// undefined one is internal misuse and throws <see cref="UnreachableException"/> naming the enum and the value. The
/// acceptance of every defined value is in each mapping's own table and its every-member row.
/// </summary>
public sealed class StateMappingTests
{
    // Below each range, past its last member, and both ends of int; for the stage flags, a bit past the last member
    // alone and next to defined bits, every bit, and the sign bit alone.
    [Theory]
    [InlineData("format", -1, "VertexFormat -1")]
    [InlineData("format", 11, "VertexFormat 11")]
    [InlineData("format", int.MinValue, "VertexFormat -2147483648")]
    [InlineData("format", int.MaxValue, "VertexFormat 2147483647")]
    [InlineData("size", -1, "VertexFormat -1")]
    [InlineData("size", 11, "VertexFormat 11")]
    [InlineData("size", int.MinValue, "VertexFormat -2147483648")]
    [InlineData("inputRate", -1, "VertexStepMode -1")]
    [InlineData("inputRate", 2, "VertexStepMode 2")]
    [InlineData("inputRate", int.MinValue, "VertexStepMode -2147483648")]
    [InlineData("stages", 8, "ShaderStages 8")]
    [InlineData("stages", 9, "ShaderStages 9")]
    [InlineData("stages", 15, "ShaderStages 15")]
    [InlineData("stages", 16, "ShaderStages 16")]
    [InlineData("stages", -1, "ShaderStages -1")]
    [InlineData("stages", int.MinValue, "ShaderStages -2147483648")]
    public void UndefinedValue_Throws(string mapping, int value, string named)
    {
        UnreachableException error = Assert.Throws<UnreachableException>(() => Map(mapping, value));

        Assert.Contains(named, error.Message, StringComparison.Ordinal);
    }

    private static void Map(string mapping, int value)
    {
        switch (mapping)
        {
            case "format":
                _ = VertexMapping.ToFormat((VertexFormat)value);
                break;
            case "size":
                _ = VertexMapping.SizeOf((VertexFormat)value);
                break;
            case "inputRate":
                _ = VertexMapping.ToInputRate((VertexStepMode)value);
                break;
            case "stages":
                _ = StageMapping.ToPipelineStages((ShaderStages)value);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mapping), mapping, "Not a mapping.");
        }
    }
}
