using System;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Undefined enum values in the vertex, raster, depth and stage mappings: the front end validated every value, so an
/// undefined one is internal misuse and throws <see cref="ArgumentOutOfRangeException"/> for the mapping's own parameter,
/// with a message naming the enum and the value. The
/// acceptance of every defined value is in each mapping's own table and its every-member row.
/// </summary>
public sealed class StateMappingTests
{
    // Below each range, past its last member, and both ends of int; for the stage flags, a bit past the last member
    // alone and next to defined bits, every bit, and the sign bit alone. The portability check reads an attribute's
    // format only under the past-stride restriction.
    [Theory]
    [InlineData("format", -1, "VertexFormat -1", "format")]
    [InlineData("format", 11, "VertexFormat 11", "format")]
    [InlineData("format", int.MinValue, "VertexFormat -2147483648", "format")]
    [InlineData("format", int.MaxValue, "VertexFormat 2147483647", "format")]
    [InlineData("size", -1, "VertexFormat -1", "format")]
    [InlineData("size", 11, "VertexFormat 11", "format")]
    [InlineData("size", int.MinValue, "VertexFormat -2147483648", "format")]
    [InlineData("portability", -1, "VertexFormat -1", "buffers")]
    [InlineData("portability", 11, "VertexFormat 11", "buffers")]
    [InlineData("inputRate", -1, "VertexStepMode -1", "mode")]
    [InlineData("inputRate", 2, "VertexStepMode 2", "mode")]
    [InlineData("inputRate", int.MinValue, "VertexStepMode -2147483648", "mode")]
    [InlineData("topology", -1, "PrimitiveTopology -1", "topology")]
    [InlineData("topology", 4, "PrimitiveTopology 4", "topology")]
    [InlineData("topology", int.MaxValue, "PrimitiveTopology 2147483647", "topology")]
    [InlineData("cull", -1, "CullMode -1", "mode")]
    [InlineData("cull", 3, "CullMode 3", "mode")]
    [InlineData("cull", int.MinValue, "CullMode -2147483648", "mode")]
    [InlineData("front", -1, "FrontFace -1", "face")]
    [InlineData("front", 2, "FrontFace 2", "face")]
    [InlineData("front", int.MaxValue, "FrontFace 2147483647", "face")]
    [InlineData("compare", -1, "CompareFunction -1", "function")]
    [InlineData("compare", 8, "CompareFunction 8", "function")]
    [InlineData("compare", int.MinValue, "CompareFunction -2147483648", "function")]
    [InlineData("depth", -1, "CompareFunction -1", "depth")]
    [InlineData("depth", 8, "CompareFunction 8", "depth")]
    [InlineData("stages", 8, "ShaderStages 8", "stages")]
    [InlineData("stages", 9, "ShaderStages 9", "stages")]
    [InlineData("stages", 15, "ShaderStages 15", "stages")]
    [InlineData("stages", 16, "ShaderStages 16", "stages")]
    [InlineData("stages", -1, "ShaderStages -1", "stages")]
    [InlineData("stages", int.MinValue, "ShaderStages -2147483648", "stages")]
    public void UndefinedValue_Throws(string mapping, int value, string named, string parameter)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => Map(mapping, value));

        Assert.Equal(parameter, error.ParamName);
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
            case "portability":
                VertexBufferLayout[] buffers = [VertexMappingTests.Layout(64, new VertexAttribute(0, (VertexFormat)value, 0))];
                _ = VertexMapping.CheckPortability(buffers, PortabilityRestrictions.None with { VertexAttributeAccessBeyondStride = false });
                break;
            case "inputRate":
                _ = VertexMapping.ToInputRate((VertexStepMode)value);
                break;
            case "topology":
                _ = RasterMapping.ToTopology((PrimitiveTopology)value);
                break;
            case "cull":
                _ = RasterMapping.ToCullMode((CullMode)value);
                break;
            case "front":
                _ = RasterMapping.ToFrontFace((FrontFace)value);
                break;
            case "compare":
                _ = DepthMapping.ToCompareOp((CompareFunction)value);
                break;
            case "depth":
                _ = DepthMapping.Describe(new DepthState(TextureFormat.Depth32Float, true, (CompareFunction)value));
                break;
            case "stages":
                _ = StageMapping.ToPipelineStages((ShaderStages)value);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mapping), mapping, "Not a mapping.");
        }
    }
}
