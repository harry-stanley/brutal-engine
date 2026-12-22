using System;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// A registered loader without its asset type, so that the database can keep the loaders of every type in one table.
/// </summary>
/// <remarks>
/// The one subclass, <see cref="LoaderSlot{T}"/>, is created where the type is known at compile time, so calling a loader
/// needs no reflection. It passes every call on and has no state of its own, so it's as thread-safe as its loader.
/// </remarks>
internal abstract class LoaderSlot
{
    private protected LoaderSlot(AssetLoaderTraits traits) => Traits = traits;

    /// <summary>The loader's traits, as they were read and checked when it was registered.</summary>
    internal AssetLoaderTraits Traits { get; }

    /// <summary>The loader's own type, for messages.</summary>
    internal abstract Type LoaderType { get; }

    /// <summary>The type of the objects the loader makes: the <c>T</c> of its <see cref="IAssetLoader{T}"/>.</summary>
    internal abstract Type AssetType { get; }

    /// <summary>Calls the loader's <see cref="IAssetLoader{T}.Load"/>.</summary>
    /// <param name="context">The load, passed on as given.</param>
    /// <returns>The object the loader returned, or its error.</returns>
    internal abstract Result<object> Load(in AssetLoadContext context);

    /// <summary>Calls the loader's <see cref="IAssetLoader{T}.Release"/>.</summary>
    /// <param name="asset">An object <see cref="Load"/> returned.</param>
    /// <param name="reason">Why it's released, passed on as given.</param>
    /// <exception cref="InvalidCastException"><paramref name="asset"/> isn't an <see cref="AssetType"/>.</exception>
    internal abstract void Release(object asset, AssetReleaseReason reason);
}

/// <summary>The slot of a loader whose objects are of type <typeparamref name="T"/>.</summary>
/// <typeparam name="T">The type of the loaded object.</typeparam>
internal sealed class LoaderSlot<T> : LoaderSlot
    where T : class
{
    private readonly IAssetLoader<T> _loader;

    /// <summary>Creates the slot of a loader. It calls nothing on the loader.</summary>
    /// <param name="loader">The loader. The slot doesn't own it.</param>
    /// <param name="traits">The loader's traits, already read.</param>
    internal LoaderSlot(IAssetLoader<T> loader, AssetLoaderTraits traits)
        : base(traits) => _loader = loader;

    /// <inheritdoc />
    internal override Type LoaderType => _loader.GetType();

    /// <inheritdoc />
    internal override Type AssetType => typeof(T);

    /// <inheritdoc />
    internal override Result<object> Load(in AssetLoadContext context)
    {
        Result<T> loaded = _loader.Load(in context);
        return loaded.TryGetValue(out T? asset) ? new Result<object>(asset) : new Result<object>(loaded.Error);
    }

    /// <inheritdoc />
    internal override void Release(object asset, AssetReleaseReason reason) => _loader.Release((T)asset, reason);
}
