namespace BrutalEngine.Cook.Assets;

/// <summary>What a cook made, for its last line. The printer adds the errors and warnings it counted.</summary>
/// <param name="Assets">How many assets were cooked.</param>
/// <param name="Sources">From how many sources.</param>
/// <param name="Imported">How many of the sources were imported.</param>
/// <param name="FromCache">How many of them came from the cache.</param>
internal readonly record struct CookSummary(int Assets, int Sources, int Imported, int FromCache);
