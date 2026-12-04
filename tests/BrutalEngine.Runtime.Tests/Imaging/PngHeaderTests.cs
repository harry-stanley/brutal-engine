using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>Tests of the IHDR rules (docs/design/runtime.md section 5, "Decoding").</summary>
public sealed class PngHeaderTests
{
    /// <summary>One row per IHDR rule: the chunk's data, the expected kind and a fragment of the message naming the rule.</summary>
    internal static readonly Dictionary<string, (byte[] Data, ErrorKind Kind, string Message)> Rules = new()
    {
        ["IHDR length 12"] = (PngBuilder.IhdrData()[..12], ErrorKind.InvalidData, "IHDR chunk length must be 13"),
        ["IHDR length 14"] = ([.. PngBuilder.IhdrData(), 0], ErrorKind.InvalidData, "IHDR chunk length must be 13"),
        ["width 0"] = (PngBuilder.IhdrData(width: 0), ErrorKind.InvalidData, "width and height must not be zero"),
        ["height 0"] = (PngBuilder.IhdrData(height: 0), ErrorKind.InvalidData, "width and height must not be zero"),
        ["compression method 1"] = (PngBuilder.IhdrData(compression: 1), ErrorKind.InvalidData, "compression method must be 0"),
        ["compression method 255"] = (PngBuilder.IhdrData(compression: 255), ErrorKind.InvalidData, "compression method must be 0"),
        ["filter method 1"] = (PngBuilder.IhdrData(filter: 1), ErrorKind.InvalidData, "filter method must be 0"),
        ["filter method 255"] = (PngBuilder.IhdrData(filter: 255), ErrorKind.InvalidData, "filter method must be 0"),
        ["bit depth 16"] = (PngBuilder.IhdrData(bitDepth: 16), ErrorKind.Unsupported, "bit depth must be 8"),
        ["bit depth 1"] = (PngBuilder.IhdrData(bitDepth: 1), ErrorKind.Unsupported, "bit depth must be 8"),
        ["colour type 0 (greyscale)"] = (PngBuilder.IhdrData(colourType: 0), ErrorKind.Unsupported, "colour type must be 2 (RGB) or 6 (RGBA)"),
        ["colour type 3 (palette)"] = (PngBuilder.IhdrData(colourType: 3), ErrorKind.Unsupported, "colour type must be 2 (RGB) or 6 (RGBA)"),
        ["colour type 4 (greyscale with alpha)"] = (PngBuilder.IhdrData(colourType: 4), ErrorKind.Unsupported, "colour type must be 2 (RGB) or 6 (RGBA)"),
        ["colour type 7 (undefined)"] = (PngBuilder.IhdrData(colourType: 7), ErrorKind.Unsupported, "colour type must be 2 (RGB) or 6 (RGBA)"),
        ["interlace method 1 (Adam7)"] = (PngBuilder.IhdrData(interlace: 1), ErrorKind.Unsupported, "interlace method must be 0"),
        ["interlace method 2 (undefined)"] = (PngBuilder.IhdrData(interlace: 2), ErrorKind.Unsupported, "interlace method must be 0"),
        ["interlace method 255 (undefined)"] = (PngBuilder.IhdrData(interlace: 255), ErrorKind.Unsupported, "interlace method must be 0"),
        ["width 8,193"] = (PngBuilder.IhdrData(width: 8193, height: 1), ErrorKind.Unsupported, "width or height is over the 8,192-pixel limit"),
        ["height 8,193"] = (PngBuilder.IhdrData(width: 1, height: 8193), ErrorKind.Unsupported, "width or height is over the 8,192-pixel limit"),
        ["4,097 x 4,096 pixels"] = (PngBuilder.IhdrData(width: 4097, height: 4096), ErrorKind.Unsupported, "over the 16,777,216-pixel limit"),
        ["8,192 x 2,049 pixels"] = (PngBuilder.IhdrData(width: 8192, height: 2049), ErrorKind.Unsupported, "over the 16,777,216-pixel limit"),
        ["2^31 x 2^31 pixels"] = (PngBuilder.IhdrData(width: 0x8000_0000, height: 0x8000_0000), ErrorKind.Unsupported, "over the 16,777,216-pixel limit"),
        ["65,536 x 65,536 pixels"] = (PngBuilder.IhdrData(width: 65_536, height: 65_536), ErrorKind.Unsupported, "over the 16,777,216-pixel limit"),
        ["(2^32 - 1) x (2^32 - 1) pixels"] = (PngBuilder.IhdrData(width: uint.MaxValue, height: uint.MaxValue), ErrorKind.Unsupported, "over the 16,777,216-pixel limit"),
    };

    public static TheoryData<string> RuleNames => new(Rules.Keys);

    [Theory]
    [MemberData(nameof(RuleNames))]
    public void Parse_Rule_FailsAsStated(string rule)
    {
        (byte[] data, ErrorKind kind, string message) = Rules[rule];

        Result<PngHeader> result = PngHeader.Parse(data);

        Assert.True(result.TryGetError(out EngineError error), rule);
        Assert.Equal(kind, error.Kind);
        Assert.Contains(message, error.Message, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1u, 1u, 2, false)]
    [InlineData(8192u, 1u, 6, true)]
    [InlineData(1u, 8192u, 2, false)]
    [InlineData(8192u, 2048u, 6, true)]
    [InlineData(2048u, 8192u, 2, false)]
    [InlineData(4096u, 4096u, 6, true)]
    public void Parse_AtLimits_IsAccepted(uint width, uint height, byte colourType, bool hasAlpha)
    {
        Result<PngHeader> result = PngHeader.Parse(PngBuilder.IhdrData(width, height, colourType: colourType));

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(new PngHeader((int)width, (int)height, hasAlpha), result.Value);
        Assert.Equal(hasAlpha ? 4 : 3, result.Value.BytesPerPixel);
    }
}
