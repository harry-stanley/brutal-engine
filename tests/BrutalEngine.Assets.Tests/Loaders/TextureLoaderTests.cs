using System;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>The engine's loader for textures, on a device over the fake backend (docs/design/assets.md section 9).</summary>
public sealed class TextureLoaderTests : IDisposable
{
    private readonly DeviceRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public void Constructor_KindAndTraits()
    {
        Assert.Equal("device", Assert.Throws<ArgumentNullException>(() => new TextureLoader(null!)).ParamName);
        Assert.Equal("TXTR", _rig.Loader.Kind.ToString());
        Assert.Equal(
            new AssetLoaderTraits { Thread = AssetLoadThread.OwnerThread, Content = AssetContentMode.Bytes, RecreateOnDeviceLoss = true },
            _rig.Loader.Traits);
    }

    // The device takes sides of up to 8 texels.
    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 3, 2)]
    [InlineData(TextureFormat.R8Unorm, 3, 2)]
    [InlineData(TextureFormat.Rgba8UnormSrgb, 8, 1)]
    [InlineData(TextureFormat.R8Unorm, 1, 8)]
    public void Load_CreatesAndWrites(TextureFormat format, int width, int height)
    {
        _rig.Database.RegisterLoader(_rig.Loader);
        byte[] payload = TexturePayloads.Create(width, height, format);
        _rig.MountTexture(payload);

        TextureAsset asset = _rig.Database.Get(_rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value);

        (ulong id, TextureDescription description) = Assert.Single(_rig.Backend.Textures);
        Assert.Equal(
            new TextureDescription
            {
                Format = format,
                Width = width,
                Height = height,
                MipLevels = 1,
                Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
                DebugName = DeviceRig.HeroName,
            },
            description);
        Assert.Equal((width, height, format), (asset.Width, asset.Height, asset.Format));
        Assert.Equal(_rig.Device.GetDefaultView(asset.Texture), asset.View);
        Assert.Equal(2, _rig.LiveObjects);

        // The texels go with the next submitted frame.
        Assert.Equal(FrameStatus.Ready, _rig.Device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, _rig.Device.SubmitFrame(commands));
        TextureUpload upload = Assert.Single(_rig.Backend.Uploads);
        Assert.Equal((id, 0, 0, new TextureRegion(0, 0, width, height)), (upload.Texture, upload.MipLevel, upload.ArrayLayer, upload.Region));
        Assert.Equal(payload[16..], upload.Texels);
    }

    [Theory]
    [InlineData("cut", ErrorKind.InvalidData, "texture payload: length 39, expected 40 (2 x 3 x 4 bytes after the header)", 0)]
    [InlineData("newer", ErrorKind.Unsupported, "texture payload: Version 2, newer than this engine reads (1)", 0)]
    [InlineData("wide", ErrorKind.Unsupported, "its texture is 9 x 1 texels, expected at most 8 per side on this device", 0)]
    [InlineData("high", ErrorKind.Unsupported, "its texture is 1 x 9 texels, expected at most 8 per side on this device", 0)]
    [InlineData("creation", ErrorKind.OutOfMemory, "no memory for it", 7)]
    [InlineData("write", ErrorKind.OutOfMemory, "no memory for it", 7)]
    [InlineData("loss in the write", ErrorKind.Unavailable, "the device is gone", 9)]
    public void Load_Fails_LeavesNoTexture(string cause, ErrorKind kind, string message, int nativeCode)
    {
        _rig.Database.RegisterLoader(_rig.Loader);
        byte[] valid = TexturePayloads.Create(2, 3, TextureFormat.Rgba8UnormSrgb);
        _rig.MountTexture(cause switch
        {
            "cut" => valid[..^1],
            "newer" => TexturePayloads.Create(version: 2, format: 4, 2, 3, reserved: 0, texelBytes: 24),
            "wide" => TexturePayloads.Create(9, 1, TextureFormat.R8Unorm),
            "high" => TexturePayloads.Create(1, 9, TextureFormat.R8Unorm),
            _ => valid,
        });
        if (nativeCode != 0)
        {
            // Before the first frame, the first texels need a buffer of their own.
            _rig.Script.FailNext(
                cause == "creation" ? FakeBackendOperation.CreateTexture : FakeBackendOperation.CreateBuffer,
                new EngineError(kind, message, nativeCode));
        }

        EngineError error = _rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Error;

        Assert.Equal((kind, $"{DeviceRig.HeroName}: {message}", nativeCode), (error.Kind, error.Message, error.NativeCode));
        Assert.Equal(0, _rig.LiveObjects);
        Assert.Equal(cause.EndsWith("write", StringComparison.Ordinal) ? 1 : 0, _rig.Backend.Textures.Count);
        Assert.Equal(kind == ErrorKind.Unavailable, _rig.Device.IsLost);
    }

    [Fact]
    public void WriteThrows_LeavesNoTexture()
    {
        _rig.Database.RegisterLoader(_rig.Loader);
        _rig.MountTexture(TexturePayloads.Create(3, 2, TextureFormat.R8Unorm));
        _rig.Backend.NextBufferThrows = new TimeoutException("no buffer today");

        EngineError error = _rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Error;

        Assert.Equal(ErrorKind.Unspecified, error.Kind);
        Assert.EndsWith("no buffer today", error.Message, StringComparison.Ordinal);
        Assert.Single(_rig.Backend.Textures);
        Assert.Equal(0, _rig.LiveObjects);

        Assert.True(_rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
        Assert.Equal(2, _rig.LiveObjects);
    }

    // The device calls the handlers of DeviceLost inside the write, and one of them can recover it at once.
    [Fact]
    public void RecoveredInTheWrite_KeepsTheError()
    {
        _rig.Database.RegisterLoader(_rig.Loader);
        _rig.MountTexture(TexturePayloads.Create(3, 2, TextureFormat.R8Unorm));
        _rig.Device.DeviceLost += (_, _) => _rig.Device.Recover().ThrowIfFailed();
        _rig.Script.FailNext(FakeBackendOperation.CreateBuffer, new EngineError(ErrorKind.Unavailable, "the device is gone", 9));

        EngineError error = _rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Error;

        Assert.Equal((ErrorKind.Unavailable, $"{DeviceRig.HeroName}: the device is gone", 9), (error.Kind, error.Message, error.NativeCode));
        Assert.Equal(0, _rig.LiveObjects);
        Assert.True(_rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
    }

    [Theory]
    [InlineData(AssetReleaseReason.Unloaded)]
    [InlineData(AssetReleaseReason.DatabaseDisposed)]
    [InlineData(AssetReleaseReason.Replaced)]
    [InlineData(AssetReleaseReason.DeviceLost)]
    public void Release_ByReason(AssetReleaseReason reason)
    {
        _rig.Database.RegisterLoader(_rig.Loader);
        byte[] payload = TexturePayloads.Create(3, 2, TextureFormat.R8Unorm);
        _rig.MountTexture(payload);
        switch (reason)
        {
            case AssetReleaseReason.Unloaded:
                AssetHandle<TextureAsset> handle = _rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
                _rig.Database.Release(handle);
                Assert.Equal(2, _rig.LiveObjects);
                _rig.Database.ProcessCompletions();
                break;
            case AssetReleaseReason.DatabaseDisposed:
                Assert.True(_rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
                _rig.Database.Dispose();
                break;
            case AssetReleaseReason.Replaced:
                _rig.Loader.Release(Load(payload), reason);
                break;
            default:
                TextureAsset lost = Load(payload);
                _rig.Loader.Release(lost, reason);
                Assert.Equal(2, _rig.LiveObjects);
                _rig.Device.Destroy(lost.Texture);

                // The members of a disposed device throw, so none is called.
                _rig.DisposeDevice();
                _rig.Loader.Release(lost, reason);
                Assert.Equal((3, 2), (lost.Width, lost.Height));
                return;
        }

        Assert.Equal(0, _rig.LiveObjects);
        Assert.Empty(_rig.Log.Entries);
    }

    [Fact]
    public void Release_StaleTexture_Throws()
    {
        byte[] payload = TexturePayloads.Create(3, 2, TextureFormat.R8Unorm);
        TextureAsset released = Load(payload);
        _rig.Loader.Release(released, AssetReleaseReason.Unloaded);
        Assert.Throws<StaleHandleException>(() => _rig.Loader.Release(released, AssetReleaseReason.Unloaded));

        // A creation that finds the device lost, which is then recovered.
        TextureAsset before = Load(payload);
        _rig.Script.FailNext(FakeBackendOperation.CreateTexture, new EngineError(ErrorKind.Unavailable, "the device is gone"));
        Assert.True(_rig.Device.CreateTexture(new TextureDescription { Format = TextureFormat.R8Unorm, Width = 1, Height = 1, Usage = TextureUsage.Sampled }).IsFailure);
        Assert.True(_rig.Device.IsLost);
        Assert.True(_rig.Device.Recover().IsSuccess);
        Assert.Throws<StaleHandleException>(() => _rig.Loader.Release(before, AssetReleaseReason.Unloaded));
        Assert.Equal(0, _rig.LiveObjects);
    }

    [Fact]
    public void Release_Null_Throws()
    {
        Assert.Equal(
            "asset", Assert.Throws<ArgumentNullException>(() => _rig.Loader.Release(null!, AssetReleaseReason.DeviceLost)).ParamName);
    }

    // Loads without the database, for the reasons it doesn't give yet.
    private TextureAsset Load(byte[] payload)
    {
        AssetLoadContext context = new(
            DeviceRig.Id(1), AssetKind.Texture, DeviceRig.HeroName, payload, null, [], new NoDependencies(), TestContext.Current.CancellationToken);
        return _rig.Loader.Load(in context).Value;
    }

    private sealed class NoDependencies : AssetLoadContext.IDependencyResolver
    {
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle) =>
            throw new InvalidOperationException("The loader asked for a dependency.");
    }
}
