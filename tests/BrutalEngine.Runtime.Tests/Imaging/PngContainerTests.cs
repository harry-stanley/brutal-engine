using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Runtime.Imaging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>
/// Tests of the PNG container rules (docs/design/runtime.md section 5, "Decoding"): one failing row per rule, an
/// accepting row next to each boundary, truncation everywhere and allocation before the limits.
/// </summary>
public sealed class PngContainerTests
{
    private const int SixtyFourMiB = 67_108_864;

    private static readonly byte[] _sixBytes = [0x01, 0x0A, 0x00, 0x0B, 0xFF, 0x0C];

    /// <summary>One row per container and chunk rule, plus every IHDR rule wrapped in an otherwise valid container.</summary>
    private static readonly Dictionary<string, (Func<byte[]> Png, ErrorKind Kind, string Message)> _rules = new()
    {
        ["input of 64 MiB + 1 byte"] = (() => PngBuilder.Padded(SixtyFourMiB + 1), ErrorKind.Unsupported, "over the 64 MiB limit"),
        ["empty input"] = (() => [], ErrorKind.InvalidData, "8-byte PNG signature"),
        ["signature's first byte wrong"] = (() => WithByte(PngBuilder.Minimal(), 0, 0x88), ErrorKind.InvalidData, "8-byte PNG signature"),
        ["signature's last byte wrong"] = (() => WithByte(PngBuilder.Minimal(), 7, 0x0B), ErrorKind.InvalidData, "8-byte PNG signature"),
        ["11 bytes left for a chunk"] = (() => PngBuilder.WithSignature().Ihdr().Raw(new byte[11]).ToArray(), ErrorKind.InvalidData, "fewer than 12 bytes"),
        ["chunk length 2^31"] = (() => WithLengthField(0x8000_0000), ErrorKind.InvalidData, "over the 2^31 - 1 limit"),
        ["chunk length 2^32 - 1"] = (() => WithLengthField(uint.MaxValue), ErrorKind.InvalidData, "over the 2^31 - 1 limit"),
        ["chunk length 2^31 - 1 passes the length rule and runs past the end"] = (() => WithLengthField(int.MaxValue), ErrorKind.InvalidData, "runs past the end"),
        ["chunk length one past the input"] = (() => PngBuilder.WithSignature().Ihdr().Chunk("IDAT", [1, 2], length: 3).ToArray(), ErrorKind.InvalidData, "runs past the end"),
        ["IHDR CRC wrong"] = (() => PngBuilder.WithSignature().Chunk("IHDR", PngBuilder.IhdrData(), crcXor: 1).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "CRC-32 doesn't match"),
        ["only an ancillary chunk's CRC wrong"] = (() => PngBuilder.WithSignature().Ihdr().Chunk("skIp", [1, 2, 3], crcXor: 0x8000_0000).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "CRC-32 doesn't match"),
        ["IEND CRC wrong"] = (() => PngBuilder.WithSignature().Ihdr().Idat(1).Chunk("IEND", [], crcXor: 0x100).ToArray(), ErrorKind.InvalidData, "CRC-32 doesn't match"),
        ["chunk type with '@' (below 'A')"] = (() => WithAncillary("sk@p"), ErrorKind.InvalidData, "four ASCII letters"),
        ["chunk type with '[' (above 'Z')"] = (() => WithAncillary("sk[p"), ErrorKind.InvalidData, "four ASCII letters"),
        ["chunk type with '`' (below 'a')"] = (() => WithAncillary("skI`"), ErrorKind.InvalidData, "four ASCII letters"),
        ["chunk type with '{' (above 'z')"] = (() => WithAncillary("{kIp"), ErrorKind.InvalidData, "four ASCII letters"),
        ["IDAT before IHDR"] = (() => PngBuilder.WithSignature().Idat(1).Ihdr().Iend().ToArray(), ErrorKind.InvalidData, "IHDR chunk must come first and appear only once"),
        ["ancillary chunk before IHDR"] = (() => PngBuilder.WithSignature().Chunk("skIp", []).Ihdr().Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "IHDR chunk must come first and appear only once"),
        ["IHDR twice"] = (() => PngBuilder.WithSignature().Ihdr().Ihdr().Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "IHDR chunk must come first and appear only once"),
        ["no IDAT"] = (() => PngBuilder.WithSignature().Ihdr().Iend().ToArray(), ErrorKind.InvalidData, "at least one IDAT chunk"),
        ["IDAT chunks not contiguous"] = (() => PngBuilder.WithSignature().Ihdr().Idat(1).Chunk("skIp", []).Idat(2).Iend().ToArray(), ErrorKind.InvalidData, "IDAT chunks must be contiguous"),
        ["IEND with 1 byte of data"] = (() => PngBuilder.WithSignature().Ihdr().Idat(1).Chunk("IEND", [0]).ToArray(), ErrorKind.InvalidData, "IEND chunk length must be 0"),
        ["a byte after IEND"] = (() => [.. PngBuilder.Minimal(), 0], ErrorKind.InvalidData, "data after its IEND chunk"),
        ["a chunk after IEND"] = (() => PngBuilder.WithSignature().Ihdr().Idat(1).Iend().Chunk("skIp", []).ToArray(), ErrorKind.InvalidData, "data after its IEND chunk"),
        ["no IEND"] = (() => PngBuilder.WithSignature().Ihdr().Idat(1).ToArray(), ErrorKind.InvalidData, "ends before its IEND chunk"),
        ["unknown critical chunk"] = (() => PngBuilder.WithSignature().Ihdr().Chunk("QUUX", []).Idat(1).Iend().ToArray(), ErrorKind.Unsupported, "unknown critical chunk"),
        ["tRNS on colour type 6"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 6).Chunk("tRNS", _sixBytes).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "tRNS chunk isn't allowed with colour type 6"),
        ["tRNS after IDAT"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 2).Idat(1).Chunk("tRNS", _sixBytes).Iend().ToArray(), ErrorKind.InvalidData, "tRNS chunk must come before the first IDAT chunk"),
        ["tRNS twice"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 2).Chunk("tRNS", _sixBytes).Chunk("tRNS", _sixBytes).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "more than one tRNS chunk"),
        ["tRNS of 5 bytes"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 2).Chunk("tRNS", _sixBytes.AsSpan(0, 5)).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "must be 6 bytes long"),
        ["tRNS of 7 bytes"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 2).Chunk("tRNS", [.. _sixBytes, 0]).Idat(1).Iend().ToArray(), ErrorKind.InvalidData, "must be 6 bytes long"),
    };

    /// <summary>Containers that sit on the accepting side of a boundary, with the header each must yield.</summary>
    private static readonly Dictionary<string, (Func<byte[]> Png, PngHeader Header)> _accepted = new()
    {
        ["input of exactly 64 MiB"] = (() => PngBuilder.Padded(SixtyFourMiB), new(3, 2, true)),
        ["8,192 x 1"] = (() => PngBuilder.Minimal(8192, 1), new(8192, 1, true)),
        ["1 x 8,192"] = (() => PngBuilder.Minimal(1, 8192, colourType: 2), new(1, 8192, false)),
        ["8,192 x 2,048 (exactly 16,777,216 pixels)"] = (() => PngBuilder.Minimal(8192, 2048), new(8192, 2048, true)),
        ["PLTE skipped"] = (() => PngBuilder.WithSignature().Ihdr(colourType: 2).Chunk("PLTE", [1, 2, 3]).Idat(1).Iend().ToArray(), new(3, 2, false)),
        ["ancillary chunks skipped around IDAT"] = (() => PngBuilder.WithSignature().Ihdr().Chunk("gAMA", [0, 0, 0xB1, 0x8F]).Idat(1).Chunk("tEXt", [0x41]).Iend().ToArray(), new(3, 2, true)),
        ["chunk type of the letters 'z', 'A', 'Z' and 'a'"] = (() => WithAncillary("zAZa"), new(3, 2, true)),
    };

    public static TheoryData<string> RuleNames => new(_rules.Keys.Concat(PngHeaderTests.Rules.Keys.Select(key => "IHDR: " + key)));

    public static TheoryData<string> AcceptedNames => new(_accepted.Keys);

    public static TheoryData<uint, uint, string> OverLimits => new()
    {
        { 8193, 1, "width or height is over the 8,192-pixel limit" },
        { 1, 8193, "width or height is over the 8,192-pixel limit" },
        { 4097, 4096, "over the 16,777,216-pixel limit" },
        { 8192, 2049, "over the 16,777,216-pixel limit" },
        { 65_536, 65_536, "over the 16,777,216-pixel limit" },
        { 0x8000_0000, 0x8000_0000, "over the 16,777,216-pixel limit" },
        { uint.MaxValue, uint.MaxValue, "over the 16,777,216-pixel limit" },
    };

    /// <summary>Every length shorter than <see cref="Reference"/>: each byte of the header and each chunk boundary.</summary>
    public static TheoryData<int> TruncatedLengths => new(Enumerable.Range(0, Reference().Length));

    [Theory]
    [MemberData(nameof(RuleNames))]
    public void Rule_FailsAsStated(string rule)
    {
        (byte[] png, ErrorKind kind, string message) = rule.StartsWith("IHDR: ", StringComparison.Ordinal)
            ? WrappedHeaderRule(rule["IHDR: ".Length..])
            : (_rules[rule].Png(), _rules[rule].Kind, _rules[rule].Message);

        Result<PngContainer> result = PngContainer.Read(png);

        Assert.True(result.TryGetError(out EngineError error), $"{rule}: {result}");
        Assert.Equal(kind, error.Kind);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AcceptedNames))]
    public void Boundary_IsAccepted(string row)
    {
        (Func<byte[]> png, PngHeader header) = _accepted[row];

        Result<PngContainer> result = PngContainer.Read(png());

        Assert.True(result.IsSuccess, $"{row}: {result}");
        Assert.Equal(header, result.Value.Header);
    }

    [Fact]
    public void ValidContainer_YieldsHeaderAndData()
    {
        PngBuilder builder = PngBuilder.WithSignature().Ihdr(width: 5, height: 4, colourType: 2).Chunk("tRNS", _sixBytes).Chunk("skIp", [9]);
        int idatStart = builder.Length;
        builder.Idat(1, 2).Idat().Idat(3, 4, 5);
        int idatEnd = builder.Length;
        byte[] png = builder.Chunk("tEXt", [0x41]).Iend().ToArray();

        Result<PngContainer> result = PngContainer.Read(png);

        Assert.True(result.IsSuccess, result.ToString());
        // tRNS samples are 16 bits; at bit depth 8 only their low bytes count: 0x0A, 0x0B, 0x0C.
        Assert.Equal(new PngContainer(new PngHeader(5, 4, false), idatStart, idatEnd, 0x0A0B0C), result.Value);
        Assert.Equal([1, 2, 3, 4, 5], ReadIdatData(png, result.Value));
    }

    [Fact]
    public void ValidContainer_WithoutTrns_HasNoTransparentColour()
    {
        byte[] png = PngBuilder.Minimal(colourType: 2);

        Result<PngContainer> result = PngContainer.Read(png);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(new PngContainer(new PngHeader(3, 2, false), 33, 47, PngContainer.NoTransparentColour), result.Value);
        Assert.Equal(-1, PngContainer.NoTransparentColour);
        Assert.Equal([0x78, 0x9C], ReadIdatData(png, result.Value));
    }

    [Theory]
    [MemberData(nameof(OverLimits))]
    public void OverLimit_RejectedBeforeAllocating(uint width, uint height, string message)
    {
        byte[] png = PngBuilder.Minimal(width, height);
        _ = PngContainer.Read(png);
        _ = PngContainer.Read(PngBuilder.Minimal());

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<PngContainer> result = PngContainer.Read(png);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Accepting the image would need a buffer of width x height pixels; rejecting it allocates nothing at all.
        Assert.Equal(0, allocated);
        Assert.True(result.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unsupported, error.Kind);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(TruncatedLengths))]
    public void Truncated_AtEveryBoundary_InvalidData(int length)
    {
        Result<PngContainer> result = PngContainer.Read(Reference().AsSpan(0, length));

        Assert.True(result.TryGetError(out EngineError error), $"length {length}: {result}");
        Assert.Equal(ErrorKind.InvalidData, error.Kind);
    }

    [Fact]
    public void Truncated_Reference_IsValidWhole()
    {
        Assert.True(PngContainer.Read(Reference()).IsSuccess);
    }

    private static (byte[] Png, ErrorKind Kind, string Message) WrappedHeaderRule(string rule)
    {
        (byte[] data, ErrorKind kind, string message) = PngHeaderTests.Rules[rule];
        return (PngBuilder.WithSignature().Chunk("IHDR", data).Idat(1).Iend().ToArray(), kind, message);
    }

    /// <summary>A container with every kind of chunk the reader handles: IHDR, tRNS, PLTE, ancillary, IDAT x 2, IEND.</summary>
    private static byte[] Reference() => PngBuilder.WithSignature().Ihdr(colourType: 2).Chunk("tRNS", _sixBytes).Chunk("PLTE", [1, 2, 3])
        .Chunk("skIp", [7]).Idat(1, 2).Idat(3).Iend().ToArray();

    private static byte[] WithByte(byte[] png, int index, byte value)
    {
        png[index] = value;
        return png;
    }

    /// <summary>A valid container except for the next chunk's length field, written after IHDR with nothing behind it.</summary>
    private static byte[] WithLengthField(uint length)
    {
        byte[] field = [(byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length];
        return PngBuilder.WithSignature().Ihdr().Raw(field).Raw("IDAT"u8).Raw(new byte[4]).ToArray();
    }

    private static byte[] WithAncillary(string type) =>
        PngBuilder.WithSignature().Ihdr().Chunk(type, [1]).Idat(1).Iend().ToArray();

    private static byte[] ReadIdatData(byte[] png, PngContainer container)
    {
        List<byte> data = [];
        var reader = new PngChunkReader(png, container.IdatStart);
        while (reader.Position < container.IdatEnd)
        {
            Assert.True(reader.Read().IsSuccess);
            Assert.Equal(0x4944_4154u, reader.Type); // "IDAT"
            data.AddRange(reader.Data);
        }

        Assert.Equal(container.IdatEnd, reader.Position);
        return [.. data];
    }
}
