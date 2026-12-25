using System;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Counting what the database has.</content>
public sealed partial class AssetDatabase
{
    // Of the assets that have a handle. Each count changes where an asset's state does, so reading them takes no walk.
    private int _loadingCount;
    private int _failedCount;
    private long _residentBytes;

    // Since the start, and of all assets.
    private long _loadsCompleted;

    /// <summary>
    /// Counts the assets that have a handle, by their state, and the bytes of their content and of the loads that are on their
    /// way. Takes the same time however many assets there are, and allocates nothing.
    /// </summary>
    /// <value>The counts of this moment.</value>
    /// <remarks>
    /// <see cref="AssetStatistics.InFlightBytes"/> grows whenever a worker starts a load. The rest changes only on the owner
    /// thread: in calls of the database, and when its graphics device is recovered after a loss.
    /// </remarks>
    /// <exception cref="WrongThreadException">Read on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public AssetStatistics Statistics
    {
        get
        {
            ThrowIfUnusable("AssetDatabase.Statistics");
            return new AssetStatistics
            {
                Live = _assets.Count,
                Loading = _loadingCount,
                Failed = _failedCount,
                ResidentBytes = _residentBytes,
                InFlightBytes = Workers?.InFlightBytes ?? 0,
                LoadsCompleted = _loadsCompleted,
            };
        }
    }

    // For an asset that has just got its handle.
    private void CountLoading(AssetRecord record)
    {
        _loadingCount++;
        _residentBytes += record.Size;
    }

    // For an asset whose source was imported, because its size wasn't known before.
    private void CountImported(AssetRecord record)
    {
        record.Size = record.Import!.Data.Length;
        _residentBytes += record.Size;
    }

    // For an asset that was loading, and is loaded now or has failed.
    private void CountCompleted()
    {
        _loadingCount--;
        _loadsCompleted++;
    }

    // For an asset that has failed, and was loading or loaded until now.
    private void CountFailed(AssetRecord record)
    {
        _failedCount++;
        _residentBytes -= record.Size;
    }

    // For an asset that loses its handle.
    private void CountGone(AssetRecord record)
    {
        if (record.State == AssetState.Failed)
        {
            _failedCount--;
            return;
        }

        _loadingCount -= record.State == AssetState.Loading ? 1 : 0;
        _residentBytes -= record.Size;
    }
}
