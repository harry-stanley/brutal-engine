using System;
using System.Linq;
using System.Runtime.ExceptionServices;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets;

/// <content>
/// The registration with the graphics device, and what becomes of the assets when the device is lost
/// (docs/design/assets.md section 9).
/// </content>
public sealed partial class AssetDatabase
{
    // The device of the options, and the registration with it. Both are null for a database without a device.
    private readonly GraphicsDevice? _graphics;
    private GpuOwnerRegistration? _registration;

    // The failure of every asset whose object is lost with the device. It exists beforehand, so it takes no memory then.
    private readonly AssetFailure _lost = new(new EngineError(ErrorKind.Unavailable, "lost with the graphics device"));

    /// <summary>
    /// The graphics device that the database was created with (<see cref="AssetDatabaseOptions.Graphics"/>), or
    /// <see langword="null"/>. So whoever is given a database can register a <see cref="TextureLoader"/> for the right device. It
    /// stays the same object when the device is lost and recovered. The database doesn't own it. Allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public GraphicsDevice? Graphics
    {
        get
        {
            ThrowIfUnusable("AssetDatabase.Graphics");
            return _graphics;
        }
    }

    /// <summary>
    /// Registers the database with a device, as the last step of <see cref="Create"/>. When this throws, the database is
    /// disposed, so its threads have ended.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <exception cref="WrongThreadException">The calling thread isn't the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The device is disposed.</exception>
    internal void RegisterWith(GraphicsDevice device)
    {
        try
        {
            _registration = device.RegisterOwner(new DeviceOwner(this));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Releases every loaded object that is gone with the device, the last loaded first, and fails its asset. The device can
    // call this at any time, also while a loader of this database runs, because the loader's own call can find the loss, and
    // a handler of DeviceLost can recover the device inside it. So this changes no list and no reference: only the records of
    // assets that are loaded, and not one whose object is just being released.
    private void OnDeviceLost()
    {
        bool loaderRan = _loaderRuns;
        _loaderRuns = true;
        ExceptionDispatchInfo? first = null;
        try
        {
            foreach (AssetRecord record in _assets.Values
                .Where(record => record.State == AssetState.Loaded && !record.IsReleased && record.Loader.Traits.RecreateOnDeviceLoss)
                .OrderByDescending(record => record.LoadNumber))
            {
                try
                {
                    ReleaseLost(record, AssetReleaseReason.DeviceLost);
                }
#pragma warning disable CA1031 // The other objects are gone too, and their assets have to fail: the first exception, which is one of the log's, is thrown once they have.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    first ??= ExceptionDispatchInfo.Capture(exception);
                }

                // A lookup finds that it has failed, and doesn't take it for an asset that is on its way.
                record.Place = 0;
                record.Failure = _lost;
                CountFailed(record);
            }
        }
        finally
        {
            _loaderRuns = loaderRan;
        }

        first?.Throw();
    }

    // Fails an asset whose load is done with, because something it depends on was lost meanwhile. The object, if there is one,
    // was made from what is lost, so it isn't handed out. It isn't lost itself: a loader that calls the device has made it on
    // the recovered one, and has to destroy it there. Its asset has failed also when the log call throws.
    private void FailLost(AssetRecord record, AssetLoad load)
    {
        AssetFailure failure = FailureOfDependant(record);
        Keep(record, load);
        try
        {
            ReleaseLost(record, AssetReleaseReason.Replaced);
        }
        finally
        {
            Fail(record, failure);
        }
    }

    // Gives an object back that can't be used any more. The record has none afterwards, also when the log call throws.
    private void ReleaseLost(AssetRecord record, AssetReleaseReason reason)
    {
        try
        {
            ReleaseObject(record, reason);
        }
        finally
        {
            record.Asset = null;
            record.Content = null;
        }
    }

    // Whether something that a loading asset depends on was lost after it had loaded. What fails to load itself fails
    // everything that waits for it too, so what can run or has run never holds a failed asset for another reason.
    private static bool HasLostDependency(AssetRecord record) =>
        Array.Exists(record.Dependencies, static dependency => dependency.State == AssetState.Failed);

    // The device's side of the database.
    private sealed class DeviceOwner(AssetDatabase database) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => database.OnDeviceLost();

        // Nothing is loaded again by itself: a game releases what was lost, and loads it again.
        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }
}
