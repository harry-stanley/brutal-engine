using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <summary>
/// Assets that a game loads, watches and gives back together, such as those of one level (docs/design/assets.md section 3,
/// "Load groups"). <see cref="AssetDatabase.CreateGroup"/> makes one.
/// </summary>
/// <remarks>
/// <para>
/// A group holds one reference to each asset that was loaded through it, however often that was, and <see cref="Dispose"/>
/// gives them all back. Other groups, and loads of the database itself, have references of their own, so an asset that two
/// levels share stays loaded while one of them ends. It has no event: a loading screen reads the counts each frame.
/// </para>
/// <para>
/// The references belong to the group, so its handles aren't given to <see cref="AssetDatabase.Release"/>. Code that uses an
/// asset for longer than the group lives takes a reference with <see cref="AssetDatabase.AddReference"/>, and releases that
/// one. If a game has released a group's reference all the same, <see cref="LoadedCount"/>, <see cref="FailedCount"/> and
/// <see cref="IsComplete"/> throw once the asset is unloaded, until it's loaded through the group again.
/// </para>
/// <para>
/// Every member may only be used on the owner thread of the database. Disposing the database ends its groups. A group that has
/// ended, either way, has no assets: its counts are 0, and it is complete.
/// </para>
/// </remarks>
public sealed class AssetGroup : IDisposable
{
    /// <summary>The length of the longest name.</summary>
    internal const int MaxNameLength = 64;

    private readonly AssetDatabase _database;
    private readonly string _name;

    // The handle of each asset, in the order of their first loads, and where each id's is.
    private readonly List<Handle> _handles = [];
    private readonly Dictionary<AssetId, int> _places = [];

    /// <summary>Creates a group without assets.</summary>
    /// <param name="database">The database, which adds <see cref="Node"/> to its groups.</param>
    /// <param name="name">A valid name.</param>
    internal AssetGroup(AssetDatabase database, string name)
    {
        _database = database;
        _name = name;
        Node = new(this);
    }

    /// <summary>
    /// The name that the group was created with, for messages and tools. It stays when the group has ended.
    /// </summary>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    public string Name
    {
        get
        {
            _database.ThrowIfWrongThread("AssetGroup.Name");
            return _name;
        }
    }

    /// <summary>
    /// How many assets the group has, in any state: the number of different ids that were loaded through it. Allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    public int Count
    {
        get
        {
            _database.ThrowIfWrongThread("AssetGroup.Count");
            return _handles.Count;
        }
    }

    /// <summary>
    /// How many of the assets are <see cref="AssetState.Loaded"/> now. This looks at each asset, and allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    /// <exception cref="StaleHandleException">
    /// An asset was unloaded, because the game released the group's reference to it.
    /// </exception>
    public int LoadedCount => CountIn(AssetState.Loaded, "AssetGroup.LoadedCount");

    /// <summary>
    /// How many of the assets are <see cref="AssetState.Failed"/> now. This looks at each asset, and allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    /// <exception cref="StaleHandleException">As for <see cref="LoadedCount"/>.</exception>
    public int FailedCount => CountIn(AssetState.Failed, "AssetGroup.FailedCount");

    /// <summary>
    /// Whether none of the assets is <see cref="AssetState.Loading"/> now: each is loaded or has failed, or there are none.
    /// This looks at each asset, and allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    /// <exception cref="StaleHandleException">As for <see cref="LoadedCount"/>.</exception>
    public bool IsComplete => CountIn(AssetState.Loading, "AssetGroup.IsComplete") == 0;

    /// <summary>The group's place among the groups of its database. In no list once the group has ended.</summary>
    internal LinkedListNode<AssetGroup> Node { get; }

    private bool HasEnded => Node.List is null;

    /// <summary>
    /// Queues an asset to be loaded, as <see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/> does, and adds it to
    /// the group, which holds the reference. An asset that the group already has gets no second one.
    /// </summary>
    /// <typeparam name="T">
    /// The type of the asset's object, as for <see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>.
    /// </typeparam>
    /// <param name="id">The asset's id.</param>
    /// <param name="priority">
    /// As for <see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>. A higher one raises an asset that is still
    /// loading, also when the group already has it.
    /// </param>
    /// <returns>
    /// The asset's handle, the same one as from the database; or the error of
    /// <see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>, and then the group is as it was. An asset that fails
    /// later stays in the group (<see cref="FailedCount"/>).
    /// </returns>
    /// <remarks>
    /// When the game has released the group's reference to an asset, a load of it repairs the group: it keeps the new reference
    /// if its own is certainly gone, because the asset was unloaded, or because no reference but the new one and those of
    /// dependants is left. Otherwise someone else has a reference too, and the group can't tell that its own is gone: it gives
    /// the new one back, as for every asset that it has.
    /// <para/>
    /// Allocates as <see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/> does, and when the group has to grow.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The group is disposed, or its database is.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a loader, while the database is calling it; or the asset has <see cref="int.MaxValue"/> references. The group
    /// is as it was.
    /// </exception>
#pragma warning disable RS0026 // Neither AssetId nor AssetRef<T> converts to the other, so a call whose first argument has a type can only mean one of the two overloads.
    public Result<AssetHandle<T>> Load<T>(AssetId id, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfLoadIsRefused();

        // What can run out of memory here comes first, so that no reference is left over. The list's doubling sets both.
        _handles.EnsureCapacity(_handles.Count + 1);
        _places.EnsureCapacity(_handles.Capacity);
        Result<AssetHandle<T>> loaded = _database.Load<T>(id, priority);
        if (!loaded.TryGetValue(out AssetHandle<T> asset))
        {
            return loaded;
        }

        if (!_places.TryGetValue(id, out int place))
        {
            _places.Add(id, _handles.Count);
            _handles.Add(asset.Value);
        }
        else if (_handles[place] != asset.Value || _database.IsOnlyReference(asset.Value))
        {
            // The game has released the group's reference, so the new one takes its place.
            _handles[place] = asset.Value;
        }
        else
        {
            _database.GiveBack(asset.Value);
        }

        return loaded;
    }

    /// <summary>
    /// Queues the asset that a reference names, and adds it to the group, as <see cref="Load{T}(AssetId, AssetPriority)"/>
    /// does with <see cref="AssetRef{T}.Id"/>.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="reference">The reference. The group keeps the asset, not this value.</param>
    /// <param name="priority">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</param>
    /// <returns>As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</returns>
    /// <remarks>Allocates as <see cref="Load{T}(AssetId, AssetPriority)"/> does.</remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The group is disposed, or its database is.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="reference"/> is none (<see cref="AssetRef{T}.IsNone"/>). The group is as it was.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</exception>
    public Result<AssetHandle<T>> Load<T>(AssetRef<T> reference, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfLoadIsRefused();
        AssetDatabase.ThrowIfNone(reference);
        return Load<T>(reference.Id, priority);
    }
#pragma warning restore RS0026

    /// <summary>
    /// Ends the group: gives its references back, the one of the last asset first. An asset without references is unloaded by
    /// the next <see cref="AssetDatabase.ProcessCompletions"/>, also when it hasn't loaded yet. Calling this again does nothing,
    /// and neither does a call after the database was disposed. Allocates nothing, unless it throws.
    /// </summary>
    /// <remarks>
    /// When the game has released the group's reference to an asset, and no other is left but those of dependants, this throws,
    /// but only once all the others are given back and the group has ended. Of several exceptions, the first one reaches the
    /// caller. When someone else has a reference to that asset, the group can't tell that its own is gone: it gives theirs
    /// back, without an exception, so the asset can be unloaded while they still use it.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="StaleHandleException">As for <see cref="LoadedCount"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a loader, while the database is calling it, and nothing changes then; or an asset has no references left, or
    /// only those of assets that depend on it, because the game released the group's.
    /// </exception>
    public void Dispose()
    {
        _database.ThrowIfWrongThread("AssetGroup.Dispose");
        if (HasEnded)
        {
            return;
        }

        _database.ThrowIfLoaderRuns("AssetGroup.Dispose");
        _database.ForgetGroup(this);
        ExceptionDispatchInfo? first = null;
        for (int i = _handles.Count - 1; i >= 0; i--)
        {
            try
            {
                _database.GiveBack(_handles[i]);
            }
#pragma warning disable CA1031 // A group that has ended can't be disposed again, so the other references would never be given back: the first exception is thrown once they are.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                first ??= ExceptionDispatchInfo.Capture(exception);
            }
        }

        Clear();
        first?.Throw();
    }

    /// <summary>Forgets the assets, for a group that has ended. Gives no reference back.</summary>
    internal void Clear()
    {
        _handles.Clear();
        _places.Clear();
    }

    private int CountIn(AssetState state, string apiName)
    {
        _database.ThrowIfWrongThread(apiName);
        int count = 0;
        foreach (Handle handle in _handles)
        {
            count += _database.StateOf(handle) == state ? 1 : 0;
        }

        return count;
    }

    // What both overloads of Load check first, in this order.
    private void ThrowIfLoadIsRefused()
    {
        _database.ThrowIfWrongThread("AssetGroup.Load");
        ObjectDisposedException.ThrowIf(HasEnded, this);
        _database.ThrowIfLoaderRuns("AssetGroup.Load");
    }
}
