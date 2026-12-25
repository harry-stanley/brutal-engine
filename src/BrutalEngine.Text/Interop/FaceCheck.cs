using System;
using System.Globalization;
using System.Text;
using BrutalEngine.Core;

namespace BrutalEngine.Text.Interop;

/// <summary>Decides whether text can use a face that FreeType has opened (docs/design/text.md, section 3).</summary>
/// <remarks>Thread safety: pure, and safe to call from any thread.</remarks>
internal static class FaceCheck
{
    /// <summary><c>FT_FACE_FLAG_SCALABLE</c> (<c>freetype/freetype.h:1413</c>): the face has outlines.</summary>
    internal const long Scalable = 1L << 0;

    /// <summary><c>FT_FACE_FLAG_FIXED_SIZES</c> (<c>freetype/freetype.h:1414</c>): the face has bitmap strikes.</summary>
    internal const long FixedSizes = 1L << 1;

    /// <summary><c>FT_FACE_FLAG_SFNT</c> (<c>freetype/freetype.h:1416</c>): the file has the TrueType and OpenType tables.</summary>
    internal const long Sfnt = 1L << 3;

    /// <summary><c>FT_FACE_FLAG_KERNING</c> (<c>freetype/freetype.h:1419</c>): FreeType reads the face's kerning.</summary>
    internal const long Kerning = 1L << 6;

    /// <summary><c>FT_FACE_FLAG_COLOR</c> (<c>freetype/freetype.h:1427</c>): the face has coloured glyphs.</summary>
    internal const long Color = 1L << 14;

    private const int MaxGlyphs = 65_536;

    /// <summary>Checks a face in this order: its format, its character map, its glyphs, and that they can be drawn.</summary>
    /// <param name="format">What <c>FT_Get_Font_Format</c> returned, empty for null.</param>
    /// <param name="flags"><c>FT_FaceRec.face_flags</c>.</param>
    /// <param name="unicodeMap">Whether <c>FT_Select_Charmap</c> found a Unicode character map.</param>
    /// <param name="glyphCount"><c>FT_FaceRec.num_glyphs</c>.</param>
    /// <returns>
    /// Success; or the first failure: <see cref="ErrorKind.Unsupported"/> for any format but TrueType and OpenType CFF (a
    /// bare CFF file has no OpenType tables), without a Unicode map, and for colour without outlines;
    /// <see cref="ErrorKind.InvalidData"/> for no glyph or more than 65,536, and for neither outlines nor strikes.
    /// </returns>
    /// <remarks>Allocates only the message of a failure.</remarks>
    public static Result Check(ReadOnlySpan<byte> format, long flags, Result unicodeMap, long glyphCount)
    {
        bool isCff = format.SequenceEqual("CFF"u8);
        if (!isCff && !format.SequenceEqual("TrueType"u8))
        {
            string name = FontNames.Quote(Encoding.Latin1.GetString(format));
            return Unsupported($"the font format is {name}, expected TrueType or OpenType CFF");
        }

        if ((flags & Sfnt) == 0)
        {
            return Unsupported($"it is a bare {(isCff ? "CFF" : "TrueType")} file, expected one with the OpenType tables");
        }

        if (unicodeMap.TryGetError(out EngineError error))
        {
            return new EngineError(ErrorKind.Unsupported, "it has no Unicode character map: " + error.Message, error.NativeCode);
        }

        if (glyphCount is < 1 or > MaxGlyphs)
        {
            return Invalid($"it has {glyphCount} glyphs, expected 1 to 65,536");
        }

        return (flags & (Scalable | FixedSizes | Color)) switch
        {
            Color or (Color | FixedSizes) => Unsupported($"its glyphs are colour bitmaps only, expected outlines"),
            0 => Invalid($"it has neither outlines nor bitmap strikes"),
            _ => Result.Success,
        };
    }

    private static Result Unsupported(FormattableString problem) =>
        new EngineError(ErrorKind.Unsupported, problem.ToString(CultureInfo.InvariantCulture));

    private static Result Invalid(FormattableString problem) =>
        new EngineError(ErrorKind.InvalidData, problem.ToString(CultureInfo.InvariantCulture));
}
