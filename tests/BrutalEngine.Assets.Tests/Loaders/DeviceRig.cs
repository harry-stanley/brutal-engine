using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Database;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>
/// A database with a graphics device over the fake backend and a <see cref="TextureLoader"/>, without worker threads.
/// Disposing the rig disposes the database first, then checks that no GPU object and no native memory is left.
/// </summary>
internal sealed class DeviceRig : IDisposable
{
    public const string HeroName = "textures/hero.png";

    private readonly Logger _logger;
    private readonly TrackingAllocator _allocator = new(new HeapAllocator(), "device-rig");
    private readonly List<AssetPack> _packs = [];
    private bool _deviceDisposed;

    /// <summary>Makes the device, whose textures have sides of at most 8 texels, and the database.</summary>
    public DeviceRig()
    {
        GraphicsCapabilities defaults = FakeBackendScript.DefaultCapabilities;
        Script = new FakeBackendScript { Capabilities = defaults with { Limits = defaults.Limits with { MaxTextureDimension2D = 8 } } };
        Fake = new FakeGraphicsBackend(Script);
        Backend = new UploadBackend(Fake);
        _logger = new Logger(new LoggerOptions { Sinks = [Log] });
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = _logger, Allocator = _allocator }).Value;
        Loader = new TextureLoader(Device);
        Database = InlineDatabase.Create(new AssetDatabaseOptions { Logger = _logger, Graphics = Device });
    }

    public RecordingSink Log { get; } = new();

    public FakeBackendScript Script { get; }

    public FakeGraphicsBackend Fake { get; }

    public UploadBackend Backend { get; }

    public GraphicsDevice Device { get; }

    /// <summary>A loader for <see cref="Device"/>. A row registers it.</summary>
    public TextureLoader Loader { get; }

    public AssetDatabase Database { get; }

    /// <summary>The GPU objects alive on the device: a texture counts twice, because its default view is one too.</summary>
    public int LiveObjects => Device.Statistics.LiveObjects;

    public static AssetId Id(int number) => AssetId.Parse($"00000000-0000-0000-0000-{number:000000000000}");

    /// <summary>Mounts a pack with one texture, which has the id 1 and the path <see cref="HeroName"/>.</summary>
    public void MountTexture(byte[] payload) => Mount(new PackEntry(Id(1).ToString(), "TXTR", payload) { Path = HeroName });

    public void Mount(params PackEntry[] entries)
    {
        AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "device-rig").Value;
        _packs.Add(pack);
        Database.MountPack(pack).ThrowIfFailed();
    }

    /// <summary>
    /// Disposes the database, checks that no GPU object is left, and disposes the device. Only the first call does anything.
    /// </summary>
    public void DisposeDevice()
    {
        if (_deviceDisposed)
        {
            return;
        }

        _deviceDisposed = true;
        try
        {
            Database.Dispose();
            _packs.ForEach(pack => pack.Dispose());
            Device.ThrowIfLeaks();
        }
        finally
        {
            Device.Dispose();
        }
    }

    public void Dispose()
    {
        try
        {
            DisposeDevice();
        }
        finally
        {
            _logger.Dispose();
        }

        _allocator.ThrowIfLeaks();
    }
}
