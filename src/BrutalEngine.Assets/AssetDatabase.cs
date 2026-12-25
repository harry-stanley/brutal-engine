using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets;

/// <summary>
/// The asset database, which knows the assets of the mounted packs, loads them through the loader of each kind of asset,
/// and owns the objects they load as (docs/design/assets.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// A game creates a database with <see cref="Create"/> and registers a loader for each kind of asset of its own
/// (<see cref="RegisterLoader"/>). The engine's <see cref="BytesLoader"/>, for the kind <see cref="AssetKind.Bytes"/>, is
/// registered from the start. <see cref="UnregisterLoader"/> takes a loader out again, once nothing needs it.
/// </para>
/// <para>
/// <b>Catalogue.</b> <see cref="MountPack"/> adds the assets of an <see cref="AssetPack"/>, and <see cref="Contains"/> and
/// <see cref="TryGetKind"/> look them up by id. <see cref="TryResolve"/> finds the id that a path stands for,
/// <see cref="TryGetSourcePath"/> the path of an asset, and <see cref="GetCatalogue"/> lists them all. An id is in one
/// mounted pack at most, and so is a path. The catalogue uses only what
/// opening a pack read, so the assets of a pack that is disposed stay in it until the pack is unmounted, although their
/// content can't be read any more.
/// </para>
/// <para>
/// <b>Development mode.</b> With an <see cref="AssetDatabaseOptions.Importer"/> the catalogue also has the assets of the
/// source files at <c>res://</c>, as they were when the database was created. An asset that has a source and is in a mounted
/// pack too comes from its source.
/// </para>
/// <para>
/// <b>Loading.</b> <see cref="Load{T}(AssetId, AssetPriority)"/> queues an asset and returns its handle at once. The
/// database's worker threads (<see cref="AssetDatabaseOptions.WorkerCount"/>) load it, after everything it depends on,
/// while the game goes on; <see cref="ProcessCompletions"/>, which a game calls once a frame, hands it to them and later
/// takes the result. <see cref="LoadNow"/> loads it before it returns. Through the handle, <see cref="GetState"/> tells
/// whether the asset is loading, loaded or failed, <see cref="Get"/> and <see cref="TryGet{T}(AssetHandle{T}, out T)"/>
/// give the object of a loaded one, and <see cref="GetError"/> the error of a failed one.
/// </para>
/// <para>
/// <b>References.</b> The database counts the references to each asset: <see cref="Load{T}(AssetId, AssetPriority)"/>,
/// <see cref="LoadNow"/> and <see cref="AddReference"/> add one, and <see cref="Release"/> gives one back. An asset without
/// references is unloaded by the next <see cref="ProcessCompletions"/>, and never in between; when a worker is still
/// loading it, that load is cancelled. An asset holds one reference to each asset it depends on while it waits for them and
/// while it is loaded, so these stay loaded with it. Handles are plain values: copying one, or dropping it, changes no
/// count. An <see cref="AssetGroup"/> (<see cref="CreateGroup"/>) holds the references to a set of assets, such as those of
/// a level, and gives them back together.
/// </para>
/// <para>
/// <b>Loaders.</b> While the database calls a loader's <see cref="IAssetLoader{T}.Load"/> or
/// <see cref="IAssetLoader{T}.Release"/> on its owner thread, the members that change it throw <see cref="InvalidOperationException"/>:
/// <see cref="Load{T}(AssetId, AssetPriority)"/> and its overloads for an <see cref="AssetRef{T}"/> and for a path,
/// <see cref="LoadNow"/>, <see cref="AddReference"/>, <see cref="Release"/>, <see cref="ProcessCompletions"/>,
/// <see cref="RegisterLoader"/>, <see cref="UnregisterLoader"/>, <see cref="MountPack"/>, <see cref="UnmountPack"/>,
/// <see cref="CreateGroup"/> and <see cref="Dispose"/>, and a group's <see cref="AssetGroup.Load{T}(AssetId, AssetPriority)"/>,
/// <see cref="AssetGroup.Load{T}(AssetRef{T}, AssetPriority)"/> and <see cref="AssetGroup.Dispose"/>. The others work. In a
/// <c>Release</c> that <see cref="Dispose"/> calls, no member of the database works, and its groups have ended. All this
/// also goes for what a loader has registered with its <see cref="AssetLoadContext.CancellationToken"/>.
/// </para>
/// <para>
/// An exception from a loader's <c>Load</c> or <c>Release</c> is a bug in the loader. It never reaches the game: the
/// database logs it as an error, by its type alone when its own text throws or is empty, and carries on.
/// </para>
/// <para>
/// <b>Graphics device.</b> A database that has one (<see cref="AssetDatabaseOptions.Graphics"/>) is told when it is
/// recovered after a loss, and fails the loaded assets that were on it. That option says what becomes of which asset.
/// </para>
/// <para>
/// <b>Threads.</b> The thread that calls <see cref="Create"/> owns the database. Every other member,
/// <see cref="Dispose"/> included, throws <see cref="WrongThreadException"/> naming it when called from another thread,
/// in every build; so a loader that runs on a worker can't call the database. The worker threads are background threads
/// named "BrutalEngine.Assets.Worker 0" and so on, which <see cref="Create"/> starts and <see cref="Dispose"/> ends.
/// </para>
/// <para>
/// <b>Order of checks.</b> A member checks the thread first, then whether the database is disposed, then, when it changes
/// the database, whether a loader is running, then its arguments, then what the database holds.
/// </para>
/// <para>
/// <b>Ownership.</b> The caller of <see cref="Create"/> owns the database and disposes it. The database owns the objects
/// its loaders make, and releases each through its loader. It holds the loaders registered with it and the packs mounted
/// in it, and never disposes one.
/// </para>
/// </remarks>
public sealed partial class AssetDatabase : IDisposable
{
    private readonly ThreadAffinity _owner = ThreadAffinity.CurrentThread();
    private readonly Dictionary<AssetKind, LoaderSlot> _loaders = [];
    private readonly LogCategory _log;
    private readonly long _maxAssetBytes;
    private bool _disposed;

    // While LoadNow or ProcessCompletions can be calling a loader or the importer.
    private bool _loaderRuns;

    // While that can only be the importer.
    private bool _importerRuns;

    private AssetDatabase(AssetDatabaseOptions options, SourceCatalogue sources, Action<Thread> start)
    {
        _sources = sources;
        _log = options.Logger.CreateCategory("Assets");
        _maxAssetBytes = options.MaxAssetBytes;
        _importer = options.Importer is null ? null : new SourceImporter(options.Importer, options.Files!, options.MaxAssetBytes, _log);
        _graphics = options.Graphics;
        RegisterLoader(new BytesLoader());

        // Last, so that nothing after it can fail and leave threads behind. Only the registration comes later, which ends them.
        Workers = options.WorkerCount == 0 ? null : new AssetWorkers(options.WorkerCount, options.MaxInFlightBytes, start);
    }

    /// <summary>Creates a database. The calling thread owns it.</summary>
    /// <param name="options">The settings. Read here and not kept, except for the logger and the device.</param>
    /// <returns>
    /// The new database, which the caller disposes. It fails only with an <see cref="AssetDatabaseOptions.Importer"/>: with the
    /// file system's error when <c>res://</c> can't be listed, such as <see cref="ErrorKind.NotFound"/> when nothing is mounted
    /// there; and with <see cref="ErrorKind.Unsupported"/> when it has more than 100,000 folders, itself included. Two links to
    /// a folder above them are enough for that, and the message has the path where the search stopped. Nothing is logged then.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/> or its <see cref="AssetDatabaseOptions.Logger"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="AssetDatabaseOptions.MaxAssetBytes"/>, <see cref="AssetDatabaseOptions.WorkerCount"/> or
    /// <see cref="AssetDatabaseOptions.MaxInFlightBytes"/> is out of its range.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// There is an <see cref="AssetDatabaseOptions.Importer"/>, but no <see cref="AssetDatabaseOptions.Files"/>.
    /// </exception>
    /// <exception cref="WrongThreadException">
    /// The calling thread isn't the owner thread of <see cref="AssetDatabaseOptions.Graphics"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The logger or the graphics device is disposed.</exception>
    /// <exception cref="OutOfMemoryException">A worker thread can't be started. The ones before it have ended.</exception>
    /// <remarks>
    /// When this fails or throws, no thread and no registration with the graphics device is left. With an importer it lists
    /// every folder at <c>res://</c> and calls <see cref="IAssetImporter.ReadMeta"/> for every sidecar, on this thread. An
    /// exception from the file system reaches the caller, and so does one from the log call, when a sink runs out of memory.
    /// </remarks>
    public static Result<AssetDatabase> Create(AssetDatabaseOptions options) => CreateWith(options, static thread => thread.Start());

    /// <summary>Does what <see cref="Create"/> does, and starts its threads through a delegate, so that a test can count them.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="start">Starts a thread.</param>
    /// <returns>What <see cref="Create"/> returns.</returns>
    internal static Result<AssetDatabase> CreateWith(AssetDatabaseOptions options, Action<Thread> start)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // Before there is anything to undo.
        SourceCatalogue sources = new([], []);
        if (options.Importer is IAssetImporter importer)
        {
            Result<SourceCatalogue> scanned = SourceScan.Run(options.Files!, importer, options.Logger.CreateCategory("Assets"));
            if (!scanned.IsSuccess)
            {
                return scanned.Error;
            }

            sources = scanned.Value;
        }

        AssetDatabase database = new(options, sources, start);
        if (options.Graphics is GraphicsDevice device)
        {
            database.RegisterWith(device);
        }

        return database;
    }

    /// <summary>Registers the loader of one kind of asset, the only one for that kind.</summary>
    /// <typeparam name="T">The type of the objects the loader makes.</typeparam>
    /// <param name="loader">
    /// The loader. The database holds it until it's unregistered (<see cref="UnregisterLoader"/>), and never disposes it. Its
    /// <see cref="IAssetLoader{T}.Kind"/> and <see cref="IAssetLoader{T}.Traits"/> are read once, here, and an exception from
    /// either reaches the caller.
    /// </param>
    /// <remarks>
    /// When this throws, the loader isn't registered, and the loaders that were stay. Allocates.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The database is disposed, or reading the loader's kind or traits disposed it.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="loader"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The loader's kind is <c>default(AssetKind)</c>, or its traits have an undefined <see cref="AssetLoadThread"/> or
    /// <see cref="AssetContentMode"/>. The message says which.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The kind already has a loader; the message names the kind and the types of both loaders. Or the loader's traits set
    /// <see cref="AssetLoaderTraits.RecreateOnDeviceLoss"/>, which needs a graphics device, and the database was created
    /// without <see cref="AssetDatabaseOptions.Graphics"/>. Or it is a <see cref="TextureLoader"/> for another device than
    /// that one. Or another loader called this, while the database is calling it.
    /// </exception>
    public void RegisterLoader<T>(IAssetLoader<T> loader)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.RegisterLoader");
        ArgumentNullException.ThrowIfNull(loader);

        // Read once, before any check of the table: a getter is the game's code, which can answer differently the next
        // time, throw, register a loader itself, or dispose the database, which is why that is checked again.
        AssetKind kind = loader.Kind;
        AssetLoaderTraits traits = loader.Traits;
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfInvalid(loader, kind, traits);
        if (_loaders.TryGetValue(kind, out LoaderSlot? registered))
        {
            throw new InvalidOperationException(
                $"Asset loader {loader.GetType()} can't be registered for kind {kind}: a kind has one loader, and {registered.LoaderType} is registered already.");
        }

        if (traits.RecreateOnDeviceLoss && _graphics is null)
        {
            throw new InvalidOperationException(
                $"Asset loader {loader.GetType()} can't be registered for kind {kind}: its traits set RecreateOnDeviceLoss, which needs a graphics device, and this database has none (AssetDatabaseOptions.Graphics).");
        }

        if (loader is TextureLoader textures && textures.Device != _graphics)
        {
            throw new InvalidOperationException(
                $"Asset loader {loader.GetType()} can't be registered for kind {kind}: it makes its textures on another graphics device than this database has (AssetDatabaseOptions.Graphics).");
        }

        _loaders.Add(kind, new LoaderSlot<T>(loader, traits));
    }

    /// <summary>
    /// Unregisters the loader of a kind. Another one can then be registered for it (<see cref="RegisterLoader"/>), also one
    /// that makes objects of another type. The database lets go of the loader, and doesn't dispose it. Allocates.
    /// </summary>
    /// <param name="kind">The kind. The engine's own <see cref="BytesLoader"/> can be unregistered like any other.</param>
    /// <remarks>
    /// The assets of the kind stay in the catalogue. While it has no loader, loading one of them is
    /// <see cref="ErrorKind.Unsupported"/>, and so is loading an asset that depends on one. That one may be queued already: what
    /// it depends on is only looked up in <see cref="ProcessCompletions"/>.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// No loader is registered for <paramref name="kind"/>; or an asset of the kind has a handle, whatever its state, also when
    /// only another asset depends on it, and the message names one; or a load of one was cancelled and its result wasn't taken
    /// yet; or a loader called this, while the database is calling it. Nothing changes then. An asset without references has its
    /// handle until <see cref="ProcessCompletions"/> has unloaded it, and a cancelled load ends in that call too, once the
    /// worker is done. When only such ones are left, the message says to call it.
    /// </exception>
    public void UnregisterLoader(AssetKind kind)
    {
        ThrowIfUnchangeable("AssetDatabase.UnregisterLoader");
        if (!_loaders.TryGetValue(kind, out LoaderSlot? loader))
        {
            throw new InvalidOperationException($"No asset loader is registered for kind {kind} in this asset database.");
        }

        if (FindUser(record => record.Loader == loader) is string user)
        {
            throw new InvalidOperationException($"Asset loader {loader.LoaderType} can't be unregistered from kind {kind}, because {user}");
        }

        _loaders.Remove(kind);
    }

    /// <summary>
    /// Whether a loader is registered for a kind. So whoever is given a database can register only the loaders that it lacks.
    /// Allocates nothing, apart from the comparer that the runtime makes for the first lookup of a process.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <returns>
    /// <see langword="true"/> when the kind has a loader; <see langword="false"/> for any other one, <c>default(AssetKind)</c>
    /// included.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool HasLoader(AssetKind kind)
    {
        ThrowIfUnusable("AssetDatabase.HasLoader");
        return _loaders.ContainsKey(kind);
    }

    /// <summary>
    /// Ends the database: releases every loaded object through its loader, with
    /// <see cref="AssetReleaseReason.DatabaseDisposed"/>, the last loaded first, so each before what it depends on. What no
    /// worker has started isn't loaded any more, and what one has started is cancelled. Every other member then throws
    /// <see cref="ObjectDisposedException"/>. It disposes no loader and no pack. Calling it again does nothing.
    /// </summary>
    /// <remarks>
    /// This cancels the loads that workers have started (<see cref="AssetLoadContext.CancellationToken"/>), and then waits for
    /// them and for the threads to end, so it takes as long as a loader that doesn't look at its token. The objects of these
    /// loads, and of those that were cancelled before, are released too, before the ones they depend on; an error or an
    /// exception that came of one is dropped.
    /// <para/>
    /// An exception from a loader's <see cref="IAssetLoader{T}.Release"/>, or from what a loader has registered with its token,
    /// is logged as an error, and the other loads are still cancelled and the other objects released. They are too when the
    /// log call throws, as it does when a log sink runs out of memory; the first such exception reaches the caller once every
    /// object is released. The database counts as disposed from the start of this
    /// call, so a <c>Release</c> that uses it gets the <see cref="ObjectDisposedException"/>, or nothing from a call to
    /// <see cref="Dispose"/>. Its groups (<see cref="CreateGroup"/>) have ended by then too. The content source of an object
    /// (<see cref="AssetLoadContext.Content"/>) ends right after its release, so a <c>Release</c> can still read it.
    /// <para/>
    /// An object that was released because the graphics device was lost isn't released again. The registration with the
    /// device ends last, also when this throws.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="InvalidOperationException">Called by a loader, while the database is calling it.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("AssetDatabase.Dispose");
        if (_disposed)
        {
            return;
        }

        ThrowIfLoaderRuns("AssetDatabase.Dispose");

        // Before the releases: no loader's Release can then reach an object that is released already.
        _disposed = true;
        EndGroups();
        try
        {
            ReleaseAll();
        }
        finally
        {
            // Until here, a loader's Release can be what finds the device lost.
            _registration?.Dispose();
        }
    }

    /// <summary>Finds the loader of a kind. It checks neither the thread nor whether the database is disposed.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="loader">The loader's slot, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a loader is registered for <paramref name="kind"/>.</returns>
    internal bool TryGetLoader(AssetKind kind, [NotNullWhen(true)] out LoaderSlot? loader) =>
        _loaders.TryGetValue(kind, out loader);

    private static void ThrowIfInvalid<T>(IAssetLoader<T> loader, AssetKind kind, AssetLoaderTraits traits)
        where T : class
    {
        if (kind.IsDefault)
        {
            throw new ArgumentException(
                $"Asset loader {loader.GetType()} has no kind: its Kind is default(AssetKind).", nameof(loader));
        }

        if (!Enum.IsDefined(traits.Thread))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Asset loader {loader.GetType()} for kind {kind} has traits with an undefined Thread: {(int)traits.Thread}."),
                nameof(loader));
        }

        if (!Enum.IsDefined(traits.Content))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Asset loader {loader.GetType()} for kind {kind} has traits with an undefined Content: {(int)traits.Content}."),
                nameof(loader));
        }
    }

    // The checks every member that changes the database starts with, except Dispose, in this order.
    private void ThrowIfUnchangeable(string apiName)
    {
        ThrowIfUnusable(apiName);
        ThrowIfLoaderRuns(apiName);
    }

    /// <summary>The check of every member that changes the database, those of its groups included.</summary>
    /// <param name="apiName">The member.</param>
    /// <exception cref="InvalidOperationException">The database is calling a loader, or the importer.</exception>
    internal void ThrowIfLoaderRuns(string apiName)
    {
        if (_loaderRuns)
        {
            // It could otherwise unload what is being loaded, load it again without end, or revive what is being released.
            string caller = _importerRuns ? "the importer" : "a loader";
            throw new InvalidOperationException(
                $"{apiName} was called by {caller}, but {caller} can't change the asset database that is calling it.");
        }
    }

    // The checks every member but Dispose starts with, in this order.
    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
