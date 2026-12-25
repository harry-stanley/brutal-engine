namespace BrutalEngine.Assets;

/// <summary>
/// Which of the queued assets are loaded first (<see cref="AssetDatabase.Load{T}(AssetId, AssetPriority)"/>,
/// docs/design/assets.md section 3).
/// </summary>
public enum AssetPriority
{
    /// <summary>After every other asset: for what isn't needed soon, such as the next level.</summary>
    Low = -1,

    /// <summary>The default (value 0).</summary>
    Normal = 0,

    /// <summary>Before every other asset: for what is missing on the screen.</summary>
    High = 1,
}
