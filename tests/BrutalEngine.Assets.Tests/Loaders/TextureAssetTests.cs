using System;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>
/// A texture as an asset (docs/design/assets.md section 9). Only a device makes a handle that isn't null, so each row has
/// one over the fake backend.
/// </summary>
public sealed class TextureAssetTests : IDisposable
{
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly TrackingAllocator _allocator = new(new HeapAllocator(), "texture-asset-tests");
    private readonly GraphicsDevice _device;
    private readonly TextureHandle _texture;
    private readonly TextureViewHandle _view;

    public TextureAssetTests()
    {
        _device = GraphicsDevice.Create(
            new FakeGraphicsBackend(new FakeBackendScript()),
            new GraphicsDeviceOptions { Logger = _logger, Allocator = _allocator }).Value;
        _texture = _device.CreateTexture(new TextureDescription
        {
            Format = TextureFormat.Rgba8UnormSrgb,
            Width = 4,
            Height = 2,
            Usage = TextureUsage.Sampled,
        }).Value;
        _view = _device.GetDefaultView(_texture);
    }

    public void Dispose()
    {
        _device.Destroy(_texture);
        _device.Dispose();
        _logger.Dispose();
        _allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_KeepsItsArguments()
    {
        TextureAsset asset = new(_texture, _view, 1, 2, TextureFormat.R8Unorm);

        Assert.Equal(_texture, asset.Texture);
        Assert.Equal(_view, asset.View);
        Assert.Equal((1, 2), (asset.Width, asset.Height));
        Assert.Equal(TextureFormat.R8Unorm, asset.Format);

        // Every size from 1 and every defined format is taken, also those no cooked texture has.
        foreach (TextureFormat format in Enum.GetValues<TextureFormat>())
        {
            if (format != TextureFormat.Undefined)
            {
                asset = new(_texture, _view, 20_000, 1, format);
                Assert.Equal((20_000, 1, format), (asset.Width, asset.Height, asset.Format));
            }
        }
    }

    [Theory]
    [InlineData("texture", 0)]
    [InlineData("view", 0)]
    [InlineData("width", 0)]
    [InlineData("width", -1)]
    [InlineData("height", 0)]
    [InlineData("height", -1)]
    [InlineData("format", 0)]
    [InlineData("format", 17)]
    [InlineData("format", -1)]
    public void Constructor_InvalidArgument_Throws(string argument, int value)
    {
        Exception? thrown = Record.Exception(() => new TextureAsset(
            argument == "texture" ? default : _texture,
            argument == "view" ? default : _view,
            argument == "width" ? value : 4,
            argument == "height" ? value : 2,
            argument == "format" ? (TextureFormat)value : TextureFormat.Rgba8UnormSrgb));

        Type expected = argument is "texture" or "view" ? typeof(ArgumentException) : typeof(ArgumentOutOfRangeException);
        Assert.IsType(expected, thrown);
        Assert.Equal(argument, ((ArgumentException)thrown).ParamName);
    }
}
