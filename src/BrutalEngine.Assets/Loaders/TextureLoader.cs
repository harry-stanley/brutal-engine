using System;
using System.Globalization;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets.Loaders;

/// <summary>
/// The engine's loader for textures: it turns a cooked <c>TXTR</c> asset into a texture on the graphics device
/// (docs/design/assets.md section 9). A game registers it with a database that has the same device
/// (<see cref="AssetDatabaseOptions.Graphics"/>).
/// </summary>
/// <remarks>
/// The device belongs to the caller, and the loader never disposes it. <see cref="Load"/> and <see cref="Release"/> run
/// on the device's owner thread, which is the database's too. The loader keeps nothing but the device.
/// </remarks>
public sealed class TextureLoader : IAssetLoader<TextureAsset>
{
    private readonly GraphicsDevice _device;

    /// <summary>Creates a loader that makes textures on a device. Any thread.</summary>
    /// <param name="device">
    /// The device of the database that the loader is registered with: <see cref="AssetDatabase.RegisterLoader"/> refuses the
    /// loader when the database has another one. It isn't called here.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public TextureLoader(GraphicsDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
    }

    /// <summary>The device it makes textures on.</summary>
    internal GraphicsDevice Device => _device;

    /// <summary><see cref="AssetKind.Texture"/>, code <c>TXTR</c>.</summary>
    public AssetKind Kind => AssetKind.Texture;

    /// <summary>
    /// The owner thread, because it calls the device; the content as bytes; and
    /// <see cref="AssetLoaderTraits.RecreateOnDeviceLoss"/>, because a texture is gone when its device is lost.
    /// </summary>
    public AssetLoaderTraits Traits => new() { Thread = AssetLoadThread.OwnerThread, RecreateOnDeviceLoss = true };

    /// <summary>
    /// Checks the cooked texture, creates a texture of its size and format on the device, with one mip level and the
    /// asset's name as its debug name, and writes the texels into it. The device copies them at the start of the next
    /// submitted frame, so the texture can be drawn from that frame on.
    /// </summary>
    /// <param name="context">The asset and its content. Nothing of it is kept.</param>
    /// <returns>
    /// The new asset, with the texture's default view. Or an error, whose message starts with the asset's name; no texture
    /// is left on the device then:
    /// <list type="bullet">
    /// <item><see cref="ErrorKind.InvalidData"/>: the content is damaged.</item>
    /// <item>
    /// <see cref="ErrorKind.Unsupported"/>: the content is of a newer version or in another format, a side of the texture
    /// is longer than the device's <see cref="GraphicsLimits.MaxTextureDimension2D"/>, or the device can't sample the
    /// format or copy into it.
    /// </item>
    /// <item>
    /// The device's error, when it can't create the texture or take the texels: <see cref="ErrorKind.OutOfMemory"/>, or
    /// <see cref="ErrorKind.Unavailable"/> when it is lost.
    /// </item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// When this throws, no texture is left on the device either, unless the memory for destroying it ran out too: then the
    /// device destroys it when it is disposed. Allocates.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="context"/> is <c>default(AssetLoadContext)</c>.
    /// </exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    /// <exception cref="OutOfMemoryException">Memory ran out.</exception>
    public Result<TextureAsset> Load(in AssetLoadContext context)
    {
        string name = context.Name;
        Result<TextureHeader> read = TextureHeader.Read(context.Data);
        if (!read.TryGetValue(out TextureHeader header))
        {
            return Named(name, read.Error);
        }

        int limit = _device.Capabilities.Limits.MaxTextureDimension2D;
        if (header.Width > limit || header.Height > limit)
        {
            return Named(name, new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"its texture is {header.Width} x {header.Height} texels, expected at most {limit} per side on this device")));
        }

        Result<TextureHandle> created = _device.CreateTexture(new TextureDescription
        {
            Format = header.Format,
            Width = header.Width,
            Height = header.Height,
            Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
            DebugName = name,
        });
        if (!created.TryGetValue(out TextureHandle texture))
        {
            return Named(name, created.Error);
        }

        TextureAsset? asset = null;
        try
        {
            TextureWrite write = new()
            {
                Target = new TextureLocation(texture),
                Region = new TextureRegion(0, 0, header.Width, header.Height),
            };
            if (_device.WriteTexture(write, context.Data[TextureHeader.Size..]).TryGetError(out EngineError error))
            {
                return Named(name, error);
            }

            asset = new TextureAsset(texture, _device.GetDefaultView(texture), header.Width, header.Height, header.Format);
            return asset;
        }
        finally
        {
            // Also when something above throws: nobody else has the handle.
            if (asset is null)
            {
                try
                {
                    _device.Destroy(texture);
                }
                catch (StaleHandleException)
                {
                    // A handler of DeviceLost recovered the device during the write, and the texture went with the old one.
                }
            }
        }
    }

    /// <summary>
    /// Destroys the asset's texture, and its views with it. With <see cref="AssetReleaseReason.DeviceLost"/> it does
    /// nothing, because the texture is gone already.
    /// </summary>
    /// <param name="asset">An asset that <see cref="Load"/> made. Its size and format stay readable.</param>
    /// <param name="reason">Why it is released.</param>
    /// <exception cref="ArgumentNullException"><paramref name="asset"/> is <see langword="null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// The texture is destroyed already, also by a <see cref="GraphicsDevice.Recover"/> after the device was lost.
    /// </exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    /// <exception cref="OutOfMemoryException">
    /// The device has no memory left to queue the destruction. The texture stays alive until the device is disposed.
    /// </exception>
    public void Release(TextureAsset asset, AssetReleaseReason reason)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (reason != AssetReleaseReason.DeviceLost)
        {
            _device.Destroy(asset.Texture);
        }
    }

    private static EngineError Named(string name, in EngineError error) =>
        new(error.Kind, $"{name}: {error.Message}", error.NativeCode);
}
