using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Tests.Loaders;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// An asset database and its graphics device (docs/design/assets.md sections 3 and 9). In the packs, a <c>TXTR</c> is a
/// texture, a <c>mesh</c> is an object on the device too, and a <c>hero</c> isn't.
/// </summary>
public sealed class DatabaseDeviceTests
{
    private const string Lost = "lost with the graphics device";

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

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
            Assert.Null(without.Graphics);
        }

        using (AssetDatabase database = InlineDatabase.Create(new AssetDatabaseOptions { Logger = logger, Graphics = device }))
        {
            database.RegisterLoader(loader);
            Assert.True(database.TryGetLoader(kind, out LoaderSlot? slot));
            Assert.True(slot.Traits.RecreateOnDeviceLoss);
            Assert.Same(device, database.Graphics);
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

    [Fact]
    public void Create_ForeignThread_RegistersNothing()
    {
        using DeviceRig rig = new();
        AssetDatabaseOptions options = new() { Logger = rig.Logger, Graphics = rig.Device };
        Exception? thrown = null;
        Thread other = new(() => thrown = Record.Exception(() => { _ = AssetDatabase.Create(options); }));
        other.Start();
        Assert.True(other.Join(_timeout));

        Assert.IsType<WrongThreadException>(thrown);

        // The rig's own database.
        Assert.Equal(1, rig.Owners);
    }

    [Fact]
    public void RegisterWith_Fails_DisposesTheDatabase()
    {
        using DeviceRig rig = new();
        rig.DisposeDevice();
        AssetDatabaseOptions options = new() { Logger = rig.Logger, Graphics = rig.Device };
        Assert.Equal(typeof(GraphicsDevice).FullName, Assert.Throws<ObjectDisposedException>(() => AssetDatabase.Create(options)).ObjectName);

        // The same step on a database that the row can look at. Its thread ends with it.
        using AssetDatabase database = AssetDatabase.Create(options with { Graphics = null }).Value;
        Assert.Throws<ObjectDisposedException>(() => database.RegisterWith(rig.Device));
        Assert.Equal(typeof(AssetDatabase).FullName, Assert.Throws<ObjectDisposedException>(database.ProcessCompletions).ObjectName);
    }

    [Fact]
    public void DeviceLost_FailsLoadedTextures()
    {
        using DeviceRig rig = new();
        AssetDatabase database = rig.Database;
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "mesh"), Entry(3, "mesh", 4), Entry(4, "BLOB"));
        AssetHandle<Hero> second = database.LoadNow<Hero>(DeviceRig.Id(2)).Value;
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> third = database.LoadNow<Hero>(DeviceRig.Id(3)).Value;
        AssetHandle<BytesAsset> blob = database.LoadNow<BytesAsset>(DeviceRig.Id(4)).Value;
        BytesAsset bytes = database.Get(blob);
        database.AddReference(texture);

        rig.LoseDevice();
        Assert.Equal(AssetState.Loaded, database.GetState(texture));
        rig.Recover();

        Assert.Equal([(3, AssetReleaseReason.DeviceLost), (2, AssetReleaseReason.DeviceLost)], Released(meshes));
        AssertFailed(database, texture, Lost);
        AssertFailed(database, second, Lost);
        AssertFailed(database, third, Lost);
        Assert.False(database.TryGet(texture, out _));
        Assert.Equal((DeviceRig.Id(1), 2), (database.GetId(texture), database.GetReferenceCount(texture)));
        Assert.Same(bytes, database.Get(blob));

        // Only asset 4 still has its content, which is 1 byte. The loads had completed before, and don't count again.
        Assert.Equal(new AssetStatistics { Live = 4, Failed = 3, ResidentBytes = 1, LoadsCompleted = 4 }, database.Statistics);

        // Asset 3 still holds what it depends on.
        Assert.Equal(2, database.GetReferenceCount(blob));

        // It stays failed until it's unloaded, without another call of a loader.
        Assert.Equal(Lost, database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Error.Message);
        database.Release(texture);
        database.Release(texture);
        database.Release(second);
        database.Release(third);
        database.ProcessCompletions();
        Assert.Throws<StaleHandleException>(() => database.GetState(texture));
        Assert.Equal(1, database.GetReferenceCount(blob));
        Assert.Equal(new AssetStatistics { Live = 1, ResidentBytes = 1, LoadsCompleted = 4 }, database.Statistics);
        Assert.Equal(2, meshes.Released.Count);
        Assert.Empty(rig.AssetErrors);

        AssetHandle<TextureAsset> again = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        Assert.Equal(rig.Device.GetDefaultView(database.Get(again).Texture), database.Get(again).View);
        Assert.Equal((2, 2), (rig.Backend.Textures.Count, rig.LiveObjects));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeviceLost_ThrowingLoader(bool logThrows)
    {
        using DeviceRig rig = new(sink: logThrows ? new FullForAssets() : null);
        AssetDatabase database = rig.Database;

        // A loader can't change the database while it's called, so this throws.
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true, (_, _) => database.ProcessCompletions());
        rig.Mount(Entry(1, "TXTR"), Entry(2, "mesh"), Entry(3, "mesh"));
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> second = database.LoadNow<Hero>(DeviceRig.Id(2)).Value;
        AssetHandle<Hero> third = database.LoadNow<Hero>(DeviceRig.Id(3)).Value;
        rig.LoseDevice();

        if (logThrows)
        {
            Assert.Throws<InsufficientMemoryException>(rig.Recover);
        }
        else
        {
            rig.Recover();
            Assert.Equal(2, rig.AssetErrors.Count());
            Assert.All(rig.AssetErrors, error => Assert.Contains("AssetDatabase.ProcessCompletions was called by a loader", error, StringComparison.Ordinal));
        }

        AssertFailed(database, texture, Lost);
        AssertFailed(database, second, Lost);
        AssertFailed(database, third, Lost);
        if (logThrows)
        {
            // The device isn't recovered yet, and the second try finds nothing left to release.
            rig.Recover();
        }

        Assert.Equal([(3, AssetReleaseReason.DeviceLost), (2, AssetReleaseReason.DeviceLost)], Released(meshes));

        // The database can be changed again.
        database.ProcessCompletions();
    }

    [Fact]
    public void LoadWhileLost()
    {
        using DeviceRig rig = new();
        AssetDatabase database = rig.Database;
        database.RegisterLoader(rig.Loader);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "TXTR"));
        rig.LoseDevice();

        Assert.Equal(ErrorKind.Unavailable, database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Error.Kind);
        AssetHandle<TextureAsset> queued = database.Load<TextureAsset>(DeviceRig.Id(2)).Value;
        database.ProcessCompletions();

        AssertFailed(database, queued, $"{DeviceRig.Id(2)}: GraphicsDevice.CreateTexture: the device is lost.");
        rig.Recover();
        Assert.Equal(AssetState.Failed, database.GetState(queued));
        Assert.True(database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
    }

    // Queued only, or handed to a worker, which has read it.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void DeviceLost_LoadingTexture_GoesOn(int workers)
    {
        using DeviceRig rig = new(workers);
        rig.Database.RegisterLoader(rig.Loader);
        rig.Mount(Entry(1, "TXTR"));
        AssetHandle<TextureAsset> texture = rig.Database.Load<TextureAsset>(DeviceRig.Id(1)).Value;
        if (workers > 0)
        {
            rig.Database.ProcessCompletions();
            LoadGate.WaitUntil(() => rig.Database.Workers!.ArrivedCount == 1);
        }

        rig.LoseDevice();
        rig.Recover();

        Assert.Equal(AssetState.Loading, rig.Database.GetState(texture));
        rig.Database.ProcessCompletions();
        Assert.Equal(AssetState.Loaded, rig.Database.GetState(texture));
        Assert.Equal(2, rig.LiveObjects);
    }

    // Asset 3 depends on the texture 1, which is lost, and is on its way: queued; waiting for asset 2, which a worker has; read
    // by a worker, for a loader that runs on the owner thread; or in its loader's call on a worker.
    [Theory]
    [InlineData("queued")]
    [InlineData("waiting")]
    [InlineData("read")]
    [InlineData("called")]
    public void DeviceLost_LoadingDependant_Fails(string stage)
    {
        using DeviceRig rig = new(workers: 1);
        using LoadGate gate = new();
        AssetDatabase database = rig.Database;
        database.RegisterLoader(rig.Loader);
        TestLoader heroes = new("hero") { TraitsToGive = new() { Thread = stage == "read" ? AssetLoadThread.OwnerThread : AssetLoadThread.Worker } };
        heroes.OnLoad = (in AssetLoadContext _) =>
        {
            gate.Hold();
            return null;
        };
        database.RegisterLoader(heroes);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero"), stage == "waiting" ? Entry(3, "hero", 1, 2) : Entry(3, "hero", 1));
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> dependant = database.Load<Hero>(DeviceRig.Id(3)).Value;
        if (stage != "queued")
        {
            database.ProcessCompletions();
        }

        if (stage is "waiting" or "called")
        {
            gate.WaitUntilHeld();
        }
        else if (stage == "read")
        {
            LoadGate.WaitUntil(() => database.Workers!.ArrivedCount == 1);
        }

        rig.LoseDevice();
        rig.Recover();
        gate.Open();
        LoadGate.WaitUntil(() => database.GetState(dependant) != AssetState.Loading, database.ProcessCompletions);

        AssertFailed(database, dependant, $"dependency {DeviceRig.Id(1)} failed: {Lost}");

        // Only a loader that a worker had called already was called, and what it made is given back. Asset 2 isn't needed any more.
        int[] called = stage switch { "waiting" => [2], "called" => [3], _ => [] };
        (int, AssetReleaseReason)[] released = stage switch
        {
            "waiting" => [(2, AssetReleaseReason.Unloaded)],
            "called" => [(3, AssetReleaseReason.Replaced)],
            _ => [],
        };
        Assert.Equal(called, heroes.Calls.Select(call => Number(call.Id.ToString())));
        Assert.Equal(released, Released(heroes));

        // It holds nothing any more.
        Assert.Equal(1, database.GetReferenceCount(texture));
        Assert.Equal((2, 0), (database.Statistics.Failed, database.Statistics.Loading));

        // The texture had loaded, and asset 3 has failed. Asset 2 has loaded where asset 3 waited for it.
        Assert.Equal(stage == "waiting" ? 3 : 2, database.Statistics.LoadsCompleted);
        Assert.Empty(rig.AssetErrors);
    }

    // Asset 2 is cancelled while a worker has it, and the texture 1 that it depends on is lost before that or after it. To its
    // loader, it's an asset that nobody wants any more, not one that is out of date.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeviceLost_CancelledDependant_IsUnloaded(bool isLostFirst)
    {
        using DeviceRig rig = new(workers: 1);
        using LoadGate gate = new();
        AssetDatabase database = rig.Database;
        TestLoader heroes = new("hero")
        {
            OnLoad = (in AssetLoadContext _) =>
            {
                gate.Hold();
                return null;
            },
        };
        database.RegisterLoader(rig.Loader);
        database.RegisterLoader(heroes);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero", 1));
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> hero = database.Load<Hero>(DeviceRig.Id(2)).Value;
        database.ProcessCompletions();
        gate.WaitUntilHeld();
        database.Release(hero);
        if (isLostFirst)
        {
            rig.LoseDevice();
            rig.Recover();
        }

        database.ProcessCompletions();
        Assert.Equal(1, database.CancelledCount);
        if (!isLostFirst)
        {
            rig.LoseDevice();
            rig.Recover();
        }

        database.Release(texture);
        database.ProcessCompletions();
        AssertFailed(database, texture, Lost);
        Assert.Equal(1, database.GetReferenceCount(texture));
        gate.Open();
        LoadGate.WaitUntil(() => database.CancelledCount == 0, database.ProcessCompletions);

        Assert.Equal([(2, AssetReleaseReason.Unloaded)], Released(heroes));
        Assert.Throws<StaleHandleException>(() => database.GetState(texture));
        Assert.Empty(rig.AssetErrors);
    }

    // A worker has the load of an asset when the texture it depends on is lost, and LoadNow asks for the asset before the load has
    // come back. It waits for the load, so nothing comes back for an asset that has failed.
    [Theory]
    [InlineData(AssetLoadThread.Worker)]
    [InlineData(AssetLoadThread.OwnerThread)]
    public void DeviceLost_LoadNowOfWhatAWorkerHas_Fails(AssetLoadThread thread)
    {
        bool isCalled = thread == AssetLoadThread.Worker;
        using DeviceRig rig = new(workers: 1);
        using LoadGate gate = new();
        AssetDatabase database = rig.Database;
        TestLoader heroes = new("hero") { TraitsToGive = new() { Thread = thread } };
        heroes.OnLoad = (in AssetLoadContext _) =>
        {
            gate.Hold();
            return null;
        };
        database.RegisterLoader(rig.Loader);
        database.RegisterLoader(heroes);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero", 1));
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> hero = database.Load<Hero>(DeviceRig.Id(2)).Value;
        database.ProcessCompletions();
        if (isCalled)
        {
            gate.WaitUntilHeld();
        }
        else
        {
            LoadGate.WaitUntil(() => database.Workers!.ArrivedCount == 1);
        }

        rig.LoseDevice();
        rig.Recover();
        Thread opener = gate.OpenOnceThisThreadWaits();
        EngineError error = database.LoadNow<Hero>(DeviceRig.Id(2)).Error;
        opener.Join();
        LoadGate.WaitUntil(
            () => database.TryGetRecord(DeviceRig.Id(2), out AssetRecord? record) && record.Load is null,
            database.ProcessCompletions);

        string message = $"dependency {DeviceRig.Id(1)} failed: {Lost}";
        Assert.Equal((ErrorKind.Unavailable, message), (error.Kind, error.Message));
        AssertFailed(database, hero, message);
        Assert.Equal(isCalled ? 1 : 0, heroes.CallCount);
        Assert.Equal(isCalled ? [(2, AssetReleaseReason.Replaced)] : [], Released(heroes));
        Assert.Equal(1, database.GetReferenceCount(texture));
    }

    // Asset 3 is stored in a way its loader can't take, and depends on the texture 1 and on asset 2, which a worker has. Its own
    // content is looked at only once nothing it needs is missing, and a lost texture is.
    [Fact]
    public void DeviceLost_RefusedDependant_HasTheLostError()
    {
        using DeviceRig rig = new(workers: 1);
        using LoadGate gate = new();
        AssetDatabase database = rig.Database;
        TestLoader heroes = new("hero");
        heroes.OnLoad = (in AssetLoadContext _) =>
        {
            gate.Hold();
            return null;
        };
        database.RegisterLoader(rig.Loader);
        database.RegisterLoader(heroes);
        database.RegisterLoader(new TestLoader("clip") { TraitsToGive = new() { Content = AssetContentMode.Stream } });
        rig.Mount(
            Entry(1, "TXTR"),
            Entry(2, "hero"),
            Entry(3, "clip", 1, 2) with { Compression = PackCompression.Deflate },
            Entry(4, "hero", 3));
        Assert.True(database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
        AssetHandle<Hero> top = database.Load<Hero>(DeviceRig.Id(4)).Value;
        database.ProcessCompletions();
        gate.WaitUntilHeld();

        rig.LoseDevice();
        rig.Recover();
        gate.Open();
        LoadGate.WaitUntil(() => database.GetState(top) != AssetState.Loading, database.ProcessCompletions);

        AssertFailed(database, top, $"dependency {DeviceRig.Id(3)} failed: dependency {DeviceRig.Id(1)} failed: {Lost}");
    }

    // The worker holds asset 4, so the others wait for it.
    [Fact]
    public void DeviceLost_RaisedAsset_KeepsItsPriority()
    {
        using DeviceRig rig = new(workers: 1);
        using LoadGate gate = new();
        TestLoader heroes = new("hero")
        {
            OnLoad = (in AssetLoadContext context) =>
            {
                if (Number(context.Id.ToString()) == 4)
                {
                    gate.Hold();
                }

                return null;
            },
        };
        rig.Database.RegisterLoader(rig.Loader);
        rig.Database.RegisterLoader(heroes);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero"), Entry(3, "hero"), Entry(4, "hero"));
        Assert.True(rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
        Request(4, AssetPriority.Normal);
        gate.WaitUntilHeld();
        Request(2, AssetPriority.Normal);
        Request(3, AssetPriority.Low);
        Request(3, AssetPriority.High);

        rig.LoseDevice();
        rig.Recover();
        rig.Database.ProcessCompletions();
        gate.Open();
        LoadGate.WaitUntil(() => heroes.CallCount == 3);

        Assert.Equal([4, 3, 2], heroes.Calls.Select(call => Number(call.Id.ToString())));

        void Request(int number, AssetPriority priority)
        {
            Assert.True(rig.Database.Load<Hero>(DeviceRig.Id(number), priority).IsSuccess);
            rig.Database.ProcessCompletions();
        }
    }

    [Fact]
    public void DeviceLost_LoadedDependant_Stays()
    {
        using DeviceRig rig = new();
        AssetDatabase database = rig.Database;
        TestLoader heroes = Register(rig, "hero", isOnDevice: false);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero", 1), Entry(3, "hero", 1, 4), Entry(4, "hero"));
        AssetHandle<TextureAsset> texture = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> dependant = database.LoadNow<Hero>(DeviceRig.Id(2)).Value;
        Hero hero = database.Get(dependant);

        rig.LoseDevice();
        rig.Recover();

        AssertFailed(database, texture, Lost);
        Assert.Same(hero, database.Get(dependant));
        Assert.Equal(2, database.GetReferenceCount(texture));
        Assert.Empty(heroes.Released);

        // Neither way to load gives a new one what is lost, or loads what else it needs.
        string expected = $"dependency {DeviceRig.Id(1)} failed: {Lost}";
        Assert.Equal(expected, database.LoadNow<Hero>(DeviceRig.Id(3)).Error.Message);
        AssetHandle<Hero> queued = database.Load<Hero>(DeviceRig.Id(3)).Value;
        database.ProcessCompletions();
        AssertFailed(database, queued, expected);
        Assert.Single(heroes.Calls);

        // Unloading the dependant gives its reference back, and then everything can be loaded again.
        database.Release(dependant);
        database.Release(queued);
        database.ProcessCompletions();
        Assert.Equal([(2, AssetReleaseReason.Unloaded)], Released(heroes));
        Assert.Equal(1, database.GetReferenceCount(texture));
        database.Release(texture);
        database.ProcessCompletions();
        Assert.True(database.LoadNow<Hero>(DeviceRig.Id(3)).IsSuccess);
        Assert.Equal(2, rig.LiveObjects);
    }

    [Fact]
    public void DeviceLost_PendingUnload_Stays()
    {
        using DeviceRig rig = new();
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true);
        rig.Mount(Entry(1, "mesh"));
        AssetHandle<Hero> mesh = rig.Database.LoadNow<Hero>(DeviceRig.Id(1)).Value;
        rig.Database.Release(mesh);

        rig.LoseDevice();
        rig.Recover();

        AssertFailed(rig.Database, mesh, Lost);
        Assert.Equal(0, rig.Database.GetReferenceCount(mesh));
        rig.Database.ProcessCompletions();
        Assert.Throws<StaleHandleException>(() => rig.Database.GetState(mesh));
        Assert.Equal([(1, AssetReleaseReason.DeviceLost)], Released(meshes));
    }

    // A handler of DeviceLost recovers the device at once, so inside the call of the loader that finds the loss.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveredInsideALoad(bool isQueued)
    {
        using DeviceRig rig = new();
        AssetDatabase database = rig.Database;
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "TXTR"), Entry(3, "TXTR"), Entry(4, "mesh"));
        AssetHandle<TextureAsset> first = database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value;
        AssetHandle<Hero> mesh = database.LoadNow<Hero>(DeviceRig.Id(4)).Value;
        rig.Device.DeviceLost += (_, _) => rig.Recover();
        rig.Script.FailNext(FakeBackendOperation.CreateTexture, new EngineError(ErrorKind.Unavailable, "the device is gone", 9));
        string own = $"{DeviceRig.Id(2)}: the device is gone";

        AssetHandle<TextureAsset> third;
        if (isQueued)
        {
            AssetHandle<TextureAsset> second = database.Load<TextureAsset>(DeviceRig.Id(2)).Value;
            third = database.Load<TextureAsset>(DeviceRig.Id(3)).Value;
            database.ProcessCompletions();
            AssertFailed(database, second, own);
        }
        else
        {
            Assert.Equal(own, database.LoadNow<TextureAsset>(DeviceRig.Id(2)).Error.Message);
            third = database.LoadNow<TextureAsset>(DeviceRig.Id(3)).Value;
        }

        // What was loaded before is lost, and what was loaded after isn't.
        AssertFailed(database, first, Lost);
        AssertFailed(database, mesh, Lost);
        Assert.Equal([(4, AssetReleaseReason.DeviceLost)], Released(meshes));
        Assert.Equal(AssetState.Loaded, database.GetState(third));
        Assert.Equal(2, rig.LiveObjects);
    }

    // The loader finds the loss, and makes its object all the same, from asset 2, the texture that went with the device. The object
    // has a texture of its own on the recovered device, which has to be destroyed.
    [Fact]
    public void RecoveredInsideALoad_ObjectOfALostTexture()
    {
        using DeviceRig rig = new();
        TextureHandle own = default;
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true, (_, reason) =>
        {
            if (reason == AssetReleaseReason.Replaced)
            {
                rig.Device.Destroy(own);
            }
        });
        rig.Mount(Entry(1, "BLOB"), Entry(2, "TXTR"), Entry(3, "mesh", 1, 2));
        rig.Device.DeviceLost += (_, _) => rig.Recover();
        meshes.OnCall = () =>
        {
            meshes.OnCall = null;
            rig.LoseDevice();
            Assert.Throws<InvalidOperationException>(rig.Database.ProcessCompletions);
            own = rig.Device.CreateTexture(
                new TextureDescription { Format = TextureFormat.R8Unorm, Width = 1, Height = 1, Usage = TextureUsage.Sampled }).Value;
        };

        EngineError error = rig.Database.LoadNow<Hero>(DeviceRig.Id(3)).Error;

        Assert.Equal((ErrorKind.Unavailable, $"dependency {DeviceRig.Id(2)} failed: {Lost}"), (error.Kind, error.Message));
        Assert.Equal([(3, AssetReleaseReason.Replaced)], Released(meshes));
        Assert.Equal(0, rig.LiveObjects);
        rig.Database.ProcessCompletions();
        Assert.True(rig.Database.LoadNow<Hero>(DeviceRig.Id(3)).IsSuccess);
    }

    // The loader finds the loss, and can't make its object then. The asset has the lost texture's error all the same.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoveredInsideALoad_OwnError(bool throws)
    {
        using DeviceRig rig = new();
        TestLoader heroes = Register(rig, "hero", isOnDevice: false);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "hero", 1));
        rig.Device.DeviceLost += (_, _) => rig.Recover();
        heroes.OnLoad = (in AssetLoadContext _) =>
        {
            rig.LoseDevice();
            return throws ? throw new TimeoutException("no texture") : new EngineError(ErrorKind.InvalidData, "no texture");
        };

        EngineError error = rig.Database.LoadNow<Hero>(DeviceRig.Id(2)).Error;

        Assert.Equal((ErrorKind.Unavailable, $"dependency {DeviceRig.Id(1)} failed: {Lost}"), (error.Kind, error.Message));
        Assert.Equal(throws ? 1 : 0, rig.AssetErrors.Count());
    }

    // Three meshes, and the last loaded is released first. The release of the second finds the loss, so only one is still there
    // to be lost.
    [Theory]
    [InlineData(AssetReleaseReason.Unloaded)]
    [InlineData(AssetReleaseReason.DatabaseDisposed)]
    public void RecoveredInsideARelease(AssetReleaseReason reason)
    {
        using DeviceRig rig = new();
        AssetHandle<Hero>[] handles = [];
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true, (mesh, _) =>
        {
            if (Number(mesh.Name) != 2)
            {
                return;
            }

            rig.LoseDevice();
            if (reason == AssetReleaseReason.Unloaded)
            {
                // Its handle works until its release is over, as always.
                Assert.Same(mesh, rig.Database.Get(handles[1]));
            }
        });
        rig.Mount(Entry(1, "mesh"), Entry(2, "mesh"), Entry(3, "mesh"));
        handles = [.. Enumerable.Range(1, 3).Select(number => rig.Database.LoadNow<Hero>(DeviceRig.Id(number)).Value)];
        rig.Device.DeviceLost += (_, _) => rig.Recover();

        if (reason == AssetReleaseReason.Unloaded)
        {
            rig.Database.Release(handles[2]);
            rig.Database.Release(handles[1]);
            rig.Database.ProcessCompletions();
            AssertFailed(rig.Database, handles[0], Lost);
        }

        rig.Database.Dispose();
        Assert.Equal([(3, reason), (2, reason), (1, AssetReleaseReason.DeviceLost)], Released(meshes));
        Assert.Empty(rig.AssetErrors);
    }

    // A database that is disposed after a loss releases nothing twice, whether the device was recovered before or not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_AfterALoss(bool isRecovered)
    {
        using DeviceRig rig = new();
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true);
        rig.Mount(Entry(1, "TXTR"), Entry(2, "mesh"));
        Assert.True(rig.Database.LoadNow<TextureAsset>(DeviceRig.Id(1)).IsSuccess);
        Assert.True(rig.Database.LoadNow<Hero>(DeviceRig.Id(2)).IsSuccess);
        rig.LoseDevice();
        if (isRecovered)
        {
            rig.Recover();
        }

        rig.Database.Dispose();
        Assert.Equal(0, rig.LiveObjects);
        if (!isRecovered)
        {
            rig.Recover();
        }

        Assert.Equal([(2, isRecovered ? AssetReleaseReason.DeviceLost : AssetReleaseReason.DatabaseDisposed)], Released(meshes));
        Assert.Empty(rig.AssetErrors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_EndsTheRegistration(bool logThrows)
    {
        using DeviceRig rig = new(sink: logThrows ? new FullForAssets() : null);
        TestLoader meshes = Register(rig, "mesh", isOnDevice: true, (_, _) => throw new TimeoutException("no release today"));
        rig.Mount(Entry(1, "mesh"));
        Assert.True(rig.Database.LoadNow<Hero>(DeviceRig.Id(1)).IsSuccess);
        Assert.Equal(1, rig.Owners);

        Exception? thrown = Record.Exception(rig.Database.Dispose);

        Assert.Equal(logThrows, thrown is InsufficientMemoryException);
        Assert.Equal(0, rig.Owners);
        rig.LoseDevice();
        rig.Recover();
        Assert.Equal([(1, AssetReleaseReason.DatabaseDisposed)], Released(meshes));
    }

    // Registers the texture loader and another one, on the owner thread.
    private static TestLoader Register(DeviceRig rig, string kind, bool isOnDevice, Action<Hero, AssetReleaseReason>? onRelease = null)
    {
        TestLoader loader = new(kind)
        {
            TraitsToGive = new() { Thread = AssetLoadThread.OwnerThread, RecreateOnDeviceLoss = isOnDevice },
            OnRelease = onRelease,
        };
        rig.Database.RegisterLoader(rig.Loader);
        rig.Database.RegisterLoader(loader);
        return loader;
    }

    private static PackEntry Entry(int number, string kind, params int[] dependencies) =>
        new(DeviceRig.Id(number).ToString(), kind, kind == "TXTR" ? TexturePayloads.Create(3, 2, TextureFormat.R8Unorm) : [(byte)number])
        {
            Dependencies = [.. dependencies.Select(dependency => DeviceRig.Id(dependency).ToString())],
        };

    // The number of an asset without a path, whose name is its id.
    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private static IEnumerable<(int Number, AssetReleaseReason Reason)> Released(TestLoader loader) =>
        loader.Released.Select(release => (Number(release.Asset.Name), release.Reason));

    private static void AssertFailed<T>(AssetDatabase database, AssetHandle<T> handle, string message)
        where T : class
    {
        Assert.Equal(AssetState.Failed, database.GetState(handle));
        EngineError error = database.GetError(handle);
        Assert.Equal((ErrorKind.Unavailable, message), (error.Kind, error.Message));
    }

    /// <summary>A log sink that runs out of memory for the database's entries, and takes those of the device.</summary>
    private sealed class FullForAssets : ILogSink
    {
        public void Write(scoped in LogEntry entry)
        {
            if (entry.Category == "Assets")
            {
                throw new InsufficientMemoryException();
            }
        }

        public void Flush()
        {
        }
    }
}
