namespace BrutalEngine.Text.Unicode;

/// <summary>
/// How a character behaves at the end of a line: the Line_Break values of <c>UAX #14</c> that are left after the engine's
/// resolution, and two for quotation marks (docs/design/text.md, section 6, "The UAX #14 subset").
/// </summary>
/// <remarks>The numbers are part of the format of <c>LineBreak.bin</c>.</remarks>
internal enum LineBreakClass : byte
{
    Al = 0, // Alphabetic, and every value that resolves to it
    B2 = 1, // Break opportunity before and after
    Ba = 2, // Break after
    Bb = 3, // Break before
    Bk = 4, // Mandatory break
    Cb = 5, // Contingent break
    Cl = 6, // Close punctuation
    Cm = 7, // Combining mark
    Cp = 8, // Close parenthesis
    Cr = 9, // Carriage return
    Eb = 10, // Emoji base
    Em = 11, // Emoji modifier
    Ex = 12, // Exclamation or interrogation
    Gl = 13, // Non-breaking glue
    H2 = 14, // Hangul LV syllable
    H3 = 15, // Hangul LVT syllable
    Hh = 16, // Unambiguous hyphen
    Hl = 17, // Hebrew letter
    Hy = 18, // Hyphen
    Id = 19, // Ideographic
    In = 20, // Inseparable
    Is = 21, // Infix numeric separator
    Jl = 22, // Hangul L jamo
    Jt = 23, // Hangul T jamo
    Jv = 24, // Hangul V jamo
    Lf = 25, // Line feed
    Nl = 26, // Next line
    Ns = 27, // Nonstarter
    Nu = 28, // Numeric
    Op = 29, // Open punctuation
    Po = 30, // Postfix numeric
    Pr = 31, // Prefix numeric
    Qu = 32, // Quotation, neither initial nor final
    QuInitial = 33, // Quotation of General_Category Pi
    QuFinal = 34, // Quotation of General_Category Pf
    Ri = 35, // Regional indicator
    Sp = 36, // Space
    Sy = 37, // Symbol allowing a break after
    Wj = 38, // Word joiner
    Zw = 39, // Zero width space
    Zwj = 40, // Zero width joiner
}
