using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The copy regions (docs/design/graphics-vulkan.md section 7, "Uploads", its "The copies" bullet): the row length in
/// texels for every format, the aspect bits, one layer per texture region, every field passed through, and the misuse
/// throws.
/// </summary>
public sealed class CopyRegionMappingTests
{
    /// <summary>
    /// Every concrete format's row length for a 768-byte row pitch (a multiple of 256 every texel size divides), written
    /// from the Vulkan specification's texel sizes: 768 over 1, 2, 4, 8 or 16.
    /// </summary>
    public static TheoryData<TextureFormat, int> RowLengths => new()
    {
        { TextureFormat.R8Unorm, 768 },
        { TextureFormat.Rg8Unorm, 384 },
        { TextureFormat.Rgba8Unorm, 192 },
        { TextureFormat.Rgba8UnormSrgb, 192 },
        { TextureFormat.Bgra8Unorm, 192 },
        { TextureFormat.Bgra8UnormSrgb, 192 },
        { TextureFormat.R16Float, 384 },
        { TextureFormat.Rg16Float, 192 },
        { TextureFormat.Rgba16Float, 96 },
        { TextureFormat.R32Float, 192 },
        { TextureFormat.Rg32Float, 96 },
        { TextureFormat.Rgba32Float, 48 },
        { TextureFormat.R32Uint, 192 },
        { TextureFormat.Rgba8Uint, 192 },
        { TextureFormat.Depth16Unorm, 384 },
        { TextureFormat.Depth32Float, 192 },
    };

    // AC2: bufferRowLength is BytesPerRow over the texel size, and bufferImageHeight 0, for every format.
    [Theory]
    [MemberData(nameof(RowLengths))]
    public void RowLength_EveryFormat(TextureFormat format, int rowLength)
    {
        CopyBufferTextureCommand command = new() { BytesPerRow = 768, Region = new TextureRegion(0, 0, 1, 1) };

        VkBufferImageCopy2 region = CopyRegionMapping.BufferImage(command, format);

        Assert.Equal((rowLength, 0), (region.BufferRowLength, region.BufferImageHeight));
        Assert.Equal(768 / rowLength, CopyRegionMapping.TexelSize(format));
    }

    [Fact]
    public void RowLengths_CoverEveryFormat() => Assert.Equal(Enum.GetValues<TextureFormat>().Length - 1, RowLengths.Count);

    // AC2: a depth copy to a buffer names the depth aspect (0x2), a color copy the color aspect (0x1), the Vulkan
    // specification's values; every other region field is the record's, on one layer at depth 0 with depth 1.
    [Fact]
    public void Depth_UsesDepthAspect()
    {
        CopyBufferTextureCommand command = new() { BufferOffset = 512, BytesPerRow = 256, MipLevel = 2, ArrayLayer = 3, Aspect = TextureAspect.Depth, Region = new TextureRegion(4, 5, 6, 7) };

        VkBufferImageCopy2 region = CopyRegionMapping.BufferImage(command, TextureFormat.Depth16Unorm);

        Assert.Equal((VkImageAspectFlags)0x2, region.ImageSubresource.AspectMask);
        Assert.Equal("buffer=512 row=128 height=0 DepthBit mip=2 layer=3 layers=1 at=(4,5,0) extent=(6,7,1) next=True", RecordingCommands.Describe(region));
    }

    [Fact]
    public void Color_UsesColorAspect() =>
        Assert.Equal((VkImageAspectFlags)0x1, CopyRegionMapping.BufferImage(new CopyBufferTextureCommand { BytesPerRow = 256 }, TextureFormat.Rgba8Unorm).ImageSubresource.AspectMask);

    [Fact]
    public void Buffer_PassesOffsetsAndSize()
    {
        CopyBufferToBufferCommand command = new() { SourceOffset = 12, DestinationOffset = 1L << 33, Size = 20 };

        Assert.Equal("src=12 dst=8589934592 size=20 next=True", RecordingCommands.Describe(CopyRegionMapping.Buffer(command)));
    }

    // Each side keeps its own mip, layer and aspect; the extent is the source region's, landing at the destination's x, y.
    [Fact]
    public void Image_KeepsEachSidesSubresource()
    {
        CopyTextureToTextureCommand command = new() { SourceMipLevel = 1, SourceArrayLayer = 2, SourceRegion = new TextureRegion(3, 4, 5, 6), DestinationMipLevel = 7, DestinationArrayLayer = 8, DestinationAspect = TextureAspect.Depth, DestinationX = 9, DestinationY = 10 };

        Assert.Equal("ColorBit mip=1 layer=2 layers=1 at=(3,4,0) -> DepthBit mip=7 layer=8 layers=1 at=(9,10,0) extent=(5,6,1) next=True", RecordingCommands.Describe(CopyRegionMapping.Image(command)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public void Aspect_Undefined_Throws(int aspect)
    {
        CopyBufferTextureCommand rows = new() { BytesPerRow = 256, Aspect = (TextureAspect)aspect };
        CopyTextureToTextureCommand source = new() { SourceAspect = (TextureAspect)aspect };
        CopyTextureToTextureCommand destination = new() { DestinationAspect = (TextureAspect)aspect };

        Assert.Equal("aspect", Assert.Throws<ArgumentOutOfRangeException>(() => CopyRegionMapping.BufferImage(rows, TextureFormat.Rgba8Unorm)).ParamName);
        Assert.Equal("aspect", Assert.Throws<ArgumentOutOfRangeException>(() => CopyRegionMapping.Image(source)).ParamName);
        Assert.Equal("aspect", Assert.Throws<ArgumentOutOfRangeException>(() => CopyRegionMapping.Image(destination)).ParamName);
    }

    [Theory]
    [InlineData(TextureFormat.Undefined)]
    [InlineData((TextureFormat)17)]
    [InlineData((TextureFormat)(-1))]
    public void TexelSize_NoTexels_Throws(TextureFormat format)
    {
        Assert.Equal("format", Assert.Throws<ArgumentOutOfRangeException>(() => CopyRegionMapping.TexelSize(format)).ParamName);
        Assert.Equal("format", Assert.Throws<ArgumentOutOfRangeException>(() => CopyRegionMapping.BufferImage(new CopyBufferTextureCommand { BytesPerRow = 256 }, format)).ParamName);
    }
}
