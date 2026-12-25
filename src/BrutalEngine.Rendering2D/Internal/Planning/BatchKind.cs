namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>What a <see cref="SpriteBatch"/> draws. A change of kind always starts a new batch.</summary>
internal enum BatchKind
{
    /// <summary>Sprites of the packet.</summary>
    Sprites = 0,

    /// <summary>One retained draw of the packet, with all instances of its batch.</summary>
    Retained = 1,
}
