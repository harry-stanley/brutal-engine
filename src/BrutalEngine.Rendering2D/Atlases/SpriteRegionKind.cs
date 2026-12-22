namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>What a sprite region was made from.</summary>
/// <remarks>
/// <see cref="Member"/> is <c>default(SpriteRegionKind)</c>. The values are fixed: new members are only ever added,
/// never renumbered.
/// </remarks>
public enum SpriteRegionKind
{
    /// <summary>The default (value 0): one image of a sprite atlas, which has an asset id of its own.</summary>
    Member = 0,

    /// <summary>One frame of an Aseprite file.</summary>
    Frame = 1,

    /// <summary>One slice of an Aseprite file: a named rectangle in its image.</summary>
    Slice = 2,
}
