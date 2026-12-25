namespace BrutalEngine.Text.Unicode;

/// <summary>What the line-break rules ask of one character: a byte of the <see cref="LineBreakTable"/>.</summary>
/// <param name="Value">The byte: the class in bits 0-5, and a flag in each of bits 6 and 7.</param>
internal readonly record struct LineBreakProperties(byte Value)
{
    /// <summary>The character's class.</summary>
    internal LineBreakClass Class => (LineBreakClass)(Value & 0x3F);

    /// <summary>Whether the character's East Asian Width is F, W or H.</summary>
    internal bool IsEastAsian => (Value & 0x40) != 0;

    /// <summary>Whether the code point is unassigned and reserved for a pictograph (Extended_Pictographic).</summary>
    internal bool IsUnassignedPictographic => (Value & 0x80) != 0;
}
