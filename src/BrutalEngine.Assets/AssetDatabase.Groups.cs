using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Load groups, and what they need of the database.</content>
public sealed partial class AssetDatabase
{
    // The groups that haven't ended. Each brings its own node, so forgetting one doesn't search for it.
    private readonly LinkedList<AssetGroup> _groups = new();

    /// <summary>How many groups haven't ended.</summary>
    internal int GroupCount => _groups.Count;

    /// <summary>
    /// Creates a load group: assets that are loaded through it are counted together, and given back with one call.
    /// </summary>
    /// <param name="name">
    /// A name for messages and tools, such as that of a level, with 1 to 64 characters (<see cref="string.Length"/>). Two groups
    /// can have the same one.
    /// </param>
    /// <returns>A group without assets. The caller disposes it; disposing the database ends it at the latest.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or longer than 64 characters.</exception>
    /// <exception cref="InvalidOperationException">Called by a loader, while the database is calling it.</exception>
    public AssetGroup CreateGroup(string name)
    {
        ThrowIfUnchangeable("AssetDatabase.CreateGroup");
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is 0 or > AssetGroup.MaxNameLength)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"An asset group's name has 1 to {AssetGroup.MaxNameLength} characters, but this one has {name.Length}."),
                nameof(name));
        }

        AssetGroup group = new(this, name);
        _groups.AddLast(group.Node);
        return group;
    }

    /// <summary>The first check of every member of a group.</summary>
    /// <param name="apiName">The member.</param>
    /// <exception cref="WrongThreadException">The calling thread isn't the owner thread.</exception>
    internal void ThrowIfWrongThread(string apiName) => _owner.ThrowIfNotCurrentThread(apiName);

    /// <summary>Takes a group that ends out of the database.</summary>
    /// <param name="group">A group of this database that hasn't ended.</param>
    internal void ForgetGroup(AssetGroup group) => _groups.Remove(group.Node);

    /// <summary>Gets the state of an asset of a group.</summary>
    /// <param name="handle">The asset's handle.</param>
    /// <returns>As <see cref="GetState"/>.</returns>
    /// <exception cref="StaleHandleException">The asset was unloaded.</exception>
    internal AssetState StateOf(Handle handle) => Find(handle).State;

    /// <summary>Gets whether an asset has exactly one reference that isn't that of an asset which depends on it.</summary>
    /// <param name="handle">The asset's handle.</param>
    /// <returns><see langword="true"/> for exactly one.</returns>
    /// <exception cref="StaleHandleException">The asset was unloaded.</exception>
    internal bool IsOnlyReference(Handle handle)
    {
        AssetRecord record = Find(handle);
        return record.References - record.HeldReferences == 1;
    }

    /// <summary>Gives a group's reference back, with the check of <see cref="Release"/>.</summary>
    /// <param name="handle">The asset's handle.</param>
    /// <exception cref="StaleHandleException">The asset was unloaded.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Release"/>.</exception>
    internal void GiveBack(Handle handle) => GiveCallersReference(Find(handle));

    private AssetRecord Find(Handle handle) =>
        _handles.IsValid(handle) ? _records[(int)handle.Index]! : throw new StaleHandleException(handle);

    // For the Dispose of the database: the objects and the records of their assets go next.
    private void EndGroups()
    {
        foreach (AssetGroup group in _groups)
        {
            group.Clear();
        }

        _groups.Clear();
    }
}
