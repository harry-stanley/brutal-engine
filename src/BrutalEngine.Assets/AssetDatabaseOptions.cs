using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform.Vfs;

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
    /// <see cref="ErrorKind.Unsupported"/>, before anything of it is read or a buffer allocated. How long a source's content is
    /// shows only once it's imported.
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
    /// How many bytes the loads that worker threads have started may hold together. A worker doesn't start a load that would
    /// take them past this while others hold any: it waits until <see cref="AssetDatabase.ProcessCompletions"/> has taken
    /// results. So a game can queue a whole level at once, without its content filling the memory until the next frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An asset counts the bytes it takes in its pack and its uncompressed bytes, both also when it's stored uncompressed, from
    /// when a worker starts its load until the call that takes the result is done with it. That is so for a load that fails
    /// too, and for one that was cancelled meanwhile. An asset whose loader takes a stream
    /// (<see cref="AssetContentMode.Stream"/>) counts 0, because nothing is read for it.
    /// </para>
    /// <para>
    /// A source (<see cref="Importer"/>) counts its imported bytes, from when its import returns until the call that takes it. So
    /// imports that run at the same time can go past this together. While the asset then waits for what it depends on, and
    /// while its loader runs, it counts 0: a large one would otherwise keep its own dependencies from starting.
    /// </para>
    /// <para>
    /// With nothing counted any load starts, so an asset that is larger than this still loads, and nothing starts beside it.
    /// The order stays the same: while the next load doesn't fit, a smaller one behind it doesn't start either.
    /// </para>
    /// <para>
    /// <see cref="AssetDatabase.LoadNow"/> never waits for this, and what it reads itself doesn't count. With a
    /// <see cref="WorkerCount"/> of 0 this has no effect.
    /// </para>
    /// </remarks>
    /// <value>At least 1; 67,108,864 (64 MiB) by default.</value>
    public long MaxInFlightBytes { get; init; } = 64L << 20;

    /// <summary>
    /// The graphics device that the database's loaders make their resources on. A loader whose traits set
    /// <see cref="AssetLoaderTraits.RecreateOnDeviceLoss"/>, such as <see cref="Loaders.TextureLoader"/>, can be registered
    /// only with a database that has one. The device belongs to the caller, who disposes it after the database.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AssetDatabase.Create"/> has to be called on the device's owner thread. When the device is recovered after a
    /// loss, <see cref="GraphicsDevice.Recover"/> tells the database. Every loaded asset whose loader sets the trait then
    /// gives its object back to the loader, with <see cref="AssetReleaseReason.DeviceLost"/>, the last loaded first, and has
    /// failed with <see cref="ErrorKind.Unavailable"/> (<see cref="AssetState.Failed"/>). Its handle, its references and a
    /// pending unload stay as they are. This is so too when the device can't be created again then. Nothing is loaded again
    /// by itself: a game releases the asset and every loaded one that depends on it, calls
    /// <see cref="AssetDatabase.ProcessCompletions"/> and loads them again.
    /// </para>
    /// <para>
    /// A loaded asset whose loader doesn't set the trait stays loaded, also when it depends on one that is lost. Its object
    /// then still refers to what is gone, and an asset that is loaded from it later gets that object. As long as it is
    /// loaded, the lost one isn't unloaded either, and loading that one gives the same error.
    /// </para>
    /// <para>
    /// An asset that is still loading goes on, and its loader finds the recovered device. But when something it depends on
    /// was lost, it fails with that one's error, also when it has one of its own. Its loader isn't called any more; when it
    /// was called already, the object it makes is released with <see cref="AssetReleaseReason.Replaced"/>.
    /// </para>
    /// <para>
    /// Until <see cref="GraphicsDevice.Recover"/> tells the database, loaded assets stay loaded, and a texture whose load
    /// comes to the device fails with <see cref="ErrorKind.Unavailable"/>. An exception from a loader's
    /// <see cref="IAssetLoader{T}.Release"/> is logged as an error, and the other assets still fail. One from the log call
    /// reaches the caller of <see cref="GraphicsDevice.Recover"/> once they have.
    /// </para>
    /// </remarks>
    /// <value><see langword="null"/> by default: a database without a device.</value>
    public GraphicsDevice? Graphics { get; init; }

    /// <summary>
    /// The files that <see cref="Importer"/> reads, with the game's assets folder at <c>res://</c>. Nothing else reads them.
    /// </summary>
    /// <value>Needed with an <see cref="Importer"/>; <see langword="null"/> by default.</value>
    public VirtualFileSystem? Files { get; init; }

    /// <summary>
    /// Makes assets from source files. Setting it is what turns development mode on (<see cref="AssetDatabase.IsDevelopmentMode"/>):
    /// the database then knows the assets that the <c>.meta</c> sidecars at <c>res://</c> declare, besides those of the mounted
    /// packs. The database never disposes the importer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AssetDatabase.Create"/> finds the sidecars and has the importer read them; none of them is looked for or read
    /// later. A sidecar is a file whose name ends in <c>.meta</c> in lower case, beside the file it names, and names are
    /// compared letter by letter on every system. A folder behind a link is one like any other.
    /// </para>
    /// <para>
    /// What is wrong with a file stops neither <see cref="AssetDatabase.Create"/> nor the assets of the others. The log has an
    /// error for each folder that can't be listed, each sidecar that has no file or a wrong ending, each one that the importer
    /// can't read, also because it throws, and each folder, sidecar and file with a sidecar whose name can't be part of a
    /// <see cref="VfsPath"/>. The assets of these aren't known. Files without a sidecar aren't assets, and one line tells how
    /// many there are, without those that have such a name.
    /// </para>
    /// <para>
    /// An id that is declared more than once is logged too, and loading it fails with <see cref="ErrorKind.InvalidData"/>. An
    /// id that a mounted pack has as well is loaded from its source.
    /// </para>
    /// <para>
    /// Loading a source takes two steps on the worker threads: its import, and then, once everything it turned out to depend on
    /// is loaded, its loader with the imported bytes. So it takes one <see cref="AssetDatabase.ProcessCompletions"/> more than
    /// an asset in a pack. The importer gets the token of the load. An error it returns is the asset's. When it throws, or the
    /// content or the list that it returned throws when it's read, or it returns <see langword="null"/>, the asset fails with
    /// <see cref="ErrorKind.Unspecified"/>, which is also logged as an error. Every load after an unload imports again. An
    /// importer that the database calls on its owner thread can't change the database, as a loader can't.
    /// </para>
    /// </remarks>
    /// <value><see langword="null"/> by default: a database that knows only the assets of the mounted packs.</value>
    public IAssetImporter? Importer { get; init; }

    /// <summary>
    /// Throws if an option is missing or out of range; returns normally otherwise. Safe to call from any thread.
    /// </summary>
    /// <exception cref="ArgumentNullException"><see cref="Logger"/> is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="MaxAssetBytes"/>, <see cref="WorkerCount"/> or <see cref="MaxInFlightBytes"/> is out of range. The message
    /// names it.
    /// </exception>
    /// <exception cref="ArgumentException">There is an <see cref="Importer"/> and no <see cref="Files"/>.</exception>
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

        if (MaxInFlightBytes < 1)
        {
            throw new ArgumentOutOfRangeException(Parameter, MaxInFlightBytes, "AssetDatabaseOptions.MaxInFlightBytes must be at least 1.");
        }

        if (Importer is not null && Files is null)
        {
            throw new ArgumentException("AssetDatabaseOptions.Files must not be null when there is an Importer.", Parameter);
        }
    }
}
