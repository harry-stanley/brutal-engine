using System;
using System.Buffers.Binary;
using System.Globalization;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Atlases.Internal;

/// <summary>A page of a cooked sprite atlas: the texture that regions lie on (docs/design/rendering2d.md, section 5).</summary>
/// <param name="Texture">The texture's id, one of the atlas's dependencies.</param>
/// <param name="Width">The width in texels, 1 to 16,384.</param>
/// <param name="Height">The height in texels, 1 to 16,384.</param>
/// <remarks>Immutable; any thread may use it.</remarks>
internal readonly record struct AtlasPage(AssetId Texture, int Width, int Height)
{
    /// <summary>The size of a page's entry in bytes.</summary>
    internal const int EntrySize = 24;

    // The offsets of the fields in the entry; the texture's id is at 0.
    private const int WidthOffset = 16;
    private const int HeightOffset = 20;

    private const int MaxDimension = 16_384;

    /// <summary>Checks and reads the pages' table. The textures themselves come later, with <see cref="CheckTexture"/>.</summary>
    /// <param name="payload">The payload that <paramref name="header"/> was read from.</param>
    /// <param name="header">A header that <see cref="AtlasHeader.Read"/> returned.</param>
    /// <param name="dependencies">
    /// The ids of the assets the atlas depends on, in ascending order (<see cref="AssetId.CompareTo"/>), as a load context
    /// gives them. The order isn't checked: in another one a listed id may not be found.
    /// </param>
    /// <returns>
    /// The pages, at least one, or the first failed check's <see cref="ErrorKind.InvalidData"/>. Its message names the
    /// page's index, its texture's id, and the value and what is allowed. The checks, page by page, in order:
    /// <list type="number">
    /// <item>The texture's id is set, and is one of <paramref name="dependencies"/>.</item>
    /// <item>No earlier page has the same texture.</item>
    /// <item>The width, then the height, is 1 to 16,384.</item>
    /// </list>
    /// </returns>
    /// <remarks>Allocates the array; a failure also allocates its message.</remarks>
    internal static Result<AtlasPage[]> ReadAll(ReadOnlySpan<byte> payload, in AtlasHeader header, ReadOnlySpan<AssetId> dependencies)
    {
        var pages = new AtlasPage[header.PageCount];
        for (int i = 0; i < pages.Length; i++)
        {
            ReadOnlySpan<byte> entry = payload.Slice(AtlasHeader.Size + (EntrySize * i), EntrySize);
            var texture = AssetId.ReadBytes(entry);
            if (texture.IsNone)
            {
                return Fail(i, texture, $"Texture is none, expected an asset's id");
            }

            if (MemoryExtensions.BinarySearch<AssetId, AssetId>(dependencies, texture) < 0)
            {
                return Fail(i, texture, $"Texture isn't one of the atlas's {dependencies.Length} dependencies");
            }

            // At most 64 pages, so there is nothing to gain from a set.
            for (int earlier = 0; earlier < i; earlier++)
            {
                if (pages[earlier].Texture == texture)
                {
                    return Fail(i, texture, $"Texture is page {earlier}'s, expected another one");
                }
            }

            uint width = BinaryPrimitives.ReadUInt32LittleEndian(entry[WidthOffset..]);
            if (width is 0 or > MaxDimension)
            {
                return Fail(i, texture, $"Width {width}, expected 1 to {MaxDimension}");
            }

            uint height = BinaryPrimitives.ReadUInt32LittleEndian(entry[HeightOffset..]);
            if (height is 0 or > MaxDimension)
            {
                return Fail(i, texture, $"Height {height}, expected 1 to {MaxDimension}");
            }

            pages[i] = new AtlasPage(texture, (int)width, (int)height);
        }

        return pages;
    }

    /// <summary>Checks that a loaded texture can be this page.</summary>
    /// <param name="index">The page's index, for the message.</param>
    /// <param name="texture">The loaded texture whose id is <see cref="Texture"/>, which isn't checked.</param>
    /// <returns>
    /// Success, or <see cref="ErrorKind.InvalidData"/> when the texture's format isn't
    /// <see cref="TextureFormat.Rgba8UnormSrgb"/> or, checked after it, its size isn't exactly the page's. The message
    /// names the page's index, its texture's id, and what the texture has and what is expected.
    /// </returns>
    /// <remarks>Success allocates nothing. Calls no device.</remarks>
    internal Result CheckTexture(int index, TextureAsset texture)
    {
        if (texture.Format != TextureFormat.Rgba8UnormSrgb)
        {
            return Fail(index, Texture, $"the texture's format is {texture.Format}, expected {TextureFormat.Rgba8UnormSrgb}");
        }

        if (texture.Width != Width || texture.Height != Height)
        {
            return Fail(index, Texture, $"the texture has {texture.Width} x {texture.Height} texels, expected {Width} x {Height}");
        }

        return Result.Success;
    }

    private static EngineError Fail(int index, AssetId texture, FormattableString detail) =>
        new(
            ErrorKind.InvalidData,
            string.Concat(
                string.Create(CultureInfo.InvariantCulture, $"atlas payload: page {index} ({texture}): "),
                detail.ToString(CultureInfo.InvariantCulture)));
}
