using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Maps the copy records' regions to Vulkan's copy regions (docs/design/graphics-vulkan.md section 7, "Uploads", its
/// "The copies" bullet): <c>VkBufferCopy2</c>, <c>VkBufferImageCopy2</c> and <c>VkImageCopy2</c>.
/// </summary>
/// <remarks>
/// <para>
/// A buffer-texture region's <c>bufferRowLength</c> is the record's <see cref="CopyBufferTextureCommand.BytesPerRow"/>
/// divided by the texture format's texel size, in texels as Vulkan counts it, and <c>bufferImageHeight</c> is 0 (rows per
/// image are the region's height). Every texture region covers one layer, at depth 0 with depth 1, and its aspect is the
/// record's: <see cref="TextureAspect.Color"/> is <c>COLOR</c>, <see cref="TextureAspect.Depth"/> <c>DEPTH</c>. Offsets
/// and sizes are passed as given: the front end's rules (a row pitch that is a multiple of 256, offsets aligned to the texel
/// size and 4, depth copied only to buffers) already satisfy Vulkan's.
/// </para>
/// <para>
/// Pure and thread-safe. Allocates nothing, except the exception it throws on misuse.
/// </para>
/// </remarks>
internal static class CopyRegionMapping
{
    /// <summary>Returns the bytes one texel of a format occupies, as Vulkan counts them for buffer rows.</summary>
    /// <param name="format">A concrete format.</param>
    /// <returns>1, 2, 4, 8 or 16.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is <see cref="TextureFormat.Undefined"/> or not a member of the enum.</exception>
    public static int TexelSize(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1,
        TextureFormat.Rg8Unorm or TextureFormat.R16Float or TextureFormat.Depth16Unorm => 2,
        TextureFormat.Rgba8Unorm or TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb
            or TextureFormat.Rg16Float or TextureFormat.R32Float or TextureFormat.R32Uint or TextureFormat.Rgba8Uint
            or TextureFormat.Depth32Float => 4,
        TextureFormat.Rgba16Float or TextureFormat.Rg32Float => 8,
        TextureFormat.Rgba32Float => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The format has no texels: it is Undefined or not a TextureFormat member."),
    };

    /// <summary>Maps a copy record's aspect to its Vulkan aspect bit.</summary>
    /// <param name="aspect">The record's aspect.</param>
    /// <returns><c>COLOR</c> or <c>DEPTH</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="aspect"/> isn't a <see cref="TextureAspect"/> member.</exception>
    public static VkImageAspectFlags Aspect(TextureAspect aspect) => aspect switch
    {
        TextureAspect.Color => VkImageAspectFlags.ColorBit,
        TextureAspect.Depth => VkImageAspectFlags.DepthBit,
        _ => throw new ArgumentOutOfRangeException(nameof(aspect), aspect, "Not a TextureAspect member."),
    };

    /// <summary>Maps a buffer-to-buffer record to its one region.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>The offsets and size, as given.</returns>
    public static VkBufferCopy2 Buffer(in CopyBufferToBufferCommand command) => new()
    {
        SrcOffset = new ByteSize64((ulong)command.SourceOffset),
        DstOffset = new ByteSize64((ulong)command.DestinationOffset),
        Size = new ByteSize64((ulong)command.Size),
    };

    /// <summary>Maps a buffer-texture record, either direction, to its one region, as the remarks give it.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="format">The texture's format.</param>
    /// <returns>The region.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="format"/> has no texels (<see cref="TexelSize"/>), or the aspect isn't a <see cref="TextureAspect"/> member.
    /// </exception>
    public static VkBufferImageCopy2 BufferImage(in CopyBufferTextureCommand command, TextureFormat format)
    {
        TextureRegion region = command.Region;
        return new VkBufferImageCopy2
        {
            BufferOffset = new ByteSize64((ulong)command.BufferOffset),
            BufferRowLength = command.BytesPerRow / TexelSize(format),
            BufferImageHeight = 0,
            ImageSubresource = Layer(command.Aspect, command.MipLevel, command.ArrayLayer),
            ImageOffset = new VkOffset3D { X = region.X, Y = region.Y },
            ImageExtent = new VkExtent3D { Width = region.Width, Height = region.Height, Depth = 1 },
        };
    }

    /// <summary>Maps a texture-to-texture record to its one region, as the remarks give it.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>The region.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An aspect isn't a <see cref="TextureAspect"/> member.</exception>
    public static VkImageCopy2 Image(in CopyTextureToTextureCommand command)
    {
        TextureRegion region = command.SourceRegion;
        return new VkImageCopy2
        {
            SrcSubresource = Layer(command.SourceAspect, command.SourceMipLevel, command.SourceArrayLayer),
            SrcOffset = new VkOffset3D { X = region.X, Y = region.Y },
            DstSubresource = Layer(command.DestinationAspect, command.DestinationMipLevel, command.DestinationArrayLayer),
            DstOffset = new VkOffset3D { X = command.DestinationX, Y = command.DestinationY },
            Extent = new VkExtent3D { Width = region.Width, Height = region.Height, Depth = 1 },
        };
    }

    // One layer of one mip level, in one aspect.
    private static VkImageSubresourceLayers Layer(TextureAspect aspect, int mipLevel, int arrayLayer) =>
        new() { AspectMask = Aspect(aspect), MipLevel = mipLevel, BaseArrayLayer = arrayLayer, LayerCount = 1 };
}
