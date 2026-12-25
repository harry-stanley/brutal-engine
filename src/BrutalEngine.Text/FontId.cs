namespace BrutalEngine.Text;

/// <summary>Names one font of a text system, also after the font is disposed (docs/design/text.md, section 1).</summary>
/// <param name="Value">
/// The number: 0 names no font, and a system's fonts count from 1 in the order they were loaded. A system never gives a
/// number out twice; two systems do give out the same ones.
/// </param>
/// <remarks>An immutable value, safe to use on any thread.</remarks>
public readonly record struct FontId(uint Value);
