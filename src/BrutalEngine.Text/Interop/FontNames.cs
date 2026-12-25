using System;
using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace BrutalEngine.Text.Interop;

/// <summary>A font's names: read from FreeType, put together, and shown in messages (docs/design/text.md, section 3).</summary>
/// <remarks>Thread safety: every member is pure and safe to call from any thread. Each one allocates its result.</remarks>
internal static unsafe class FontNames
{
    private const int LongestRead = 256;
    private const int LongestShown = 64;

    /// <summary>Reads a name that FreeType holds.</summary>
    /// <param name="name">The zero-terminated name, or null.</param>
    /// <returns>Its first 256 bytes, each one a Latin-1 character; empty for null.</returns>
    public static string Read(byte* name)
    {
        // Sound: FreeType ends its names with a zero, and the caller's face, which owns this one, is live. The span of a
        // null pointer is empty.
        ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        return Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, LongestRead)]);
    }

    /// <summary>Makes the name of a font that was loaded without one.</summary>
    /// <param name="family">The file's family name, or an empty text.</param>
    /// <param name="style">The file's style name, or an empty text.</param>
    /// <param name="faceIndex">The face's index in the file.</param>
    /// <returns>The family and the style with a space between them, the one that isn't empty, or <c>face 0</c>.</returns>
    public static string Default(string family, string style, int faceIndex) => (family.Length > 0, style.Length > 0) switch
    {
        (true, true) => family + " " + style,
        (false, false) => string.Create(CultureInfo.InvariantCulture, $"face {faceIndex}"),
        _ => family + style,
    };

    /// <summary>
    /// Quotes a name for a message or the log: its first 64 characters, then <c>...</c> if there are more. Written as
    /// <c>\uXXXX</c> are control characters, line and paragraph separators, lone surrogates, and the characters that embed,
    /// override or isolate a text direction, so a crafted name can't forge a log line. A surrogate pair that the cut would
    /// split is left out whole.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The text between single quotes.</returns>
    public static string Quote(string name)
    {
        int length = Math.Min(name.Length, LongestShown);
        if (length < name.Length && char.IsSurrogatePair(name[length - 1], name[length]))
        {
            length--;
        }

        StringBuilder shown = new("'", length + 5);
        ReadOnlySpan<char> rest = name.AsSpan(0, length);
        while (!rest.IsEmpty)
        {
            // Each of these is one UTF-16 unit, and so is what fails to decode: a lone surrogate.
            bool escaped = Rune.DecodeFromUtf16(rest, out Rune rune, out int used) != OperationStatus.Done
                || Rune.IsControl(rune) || rune.Value is (>= 0x2028 and <= 0x202E) or (>= 0x2066 and <= 0x2069);
            _ = escaped ? shown.Append(CultureInfo.InvariantCulture, $"\\u{(int)rest[0]:X4}") : shown.Append(rest[..used]);
            rest = rest[used..];
        }

        return shown.Append(length < name.Length ? "...'" : "'").ToString();
    }
}
