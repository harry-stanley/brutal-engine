using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// The assets that the game has asked for since the last lookup: the ones of a higher priority first, and within one in the
/// order in which they came, also when they were raised.
/// </summary>
/// <remarks>Not thread-safe: only the database's owner thread uses it.</remarks>
internal sealed class LoadQueue
{
    // Only an entry that still is its asset's Request counts. The others are of assets that were raised or taken out since.
    private readonly PriorityQueue<AssetRecord, (int Priority, long Number)> _requests = new();
    private long _nextNumber = 1;

    /// <summary>Takes the asset out that comes first.</summary>
    /// <param name="record">The asset's record, when this returns <see langword="true"/>.</param>
    /// <param name="rank">The priority and the number that it was in the queue with.</param>
    /// <returns><see langword="false"/> when no asset waits.</returns>
    internal bool TryTake([NotNullWhen(true)] out AssetRecord? record, out (int Priority, long Number) rank)
    {
        while (_requests.TryDequeue(out record, out rank))
        {
            if (record.Request == rank)
            {
                record.Request = null;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Adds an asset, after the others of its priority. One that is in the queue already is raised, if the priority is higher
    /// than its own, and keeps its number. When this throws, nothing has changed.
    /// </summary>
    /// <param name="record">The asset's record.</param>
    /// <param name="priority">A defined priority (not checked).</param>
    internal void Add(AssetRecord record, AssetPriority priority)
    {
        (int Priority, long Number) rank = (AssetPriority.High - priority, record.Request?.Number ?? _nextNumber++);
        if (record.Request is null || rank.Priority < record.Request.Value.Priority)
        {
            _requests.Enqueue(record, rank);
            record.Request = rank;
        }
    }

    /// <summary>Takes an asset out, wherever it is. Does nothing for one that isn't in the queue.</summary>
    /// <param name="record">The asset's record.</param>
    internal static void Remove(AssetRecord record) => record.Request = null;

    /// <summary>Takes every asset out, when none of them is used any more.</summary>
    internal void Clear() => _requests.Clear();
}
