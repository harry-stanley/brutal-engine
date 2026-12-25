using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <summary>
/// Turns the cooked content of one kind of asset into the object a game uses, and releases that object when it's no
/// longer needed (docs/design/assets.md section 4). A game implements this for its own kinds, as engine modules do for
/// theirs.
/// </summary>
/// <typeparam name="T">The type of the loaded object.</typeparam>
/// <remarks>
/// <para>
/// A loader is registered with the asset database (<see cref="AssetDatabase.RegisterLoader"/>), which calls it to load the
/// assets of its kind (<see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>). On the database's owner thread, a
/// loader may read that database from <see cref="Load"/> and <see cref="Release"/>, but not change it: the members that do
/// throw <see cref="System.InvalidOperationException"/> there. On a worker thread it can't call it at all: every member
/// throws <see cref="Core.WrongThreadException"/>. A <see cref="Release"/> that the disposal of the database calls can't
/// read it either.
/// </para>
/// <para>
/// <b>Threads.</b> <see cref="Load"/> runs where <see cref="AssetLoaderTraits.Thread"/> says. With
/// <see cref="AssetLoadThread.Worker"/> several threads may call it at once, so it must be thread-safe.
/// <see cref="Release"/> always runs on the database's owner thread, possibly while a worker is in <see cref="Load"/>.
/// </para>
/// <para>
/// Calls that overlap can be for the same asset: when an asset is released while it loads and then loaded again, the
/// cancelled call can still be running when the new one starts. A loader that keeps state per asset between calls must
/// make that state safe for this.
/// </para>
/// <para>
/// <b>Ownership.</b> The database holds a registered loader until it's unregistered
/// (<see cref="AssetDatabase.UnregisterLoader"/>), and never disposes it. It owns every object <see cref="Load"/> returns and
/// passes each one to <see cref="Release"/> once; nothing else disposes them. A loader can
/// only be unregistered once all its objects are released.
/// </para>
/// <para><b>Allocation.</b> Both methods may allocate: they run when assets load and unload, not every frame.</para>
/// </remarks>
public interface IAssetLoader<T>
    where T : class
{
    /// <summary>
    /// The kind of asset this loader loads, the same on every read. A database has one loader per kind at a time; a kind a game
    /// defines has a lower-case letter in its code (<see cref="AssetKind"/>).
    /// </summary>
    public AssetKind Kind { get; }

    /// <summary>How the loader wants to be called. Read once, when the loader is registered.</summary>
    public AssetLoaderTraits Traits { get; }

    /// <summary>Loads one asset.</summary>
    /// <param name="context">
    /// The asset, its content and its dependencies. Valid only during this call, except for the source in
    /// <see cref="AssetLoadContext.Content"/>, which the loader may keep while the asset is loaded.
    /// </param>
    /// <returns>
    /// The new object, never <see langword="null"/>; or why there is none: <see cref="ErrorKind.InvalidData"/> for bad
    /// content, <see cref="ErrorKind.Unsupported"/> for valid content this version or this device can't use,
    /// <see cref="ErrorKind.Cancelled"/> for a load that stopped early because its
    /// <see cref="AssetLoadContext.CancellationToken"/> was cancelled, or the error of a graphics device call that failed.
    /// </returns>
    /// <remarks>
    /// Bad content is a failed result, not an exception. An exception is a bug in the loader: the database fails the
    /// asset with <see cref="ErrorKind.Unspecified"/> and the exception's message, and logs its stack. Only an
    /// <see cref="System.OperationCanceledException"/> is as good as <see cref="ErrorKind.Cancelled"/>, once the
    /// <see cref="AssetLoadContext.CancellationToken"/> is cancelled.
    /// </remarks>
    public Result<T> Load(in AssetLoadContext context);

    /// <summary>
    /// Releases an object <see cref="Load"/> returned: frees or disposes what it owns. A loader whose objects own nothing
    /// does nothing here.
    /// </summary>
    /// <param name="asset">The object. Nothing uses it after this call, except as <paramref name="reason"/> says.</param>
    /// <param name="reason">
    /// Why it's released. With <see cref="AssetReleaseReason.DeviceLost"/> the graphics device must not be called.
    /// </param>
    public void Release(T asset, AssetReleaseReason reason);
}
