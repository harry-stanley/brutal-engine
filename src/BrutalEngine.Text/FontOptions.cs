using System;

namespace BrutalEngine.Text;

/// <summary>How a font is loaded: which face of the file, and what it is called (docs/design/text.md, section 1).</summary>
/// <remarks>
/// An immutable value, safe to share between threads; <see langword="default"/> loads the first face under its own name.
/// Setting a property checks nothing: <see cref="TextSystem.LoadFont"/> checks the ranges in the property docs.
/// </remarks>
public readonly record struct FontOptions
{
    private const int LargestFaceIndex = 65_535;
    private const int LongestName = 256;

    /// <summary>The index of the face in the file. Only a collection (TTC, OTC) has more than the first one.</summary>
    /// <value>0 by default; from 0 to 65,535, and below the file's number of faces.</value>
    public int FaceIndex { get; init; }

    /// <summary>What the font is called in messages and in the log.</summary>
    /// <value>
    /// <see langword="null"/> by default, which makes <see cref="Font.Name"/> from the names in the file; otherwise 1 to
    /// 256 characters.
    /// </value>
    public string? Name { get; init; }

    /// <summary>
    /// Throws if an option is outside its documented range, <see cref="FaceIndex"/> first; returns normally otherwise.
    /// </summary>
    /// <remarks>Allocates only when it throws.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="FaceIndex"/> is outside its range, and is the exception's
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/>.
    /// </exception>
    /// <exception cref="ArgumentException"><see cref="Name"/> is empty or too long.</exception>
    internal void Validate()
    {
        const string Parameter = "options";

        // FreeType reads a negative index as a question, and the bits from 16 on as an instance of a variable font.
        if (FaceIndex is < 0 or > LargestFaceIndex)
        {
            throw new ArgumentOutOfRangeException(Parameter, FaceIndex, "FontOptions.FaceIndex must be from 0 to 65,535.");
        }

        if (Name is { Length: 0 or > LongestName })
        {
            throw new ArgumentException("FontOptions.Name must be null or 1 to 256 characters long.", Parameter);
        }
    }
}
