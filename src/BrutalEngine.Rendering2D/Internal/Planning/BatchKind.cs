namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>What a <see cref="SpriteBatch"/> draws. A change of kind always starts a new batch.</summary>
internal enum BatchKind
{
    /// <summary>Instances of packet entries: the only kind so far.</summary>
    Sprites = 0,
}
