namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>The order in which an animation tag's frames play.</summary>
/// <remarks>
/// The values are the ones Aseprite's file format uses. <see cref="Forward"/> is <c>default(SpriteTagDirection)</c>.
/// </remarks>
public enum SpriteTagDirection
{
    /// <summary>The default (value 0): from the first frame to the last.</summary>
    Forward = 0,

    /// <summary>From the last frame to the first.</summary>
    Reverse = 1,

    /// <summary>From the first frame to the last, then back.</summary>
    PingPong = 2,

    /// <summary>From the last frame to the first, then forward again.</summary>
    PingPongReverse = 3,
}
