using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets.Loaders;

/// <summary>
/// A texture as an asset: its handle and view on the graphics device, its size and its format
/// (docs/design/assets.md section 9). A game can wrap a texture it made itself.
/// </summary>
/// <remarks>
/// <para>
/// The asset doesn't own the texture: whoever made the texture destroys it. The handles are stale once the texture is
/// destroyed, which <see cref="GraphicsDevice.Recover"/> does too, after the device was lost. A game that wrapped its own
/// texture then makes a new texture and a new asset. The size and format stay readable.
/// </para>
/// <para>
/// This type is immutable, so any thread may read it; the device takes the handles only on its owner thread. Reading it
/// allocates nothing.
/// </para>
/// </remarks>
public sealed class TextureAsset
{
    /// <summary>Wraps a texture and a view of it.</summary>
    /// <param name="texture">The texture. The caller keeps it alive while the asset is used, and destroys it.</param>
    /// <param name="view">
    /// The view to sample the texture through, usually its default view. It must be a view of <paramref name="texture"/>,
    /// which isn't checked.
    /// </param>
    /// <param name="width">The texture's width in texels, at least 1. Not compared with the texture's own.</param>
    /// <param name="height">The texture's height in texels, at least 1. Not compared with the texture's own.</param>
    /// <param name="format">The texture's format. Not compared with the texture's own.</param>
    /// <exception cref="ArgumentException"><paramref name="texture"/> or <paramref name="view"/> is the null handle.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="width"/> or <paramref name="height"/> is below 1, or <paramref name="format"/> is
    /// <see cref="TextureFormat.Undefined"/> or not a member of the enum.
    /// </exception>
    /// <remarks>Any thread. Calls no device, so it doesn't notice a stale handle.</remarks>
    public TextureAsset(TextureHandle texture, TextureViewHandle view, int width, int height, TextureFormat format)
    {
        if (texture.IsNull)
        {
            throw new ArgumentException("The texture is the null handle.", nameof(texture));
        }

        if (view.IsNull)
        {
            throw new ArgumentException("The view is the null handle.", nameof(view));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (format is <= TextureFormat.Undefined or > TextureFormat.Depth32Float)
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Not a defined TextureFormat other than Undefined.");
        }

        Texture = texture;
        View = view;
        Width = width;
        Height = height;
        Format = format;
    }

    /// <summary>The texture; never the null handle.</summary>
    public TextureHandle Texture { get; }

    /// <summary>The view to sample <see cref="Texture"/> through; never the null handle.</summary>
    public TextureViewHandle View { get; }

    /// <summary>The width in texels; at least 1.</summary>
    public int Width { get; }

    /// <summary>The height in texels; at least 1.</summary>
    public int Height { get; }

    /// <summary>The texel format; never <see cref="TextureFormat.Undefined"/>.</summary>
    public TextureFormat Format { get; }
}
