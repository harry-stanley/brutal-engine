using System;
using System.Collections.Generic;

namespace BrutalEngine.Assets.Internal;

/// <summary>The assets that wait to be loaded: the ones of a higher priority first, and within one in the order they came.</summary>
/// <remarks>
/// A record brings its own node (<see cref="AssetRecord.Request"/>), so no member allocates or searches. Not thread-safe:
/// only the database's owner thread uses it.
/// </remarks>
internal sealed class LoadQueue
{
    // By priority, the highest first.
    private readonly LinkedList<AssetRecord>[] _requests = [new(), new(), new()];

    /// <summary>The asset to load next, which stays in the queue; <see langword="null"/> when none waits.</summary>
    internal AssetRecord? First
    {
        get
        {
            foreach (LinkedList<AssetRecord> requests in _requests)
            {
                if (requests.First is LinkedListNode<AssetRecord> first)
                {
                    return first.Value;
                }
            }

            return null;
        }
    }

    /// <summary>Adds an asset, after the others of its priority.</summary>
    /// <param name="record">The record of an asset that isn't in the queue.</param>
    /// <param name="priority">A defined priority (not checked).</param>
    internal void Add(AssetRecord record, AssetPriority priority) => _requests[AssetPriority.High - priority].AddLast(record.Request);

    /// <summary>Takes an asset out, wherever it is. Does nothing for one that isn't in the queue.</summary>
    /// <param name="record">The asset's record.</param>
    internal static void Remove(AssetRecord record) => record.Request.List?.Remove(record.Request);

    /// <summary>Takes every asset out.</summary>
    internal void Clear() => Array.ForEach(_requests, requests => requests.Clear());
}
