namespace BrutalEngine.Assets;

/// <summary>Whether an asset is still loading, loaded, or failed.</summary>
/// <remarks>
/// No member has the value 0, so <c>default(AssetState)</c> is undefined: the asset database never returns it
/// (<see cref="AssetDatabase.GetState"/>, docs/design/assets.md section 2).
/// </remarks>
public enum AssetState
{
    /// <summary>The asset hasn't loaded yet, so it has no object to read.</summary>
    Loading = 1,

    /// <summary>The asset has loaded and its object can be read.</summary>
    Loaded = 2,

    /// <summary>
    /// The load failed, or the object was lost with the graphics device, so the asset has no object to read, only the error
    /// that says why.
    /// </summary>
    Failed = 3,
}
