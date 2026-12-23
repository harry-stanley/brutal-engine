using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// Makes textures of any size for tilesets. Only a device gives out handles that aren't null, so they come from one over
/// the fake backend. That device is gone again, so the handles are stale: enough for a test that reads the size and the
/// format of a texture, not for one that draws.
/// </summary>
internal static class TestTextures
{
    private static readonly (TextureHandle Texture, TextureViewHandle View) _handles = MakeHandles();

    internal static TextureAsset Create(int width, int height, TextureFormat format = TextureFormat.Rgba8UnormSrgb) =>
        new(_handles.Texture, _handles.View, width, height, format);

    private static (TextureHandle Texture, TextureViewHandle View) MakeHandles()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), "test-textures");
        (TextureHandle Texture, TextureViewHandle View) handles;
        using (Logger logger = new(new LoggerOptions { Sinks = [] }))
        using (GraphicsDevice device = GraphicsDevice.Create(
            new FakeGraphicsBackend(new FakeBackendScript()),
            new GraphicsDeviceOptions { Logger = logger, Allocator = allocator }).Value)
        {
            TextureHandle texture = device.CreateTexture(new TextureDescription
            {
                Format = TextureFormat.Rgba8UnormSrgb,
                Width = 1,
                Height = 1,
                Usage = TextureUsage.Sampled,
            }).Value;
            handles = (texture, device.GetDefaultView(texture));
            device.Destroy(texture);
        }

        allocator.ThrowIfLeaks();
        return handles;
    }
}
