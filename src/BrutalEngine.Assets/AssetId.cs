using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;

namespace BrutalEngine.Assets;

/// <summary>
/// The stable identity of an asset: a 128-bit GUID, generated once when the asset is created and kept through renames
/// and moves.
/// </summary>
/// <remarks>
/// <para>
/// The id is stored as its <em>canonical bytes</em>: the 16 bytes in the order of its text form (RFC 9562 network order,
/// what <see cref="Guid.TryWriteBytes(Span{byte}, bool, out int)"/> writes with <c>bigEndian: true</c>).
/// <see cref="WriteBytes"/> and <see cref="ReadBytes"/> use that order, and <see cref="CompareTo"/> compares those
/// bytes as unsigned values from the first, so ids sort in the ordinal order of their text forms. Another
/// implementation can sort ids from their bytes alone, without knowing .NET's <see cref="Guid"/> memory layout.
/// </para>
/// <para>
/// <c>default(AssetId)</c>, the all-zero id, is "no asset" (<see cref="IsNone"/>).
/// </para>
/// <para>
/// The text form is 36 characters: hexadecimal digits with hyphens at indices 8, 13, 18 and 23 (<see cref="Guid"/>
/// format <c>D</c>), for example <c>0f8fad5b-d9cb-469f-a165-70867728950e</c>. <see cref="Parse"/> and
/// <see cref="TryParse"/> accept that shape in either letter case and nothing else; the writers always write lower
/// case.
/// </para>
/// <para>
/// This type is immutable and thread-safe. No member allocates, except the two <c>ToString</c> overloads and the
/// exceptions <see cref="Parse"/> and the format members throw.
/// </para>
/// </remarks>
public readonly struct AssetId : IEquatable<AssetId>, IComparable<AssetId>, ISpanFormattable, IUtf8SpanFormattable
{
    // The length of an id's canonical bytes.
    private const int ByteCount = 16;

    // The length of the text form.
    private const int TextLength = 36;

    // The index of the hyphen between the text form's halves: the 16 digits before it (the first three groups) are
    // canonical bytes 0-7, the 16 after it (the last two groups) are bytes 8-15.
    private const int HalfSeparatorIndex = 18;

    // The hexadecimal digits in each half.
    private const int DigitsPerHalf = 16;

    // The hexadecimal digits the writers use.
    private const string LowerHexDigits = "0123456789abcdef";

    // Canonical bytes 0-7 and 8-15, each read big-endian, so comparing the two halves as unsigned integers compares
    // the bytes as unsigned values from the first.
    private readonly ulong _high;
    private readonly ulong _low;

    private AssetId(ulong high, ulong low)
    {
        _high = high;
        _low = low;
    }

    /// <summary><see langword="true"/> for the all-zero id, <c>default(AssetId)</c>, which names no asset.</summary>
    public bool IsNone => (_high | _low) == 0;

    /// <summary>Creates a new random id: a version 4 GUID (122 random bits from the operating system's generator).</summary>
    /// <returns>A new id. It is never <see cref="IsNone"/>, because its version and variant bits are set.</returns>
    public static AssetId NewId() => FromGuid(Guid.NewGuid());

    /// <summary>Creates the id with the value of a <see cref="Guid"/>.</summary>
    /// <param name="value">The GUID. <see cref="Guid.Empty"/> gives <c>default(AssetId)</c>.</param>
    /// <returns>The id whose <see cref="ToGuid"/> returns <paramref name="value"/>.</returns>
    public static AssetId FromGuid(Guid value)
    {
        Span<byte> bytes = stackalloc byte[ByteCount];

        // Can't fail: the destination holds the 16 bytes a GUID writes.
        _ = value.TryWriteBytes(bytes, bigEndian: true, out _);
        return ReadBytes(bytes);
    }

    /// <summary>Parses an id from its text form.</summary>
    /// <param name="text">
    /// The text: exactly 36 characters, hyphens at indices 8, 13, 18 and 23 and an ASCII hexadecimal digit (<c>0</c>-<c>9</c>,
    /// <c>a</c>-<c>f</c>, <c>A</c>-<c>F</c>) everywhere else, not all zero.
    /// </param>
    /// <returns>The id. It equals <c>FromGuid(Guid.ParseExact(text, "D"))</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">
    /// <paramref name="text"/> isn't that shape: for example it has braces, whitespace anywhere, another
    /// <see cref="Guid"/> format, a non-ASCII digit, or it is the all-zero id.
    /// </exception>
    /// <remarks>Allocates only the exception.</remarks>
    public static AssetId Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryParse(text, out AssetId id))
        {
            throw new FormatException(
                "An asset id is 36 characters: hexadecimal digits with hyphens at indices 8, 13, 18 and 23, not all zero.");
        }

        return id;
    }

    /// <summary>Parses an id from its text form, or reports that the text isn't one.</summary>
    /// <param name="text">The text, in the shape <see cref="Parse"/> accepts.</param>
    /// <param name="id">
    /// Receives the id when this returns <see langword="true"/>, and <c>default(AssetId)</c> otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="text"/> is an id's text form in either letter case; <see langword="false"/>
    /// for any other text, the all-zero id included.
    /// </returns>
    /// <remarks>Allocates nothing.</remarks>
    public static bool TryParse(ReadOnlySpan<char> text, out AssetId id)
    {
        id = default;
        if (text.Length != TextLength)
        {
            return false;
        }

        ulong high = 0;
        ulong low = 0;
        for (int i = 0; i < TextLength; i++)
        {
            char c = text[i];
            if (IsHyphenIndex(i))
            {
                if (c != '-')
                {
                    return false;
                }

                continue;
            }

            int digit = HexDigitValue(c);
            if (digit < 0)
            {
                return false;
            }

            if (i < HalfSeparatorIndex)
            {
                high = (high << 4) | (uint)digit;
            }
            else
            {
                low = (low << 4) | (uint)digit;
            }
        }

        if ((high | low) == 0)
        {
            return false;
        }

        id = new AssetId(high, low);
        return true;
    }

    /// <summary>Reads an id from its 16 canonical bytes (the order of its text form).</summary>
    /// <param name="source">The bytes. The first 16 are read; any after them are ignored.</param>
    /// <returns>The id. Sixteen zero bytes give <c>default(AssetId)</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is shorter than 16 bytes.</exception>
    public static AssetId ReadBytes(ReadOnlySpan<byte> source)
    {
        if (source.Length < ByteCount)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"An asset id needs {ByteCount} bytes, but the source has {source.Length}."),
                nameof(source));
        }

        return new AssetId(
            BinaryPrimitives.ReadUInt64BigEndian(source),
            BinaryPrimitives.ReadUInt64BigEndian(source[8..]));
    }

    /// <summary>Writes the id's 16 canonical bytes (the order of its text form).</summary>
    /// <param name="destination">
    /// Receives the bytes in its first 16 elements; any after them are left unchanged.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> is shorter than 16 bytes. Nothing is written.
    /// </exception>
    public void WriteBytes(Span<byte> destination)
    {
        if (destination.Length < ByteCount)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"An asset id needs {ByteCount} bytes, but the destination has {destination.Length}."),
                nameof(destination));
        }

        BinaryPrimitives.WriteUInt64BigEndian(destination, _high);
        BinaryPrimitives.WriteUInt64BigEndian(destination[8..], _low);
    }

    /// <summary>Returns the id as a <see cref="Guid"/>.</summary>
    /// <returns>The GUID with the same value. <c>default(AssetId)</c> gives <see cref="Guid.Empty"/>.</returns>
    public Guid ToGuid()
    {
        Span<byte> bytes = stackalloc byte[ByteCount];
        WriteBytes(bytes);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>
    /// Compares two ids by their canonical bytes as unsigned values from the first, which is the ordinal order of their
    /// text forms.
    /// </summary>
    /// <param name="other">The id to compare with.</param>
    /// <returns>A negative value, zero or a positive value when this id sorts before, with or after <paramref name="other"/>.</returns>
    public int CompareTo(AssetId other) => _high != other._high
        ? _high.CompareTo(other._high)
        : _low.CompareTo(other._low);

    /// <summary>Compares two ids for equality.</summary>
    /// <param name="other">The id to compare with.</param>
    /// <returns><see langword="true"/> if both have the same 128-bit value.</returns>
    public bool Equals(AssetId other) => _high == other._high && _low == other._low;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AssetId other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_high, _low);

    /// <summary>
    /// Returns the text form: 36 characters, lower-case hexadecimal with hyphens (<see cref="Guid"/> format <c>D</c>),
    /// for example <c>0f8fad5b-d9cb-469f-a165-70867728950e</c>.
    /// </summary>
    /// <returns>The text form. Allocates.</returns>
    public override string ToString() => ToGuid().ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Returns the text form, as <see cref="ToString()"/> does.</summary>
    /// <param name="format">
    /// <see langword="null"/>, empty or <c>D</c> (matched exactly, so <c>d</c> is rejected).
    /// </param>
    /// <param name="formatProvider">Ignored.</param>
    /// <returns>The text form, lower case. Allocates.</returns>
    /// <exception cref="FormatException"><paramref name="format"/> is anything else.</exception>
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        ThrowIfInvalidFormat(format);
        return ToString();
    }

    /// <summary>Writes the text form, lower case, as UTF-16 characters.</summary>
    /// <param name="destination">Receives the 36 characters in its first 36 elements; any after them are left unchanged.</param>
    /// <param name="charsWritten">Receives 36 when this returns <see langword="true"/>, and 0 otherwise.</param>
    /// <param name="format">Empty or <c>D</c> (matched exactly, so <c>d</c> is rejected).</param>
    /// <param name="provider">Ignored.</param>
    /// <returns>
    /// <see langword="true"/> if the text was written; <see langword="false"/>, with nothing written, if
    /// <paramref name="destination"/> is shorter than 36 characters.
    /// </returns>
    /// <exception cref="FormatException">
    /// <paramref name="format"/> is anything else. The format is checked before the destination's length.
    /// </exception>
    /// <remarks>Allocates nothing, except the exception.</remarks>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ThrowIfInvalidFormat(format);
        if (destination.Length < TextLength)
        {
            charsWritten = 0;
            return false;
        }

        WriteText(destination);
        charsWritten = TextLength;
        return true;
    }

    /// <summary>Writes the text form, lower case, as UTF-8 (which for these characters is ASCII).</summary>
    /// <param name="utf8Destination">Receives the 36 bytes in its first 36 elements; any after them are left unchanged.</param>
    /// <param name="bytesWritten">Receives 36 when this returns <see langword="true"/>, and 0 otherwise.</param>
    /// <param name="format">Empty or <c>D</c> (matched exactly, so <c>d</c> is rejected).</param>
    /// <param name="provider">Ignored.</param>
    /// <returns>
    /// <see langword="true"/> if the text was written; <see langword="false"/>, with nothing written, if
    /// <paramref name="utf8Destination"/> is shorter than 36 bytes.
    /// </returns>
    /// <exception cref="FormatException">
    /// <paramref name="format"/> is anything else. The format is checked before the destination's length.
    /// </exception>
    /// <remarks>Allocates nothing, except the exception.</remarks>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        ThrowIfInvalidFormat(format);
        if (utf8Destination.Length < TextLength)
        {
            bytesWritten = 0;
            return false;
        }

        WriteText(utf8Destination);
        bytesWritten = TextLength;
        return true;
    }

    /// <summary>Compares two ids for equality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> if both are equal.</returns>
    public static bool operator ==(AssetId left, AssetId right) => left.Equals(right);

    /// <summary>Compares two ids for inequality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(AssetId left, AssetId right) => !left.Equals(right);

    /// <summary>Returns whether <paramref name="left"/> sorts before <paramref name="right"/> (<see cref="CompareTo"/>).</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> sorts first.</returns>
    public static bool operator <(AssetId left, AssetId right) => left.CompareTo(right) < 0;

    /// <summary>Returns whether <paramref name="left"/> sorts before or equals <paramref name="right"/> (<see cref="CompareTo"/>).</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> unless <paramref name="left"/> sorts after <paramref name="right"/>.</returns>
    public static bool operator <=(AssetId left, AssetId right) => left.CompareTo(right) <= 0;

    /// <summary>Returns whether <paramref name="left"/> sorts after <paramref name="right"/> (<see cref="CompareTo"/>).</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> if <paramref name="left"/> sorts last.</returns>
    public static bool operator >(AssetId left, AssetId right) => left.CompareTo(right) > 0;

    /// <summary>Returns whether <paramref name="left"/> sorts after or equals <paramref name="right"/> (<see cref="CompareTo"/>).</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> unless <paramref name="left"/> sorts before <paramref name="right"/>.</returns>
    public static bool operator >=(AssetId left, AssetId right) => left.CompareTo(right) >= 0;

    private static bool IsHyphenIndex(int index) => index is 8 or 13 or 18 or 23;

    // The value of an ASCII hexadecimal digit in either case, or -1 for any other character.
    private static int HexDigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    private static void ThrowIfInvalidFormat(ReadOnlySpan<char> format)
    {
        if (!format.IsEmpty && format is not "D")
        {
            throw new FormatException(
                string.Create(CultureInfo.InvariantCulture, $"An asset id's format is null, empty or \"D\", but this one is \"{format}\"."));
        }
    }

    // Writes the 36 characters of the text form, lower case, into a destination of at least 36 UTF-16 characters or
    // UTF-8 bytes (every character is ASCII, so it fits either unit).
    private void WriteText<TUnit>(Span<TUnit> destination)
        where TUnit : IBinaryInteger<TUnit>
    {
        int digit = 0;
        for (int i = 0; i < TextLength; i++)
        {
            if (IsHyphenIndex(i))
            {
                destination[i] = TUnit.CreateTruncating('-');
                continue;
            }

            // Each half's first digit is its highest nibble.
            ulong half = digit < DigitsPerHalf ? _high : _low;
            int shift = 4 * (DigitsPerHalf - 1 - (digit % DigitsPerHalf));
            destination[i] = TUnit.CreateTruncating(LowerHexDigits[(int)((half >> shift) & 0xF)]);
            digit++;
        }
    }
}
