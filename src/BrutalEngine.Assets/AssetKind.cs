using System;
using System.Globalization;

namespace BrutalEngine.Assets;

/// <summary>
/// What a cooked asset is: a four-character code such as <c>TXTR</c> for a texture, which picks the loader that reads
/// the asset's payload.
/// </summary>
/// <remarks>
/// <para>
/// A code is exactly four characters, each an ASCII letter or digit (<c>A</c>-<c>Z</c>, <c>a</c>-<c>z</c>,
/// <c>0</c>-<c>9</c>), and letter case matters. <see cref="Value"/> holds the four ASCII bytes in code order as a
/// little-endian 32-bit value, so a hex dump of a pack shows the code as text: <c>BLOB</c> is the bytes
/// <c>42 4C 4F 42</c>, value <c>0x424F4C42</c>.
/// </para>
/// <para>
/// Engine kinds are four upper-case letters or digits; Assets declares <see cref="Texture"/>, <see cref="Bytes"/>,
/// <see cref="AudioClip"/> and <see cref="AudioStream"/>, and each module that registers a loader declares its own.
/// A kind a game defines must contain at least one lower-case letter, so it never collides with an engine kind.
/// </para>
/// <para>
/// <c>default(AssetKind)</c>, value 0, is no kind (<see cref="IsDefault"/>). Every other instance comes from
/// <see cref="FromCode"/>, <see cref="TryFromCode"/>, <see cref="FromValue"/> or the engine kinds, and holds a valid
/// code.
/// </para>
/// <para>This type is immutable and thread-safe. No member allocates, except <see cref="ToString"/> and the exceptions
/// <see cref="FromCode"/> and <see cref="FromValue"/> throw.</para>
/// </remarks>
public readonly struct AssetKind : IEquatable<AssetKind>
{
    // The number of characters in a code, and of bytes in a value.
    private const int CodeLength = 4;

    private AssetKind(uint value) => Value = value;

    /// <summary>
    /// The code's four ASCII bytes as a little-endian 32-bit value: the first character is the lowest byte. 0 for
    /// <c>default(AssetKind)</c>.
    /// </summary>
    public uint Value { get; }

    /// <summary><see langword="true"/> for <c>default(AssetKind)</c>, value 0, which names no kind.</summary>
    public bool IsDefault => Value == 0;

    // The engine kinds are created on each read, not held in static fields (the static-state rule). Each value is
    // its code's ASCII bytes, first character lowest.

    /// <summary>The engine's texture kind, code <c>TXTR</c>.</summary>
    public static AssetKind Texture => new(0x52545854);

    /// <summary>The engine's raw bytes kind, code <c>BLOB</c>.</summary>
    public static AssetKind Bytes => new(0x424F4C42);

    /// <summary>The engine's audio clip kind (decoded whole before it plays), code <c>ACLP</c>.</summary>
    public static AssetKind AudioClip => new(0x504C4341);

    /// <summary>The engine's audio stream kind (decoded while it plays), code <c>ASTM</c>.</summary>
    public static AssetKind AudioStream => new(0x4D545341);

    /// <summary>Creates the kind with a four-character code.</summary>
    /// <param name="code">The code: exactly four characters, each <c>A</c>-<c>Z</c>, <c>a</c>-<c>z</c> or <c>0</c>-<c>9</c>.</param>
    /// <returns>The kind whose <see cref="ToString"/> returns <paramref name="code"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="code"/> isn't four characters long, or one of its characters isn't an ASCII letter or digit.
    /// </exception>
    public static AssetKind FromCode(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code.Length != CodeLength)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"An asset kind code is {CodeLength} characters long, but this one has {code.Length} characters."),
                nameof(code));
        }

        int invalid = FirstInvalidCharacter(code);
        if (invalid >= 0)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"An asset kind code is {CodeLength} ASCII letters or digits, but character {invalid} is U+{(int)code[invalid]:X4}."),
                nameof(code));
        }

        return new AssetKind(Pack(code));
    }

    /// <summary>Creates the kind with a four-character code, or reports that the code isn't valid.</summary>
    /// <param name="code">The code: exactly four characters, each <c>A</c>-<c>Z</c>, <c>a</c>-<c>z</c> or <c>0</c>-<c>9</c>.</param>
    /// <param name="kind">
    /// Receives the kind when this returns <see langword="true"/>, and <c>default(AssetKind)</c> otherwise.
    /// </param>
    /// <returns><see langword="true"/> if <paramref name="code"/> is a valid code.</returns>
    public static bool TryFromCode(ReadOnlySpan<char> code, out AssetKind kind)
    {
        if (code.Length != CodeLength || FirstInvalidCharacter(code) >= 0)
        {
            kind = default;
            return false;
        }

        kind = new AssetKind(Pack(code));
        return true;
    }

    /// <summary>Creates the kind with a value read from cooked data.</summary>
    /// <param name="value">The code's four ASCII bytes as a little-endian 32-bit value (<see cref="Value"/>).</param>
    /// <returns>The kind whose <see cref="Value"/> is <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentException">
    /// One of the four bytes of <paramref name="value"/> isn't an ASCII letter or digit, so 0 is rejected too.
    /// </exception>
    public static AssetKind FromValue(uint value)
    {
        for (int i = 0; i < CodeLength; i++)
        {
            uint b = (value >> (8 * i)) & 0xFF;
            if (!IsCodeCharacter(b))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"An asset kind value is {CodeLength} ASCII letters or digits, but byte {i} of 0x{value:X8} is 0x{b:X2}."),
                    nameof(value));
            }
        }

        return new AssetKind(value);
    }

    /// <summary>Compares two kinds for equality.</summary>
    /// <param name="other">The kind to compare with.</param>
    /// <returns><see langword="true"/> if both have the same <see cref="Value"/>.</returns>
    public bool Equals(AssetKind other) => Value == other.Value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is AssetKind other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => Value.GetHashCode();

    /// <summary>Returns the code, for example <c>TXTR</c>, or <c>none</c> for <c>default(AssetKind)</c>.</summary>
    /// <returns>The code. Allocates.</returns>
    public override string ToString() => IsDefault
        ? "none"
        : string.Create(CodeLength, Value, static (chars, value) =>
        {
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = (char)((value >> (8 * i)) & 0xFF);
            }
        });

    /// <summary>Compares two kinds for equality.</summary>
    /// <param name="left">The first kind.</param>
    /// <param name="right">The second kind.</param>
    /// <returns><see langword="true"/> if both are equal.</returns>
    public static bool operator ==(AssetKind left, AssetKind right) => left.Equals(right);

    /// <summary>Compares two kinds for inequality.</summary>
    /// <param name="left">The first kind.</param>
    /// <param name="right">The second kind.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(AssetKind left, AssetKind right) => !left.Equals(right);

    // Whether a character, or a byte of a value, may appear in a code: A-Z, a-z or 0-9.
    private static bool IsCodeCharacter(uint c) =>
        (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    // The index of the first character of the code that isn't a code character, or -1 when there is none.
    private static int FirstInvalidCharacter(ReadOnlySpan<char> code)
    {
        for (int i = 0; i < code.Length; i++)
        {
            if (!IsCodeCharacter(code[i]))
            {
                return i;
            }
        }

        return -1;
    }

    // The value of a valid four-character code: its ASCII bytes, first character lowest. Every code character is
    // below 0x80, so each fits its byte.
    private static uint Pack(ReadOnlySpan<char> code) =>
        code[0] | ((uint)code[1] << 8) | ((uint)code[2] << 16) | ((uint)code[3] << 24);
}
