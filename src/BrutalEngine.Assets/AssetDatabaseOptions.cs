using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets;

/// <summary>The settings of an <see cref="AssetDatabase"/>.</summary>
/// <remarks>
/// An immutable record, safe to use from any thread. Setting a property checks nothing:
/// <see cref="AssetDatabase.Create"/> checks the options it is given.
/// </remarks>
public sealed record AssetDatabaseOptions
{
    /// <summary>
    /// The logger for the database's messages, in the category <c>Assets</c>: an error for each exception a loader throws.
    /// The database never disposes the logger. A message is lost when the logger is disposed before the database.
    /// </summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required Logger Logger { get; init; }

    /// <summary>
    /// The most bytes an asset's uncompressed content may have. Loading an asset with more fails with
    /// <see cref="ErrorKind.Unsupported"/>, before anything of it is read or a buffer allocated.
    /// </summary>
    /// <value>From 1 to <see cref="Array.MaxLength"/>; 1,610,612,736 (1.5 GiB) by default.</value>
    public long MaxAssetBytes { get; init; } = 3L << 29;

    /// <summary>
    /// How many threads of its own the database reads and loads assets on. Several can load at once, so a loader that runs on
    /// them is called by several threads at once (<see cref="AssetLoadThread.Worker"/>). With 0 there are none:
    /// <see cref="AssetDatabase.ProcessCompletions"/> then loads what is queued itself, in a fixed order, which suits tests
    /// and tools.
    /// </summary>
    /// <value>From 0 to 8; 1 by default.</value>
    public int WorkerCount { get; init; } = 1;

    /// <summary>
    /// The graphics device that the database's loaders make their resources on. A loader whose traits set
    /// <see cref="AssetLoaderTraits.RecreateOnDeviceLoss"/>, such as <see cref="Loaders.TextureLoader"/>, can be registered
    /// only with a database that has one. The device belongs to the caller, who disposes it after the database.
    /// </summary>
    /// <remarks>
    /// The database isn't told when the device is lost. An asset that was loaded before stays loaded, with handles that are
    /// stale once the device is recovered.
    /// </remarks>
    /// <value><see langword="null"/> by default: a database without a device.</value>
    public GraphicsDevice? Graphics { get; init; }

    /// <summary>
    /// Throws if an option is missing or out of range; returns normally otherwise. Safe to call from any thread.
    /// </summary>
    /// <exception cref="ArgumentNullException"><see cref="Logger"/> is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaxAssetBytes"/> or <see cref="WorkerCount"/> is out of range. The message names it.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Logger is null)
        {
            throw new ArgumentNullException(Parameter, "AssetDatabaseOptions.Logger must not be null.");
        }

        if (MaxAssetBytes < 1 || MaxAssetBytes > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, MaxAssetBytes, "AssetDatabaseOptions.MaxAssetBytes must be from 1 to Array.MaxLength (2,147,483,591).");
        }

        if (WorkerCount is < 0 or > 8)
        {
            throw new ArgumentOutOfRangeException(Parameter, WorkerCount, "AssetDatabaseOptions.WorkerCount must be from 0 to 8.");
        }
    }
}
