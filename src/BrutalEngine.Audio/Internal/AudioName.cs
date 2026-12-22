namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The grammar of the names in a mixer setup (docs/design/audio.md section 1, "Mixer setup and effects"). Safe to use
/// from any thread.
/// </summary>
internal static class AudioName
{
    /// <summary>The most characters a name may have.</summary>
    private const int MaxLength = 64;

    /// <summary>Whether a name matches <c>[a-z0-9._-]{1,64}</c>, in ASCII characters only.</summary>
    /// <param name="name">The name; not null.</param>
    /// <returns><see langword="true"/> when the whole name matches.</returns>
    /// <remarks>Allocates nothing.</remarks>
    internal static bool IsValid(string name)
    {
        if (name.Length is 0 or > MaxLength)
        {
            return false;
        }

        foreach (char c in name)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
