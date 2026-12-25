namespace BrutalEngine.Assets;

/// <summary>
/// What an asset database has at one moment, and what its worker threads are loading (docs/design/assets.md section 3).
/// <see cref="AssetDatabase.Statistics"/> gives it.
/// </summary>
/// <remarks>
/// A copy, which doesn't follow the database. Immutable, so any thread can use it. No member allocates, except
/// <see cref="object.ToString"/>.
/// </remarks>
public readonly record struct AssetStatistics
{
    /// <summary>
    /// How many assets have a handle, in any state, also those that were loaded only because another one depends on them. One
    /// without references counts until it's unloaded (<see cref="AssetDatabase.ProcessCompletions"/>). The asset of a
    /// cancelled load doesn't count: it's gone from the call that cancels the load.
    /// </summary>
    public int Live { get; init; }

    /// <summary>
    /// How many of <see cref="Live"/> are <see cref="AssetState.Loading"/>: they are queued, wait for what they depend on, or
    /// are on their way.
    /// </summary>
    public int Loading { get; init; }

    /// <summary>How many of <see cref="Live"/> are <see cref="AssetState.Failed"/>.</summary>
    public int Failed { get; init; }

    /// <summary>
    /// The uncompressed size of the content of all loaded and loading assets, in bytes. An asset counts from when it gets its
    /// handle, so also before it's read, until it's unloaded or fails. One whose loader takes a stream
    /// (<see cref="AssetContentMode.Stream"/>) counts 0, because its content stays in the pack. One that comes from a source
    /// (<see cref="AssetDatabaseOptions.Importer"/>) counts what was imported from the call that takes the import, for a stream
    /// too, because that stays in memory.
    /// </summary>
    /// <remarks>What the loaders made of the content isn't measured: that can take less memory, or more.</remarks>
    public long ResidentBytes { get; init; }

    /// <summary>
    /// How many bytes the loads count that worker threads have started and whose results no call is done with yet:
    /// what <see cref="AssetDatabaseOptions.MaxInFlightBytes"/> bounds, which says what a load counts. A cancelled load is
    /// still among them until a call has taken its result. Always 0 with an <see cref="AssetDatabaseOptions.WorkerCount"/>
    /// of 0.
    /// </summary>
    public long InFlightBytes { get; init; }

    /// <summary>
    /// How often an asset has gone from <see cref="AssetState.Loading"/> to <see cref="AssetState.Loaded"/> or
    /// <see cref="AssetState.Failed"/> since the database was created: also when it failed only because of an asset it depends
    /// on, but not when its load was cancelled, and not when it was lost with the graphics device after it had loaded.
    /// </summary>
    /// <remarks>
    /// So an <see cref="AssetDatabase.LoadNow"/> that fails counts the assets it had begun to load, and those that were loading
    /// before and fail with it. It has begun none when a dependency isn't in the catalogue. An import
    /// (<see cref="AssetDatabaseOptions.Importer"/>) counts only when it fails, because after any other one the asset is still
    /// to be loaded.
    /// </remarks>
    public long LoadsCompleted { get; init; }
}
