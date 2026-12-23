using System;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Tests.Loaders;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>An asset database and its graphics device (docs/design/assets.md sections 3 and 9).</summary>
public sealed class DatabaseDeviceTests
{
    [Fact]
    public void Create_WithAndWithoutADevice()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using GraphicsDevice device = GraphicsDevice.Create(
            new FakeGraphicsBackend(new FakeBackendScript()), new GraphicsDeviceOptions { Logger = logger }).Value;
        TestLoader loader = new("hero") { TraitsToGive = new() { RecreateOnDeviceLoss = true } };
        var kind = AssetKind.FromCode("hero");

        using (AssetDatabase without = InlineDatabase.Create(new AssetDatabaseOptions { Logger = logger }))
        {
            InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => without.RegisterLoader(loader));
            Assert.Contains("this database has none (AssetDatabaseOptions.Graphics)", refused.Message, StringComparison.Ordinal);
            Assert.False(without.TryGetLoader(kind, out _));
        }

        using (AssetDatabase database = InlineDatabase.Create(new AssetDatabaseOptions { Logger = logger, Graphics = device }))
        {
            database.RegisterLoader(loader);
            Assert.True(database.TryGetLoader(kind, out LoaderSlot? slot));
            Assert.True(slot.Traits.RecreateOnDeviceLoss);
        }

        // The device is the caller's: it still works after the database is disposed.
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    [Fact]
    public void RegisterLoader_ForeignDevice_Throws()
    {
        using DeviceRig rig = new();
        using DeviceRig other = new();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => rig.Database.RegisterLoader(other.Loader));

        Assert.Contains("on another graphics device than this database has (AssetDatabaseOptions.Graphics)", refused.Message, StringComparison.Ordinal);
        Assert.False(rig.Database.TryGetLoader(AssetKind.Texture, out _));
        rig.Database.RegisterLoader(rig.Loader);
    }
}
