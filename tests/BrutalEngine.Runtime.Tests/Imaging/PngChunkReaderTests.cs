using System;
using BrutalEngine.Runtime.Imaging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Imaging;

/// <summary>Tests of the chunk reader's own surface; its framing rules are rows of <see cref="PngContainerTests"/>.</summary>
public sealed class PngChunkReaderTests
{
    [Fact]
    public void Read_Chunks_ReportsEachInTurn()
    {
        byte[] png = PngBuilder.WithSignature().Chunk("skIp", [7, 8, 9]).Iend().ToArray();
        var reader = new PngChunkReader(png, 8);

        Assert.True(reader.Read().IsSuccess);
        Assert.Equal((8, 0x736B_4970u, 3, 23), (reader.ChunkStart, reader.Type, reader.Length, reader.Position)); // "skIp"
        Assert.Equal([7, 8, 9], reader.Data.ToArray());
        Assert.False(reader.IsAtEnd);

        Assert.True(reader.Read().IsSuccess);
        Assert.Equal((23, 0x4945_4E44u, 0, 35), (reader.ChunkStart, reader.Type, reader.Length, reader.Position)); // "IEND"
        Assert.True(reader.IsAtEnd);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(36)]
    public void Constructor_PositionOutsideInput_Throws(int position)
    {
        byte[] png = PngBuilder.WithSignature().Chunk("skIp", [7, 8, 9]).Iend().ToArray();

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => new PngChunkReader(png, position));

        Assert.Equal("position", exception.ParamName);
    }

    [Fact]
    public void Constructor_PositionAtEnd_IsAtEnd()
    {
        byte[] png = PngBuilder.WithSignature().Iend().ToArray();

        Assert.True(new PngChunkReader(png, png.Length).IsAtEnd);
    }
}
