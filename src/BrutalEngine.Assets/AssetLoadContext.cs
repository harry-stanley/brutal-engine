using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <summary>
/// What an asset loader is given for one load: which asset it is, its content, and the assets it depends on
/// (docs/design/assets.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// Only the asset database creates contexts, one for each call of a loader. Code outside this library can only make
/// <c>default(AssetLoadContext)</c>, every member of which throws <see cref="InvalidOperationException"/>.
/// </para>
/// <para>
/// Valid only during the load call it's passed to, on the thread that call runs on; being a <see langword="ref"/>
/// struct keeps it out of fields. A loader copies what it needs later out of <see cref="Data"/> and
/// <see cref="Dependencies"/>, whose memory the database owns. <see cref="Content"/> is the exception: a loader may keep
/// it for as long as the asset is loaded.
/// </para>
/// <para>No member allocates, except the exceptions they throw.</para>
/// </remarks>
public readonly ref struct AssetLoadContext
{
    // Null only in default(AssetLoadContext), which is how every member tells a default context from a created one.
    private readonly IDependencyResolver? _resolver;

    private readonly AssetId _id;
    private readonly AssetKind _kind;
    private readonly string _name;
    private readonly ReadOnlySpan<byte> _data;
    private readonly AssetContentSource? _content;
    private readonly ReadOnlySpan<AssetId> _dependencies;
    private readonly CancellationToken _cancellationToken;

    /// <summary>Creates the context of one load. Every value is recorded as given.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="kind">The asset's kind.</param>
    /// <param name="name">The asset's source path, or its id's text when it has none.</param>
    /// <param name="data">The uncompressed cooked content; empty in <see cref="AssetContentMode.Stream"/> mode.</param>
    /// <param name="content">
    /// The source of the content in <see cref="AssetContentMode.Stream"/> mode; <see langword="null"/> in
    /// <see cref="AssetContentMode.Bytes"/> mode.
    /// </param>
    /// <param name="dependencies">
    /// The ids the asset depends on, strictly ascending by <see cref="AssetId.CompareTo"/> (not checked: the lookups
    /// miss ids in a list that isn't).
    /// </param>
    /// <param name="resolver">Gives the object and the handle of each id in <paramref name="dependencies"/>.</param>
    /// <param name="cancellationToken">Cancelled when the load's result is no longer wanted.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> or <paramref name="resolver"/> is <see langword="null"/>.
    /// </exception>
    internal AssetLoadContext(
        AssetId id,
        AssetKind kind,
        string name,
        ReadOnlySpan<byte> data,
        AssetContentSource? content,
        ReadOnlySpan<AssetId> dependencies,
        IDependencyResolver resolver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(resolver);
        _id = id;
        _kind = kind;
        _name = name;
        _data = data;
        _content = content;
        _dependencies = dependencies;
        _resolver = resolver;
        _cancellationToken = cancellationToken;
    }

    /// <summary>The id of the asset being loaded.</summary>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public AssetId Id => _resolver is null ? throw NotCreated() : _id;

    /// <summary>The kind of the asset being loaded: the kind the loader is registered for.</summary>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public AssetKind Kind => _resolver is null ? throw NotCreated() : _kind;

    /// <summary>
    /// The asset's name for messages and debug names: its source path, or its id's text when it has no path.
    /// </summary>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public string Name => _resolver is null ? throw NotCreated() : _name;

    /// <summary>The asset's cooked content, uncompressed, for a loader in <see cref="AssetContentMode.Bytes"/> mode.</summary>
    /// <value>
    /// The bytes, valid only during the load call. Empty for an asset with no content, and always empty in
    /// <see cref="AssetContentMode.Stream"/> mode, which has <see cref="Content"/> instead.
    /// </value>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public ReadOnlySpan<byte> Data => _resolver is null ? throw NotCreated() : _data;

    /// <summary>
    /// The source of the asset's cooked content, for a loader in <see cref="AssetContentMode.Stream"/> mode. The loader
    /// may keep it after the load call and open streams from it, on any thread, while the asset is loaded.
    /// </summary>
    /// <value>
    /// The source, which the database owns; <see langword="null"/> in <see cref="AssetContentMode.Bytes"/> mode, which has
    /// <see cref="Data"/> instead.
    /// </value>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public AssetContentSource? Content => _resolver is null ? throw NotCreated() : _content;

    /// <summary>
    /// The ids of the assets this one depends on, in ascending order (<see cref="AssetId.CompareTo"/>). Each of them is
    /// loaded, and its object stays readable until the load call returns.
    /// </summary>
    /// <value>The ids, valid only during the load call; empty when the asset depends on nothing.</value>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    public ReadOnlySpan<AssetId> Dependencies => _resolver is null ? throw NotCreated() : _dependencies;

    /// <summary>
    /// Cancelled when the load's result is no longer wanted: the asset had no references left at a call of
    /// <see cref="AssetDatabase.ProcessCompletions"/>, or the database is being disposed. A loader with long work checks it
    /// between its steps and stops early, with <see cref="ErrorKind.Cancelled"/> or an
    /// <see cref="OperationCanceledException"/>; an object it returns anyway is released unused.
    /// </summary>
    /// <exception cref="InvalidOperationException">This is <c>default(AssetLoadContext)</c>.</exception>
    /// <remarks>
    /// <para>
    /// Once it's cancelled, nobody gets to see what comes of the load. Any error is dropped, and so is an
    /// <see cref="OperationCanceledException"/>, whichever token it names. Another exception is a bug in the loader, and is
    /// logged as one.
    /// </para>
    /// <para>
    /// What a loader registers with the token runs on the database's owner thread, inside <c>ProcessCompletions</c> or
    /// <see cref="AssetDatabase.Dispose"/>, while the loader may still be at work on its own. It can't change the database, and
    /// an exception from it is logged. When the token is cancelled already, it runs at once instead, on the loader's own
    /// thread, and an exception from it comes out of the call that registers it. A loader disposes such a registration before
    /// it returns: the token can be cancelled after that too, as long as the result isn't taken. It doesn't use the token
    /// itself after the call.
    /// </para>
    /// <para>
    /// Nothing can cancel a load while its loader runs on the owner thread. For a load that was never handed over to a worker,
    /// the token is <see cref="CancellationToken.None"/>.
    /// </para>
    /// </remarks>
    public CancellationToken CancellationToken => _resolver is null ? throw NotCreated() : _cancellationToken;

    /// <summary>
    /// Gets the loaded object of a dependency, for use during the load call. An object that keeps the dependency keeps
    /// its handle (<see cref="GetDependencyHandle"/>), because a reload replaces the object but not the handle.
    /// </summary>
    /// <typeparam name="TDep">The object's type, or a base type or an interface of it.</typeparam>
    /// <param name="id">The dependency's id, one of <see cref="Dependencies"/>.</param>
    /// <returns>The object. The database owns it, so the loader never disposes it.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="id"/> isn't in <see cref="Dependencies"/>, its object isn't a <typeparamref name="TDep"/>, or this
    /// is <c>default(AssetLoadContext)</c>.
    /// </exception>
    public TDep GetDependency<TDep>(AssetId id)
        where TDep : class => Resolve<TDep>(id, out _);

    /// <summary>
    /// Gets the handle of a dependency, for the loaded object to keep. It needs no reference of its own: the database
    /// keeps an asset's dependencies loaded for as long as the asset is.
    /// </summary>
    /// <typeparam name="TDep">The type of the dependency's object, or a base type or an interface of it.</typeparam>
    /// <param name="id">The dependency's id, one of <see cref="Dependencies"/>.</param>
    /// <returns>The handle the database holds for the dependency.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="id"/> isn't in <see cref="Dependencies"/>, its object isn't a <typeparamref name="TDep"/>, or this
    /// is <c>default(AssetLoadContext)</c>.
    /// </exception>
    public AssetHandle<TDep> GetDependencyHandle<TDep>(AssetId id)
        where TDep : class
    {
        _ = Resolve<TDep>(id, out Handle handle);
        return new AssetHandle<TDep>(handle);
    }

    // Both lookups: the same checks, in the same order.
    private TDep Resolve<TDep>(AssetId id, out Handle handle)
        where TDep : class
    {
        if (_resolver is null)
        {
            throw NotCreated();
        }

        // The type arguments pick the overload that compares through a struct; the IComparable<T> one would box the id.
        if (MemoryExtensions.BinarySearch<AssetId, AssetId>(_dependencies, id) < 0)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"Asset {_id} doesn't list {id} as a dependency, so its loader can't get it as a {typeof(TDep)}."));
        }

        if (!_resolver.TryResolve(id, out object? asset, out handle))
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"Asset {_id} lists {id} as a dependency, but no object is loaded for it to get as a {typeof(TDep)}. This is a bug in the asset database."));
        }

        return asset as TDep ?? throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"Dependency {id} of asset {_id} is loaded as {asset.GetType()}, which isn't a {typeof(TDep)}."));
    }

    private static InvalidOperationException NotCreated() =>
        new("This is default(AssetLoadContext), not created by the asset database, so it describes no load.");

    /// <summary>
    /// Gives a context its dependencies' objects and handles. The asset database's are
    /// <see cref="Internal.LoadedDependencies"/>.
    /// </summary>
    /// <remarks>
    /// A context calls it on the thread its load runs on: the database's owner thread or a worker. Several workers load
    /// at once, so an implementation contexts share must be thread-safe.
    /// </remarks>
    internal interface IDependencyResolver
    {
        /// <summary>Finds the loaded object of a dependency and its handle. Allocates nothing.</summary>
        /// <param name="id">The dependency's id. A context asks only for ids in its <see cref="Dependencies"/>.</param>
        /// <param name="asset">The object, when this returns <see langword="true"/>.</param>
        /// <param name="handle">The handle the database holds for the asset, when this returns <see langword="true"/>.</param>
        /// <returns>
        /// <see langword="true"/> when the asset is loaded. The database loads every dependency before it creates the
        /// context and keeps it loaded during the call, so <see langword="false"/> is a bug in the database: the lookup
        /// throws <see cref="InvalidOperationException"/> saying so.
        /// </returns>
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle);
    }
}
