namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Creates databases without worker threads, for the rows that count on <see cref="AssetDatabase.ProcessCompletions"/>
/// having loaded everything when it returns. <see cref="WorkerTests"/> has the ones with workers.
/// </summary>
internal static class InlineDatabase
{
    public static AssetDatabase Create(AssetDatabaseOptions options) => AssetDatabase.Create(options with { WorkerCount = 0 }).Value;
}
