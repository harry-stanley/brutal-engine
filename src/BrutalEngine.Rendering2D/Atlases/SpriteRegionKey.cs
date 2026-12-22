using System;
using System.Globalization;
using System.Text;

namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>
/// Names a sprite region by a 32-bit hash of its name (docs/design/rendering2d.md, section 5, "Region keys"). A key
/// comes from the name alone, not from the region's index or place in a page, so it still names the region after the
/// atlas is packed again.
/// </summary>
/// <remarks>
/// <para>
/// Equality compares <see cref="Value"/>. Two different names can have the same key: this type can't tell them apart.
/// <c>default(SpriteRegionKey)</c> has <see cref="Value"/> 0, which isn't reserved: a name can hash to it.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread, and none allocates except
/// <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct SpriteRegionKey : IEquatable<SpriteRegionKey>
{
    // 32-bit FNV-1a (Fowler, Noll and Vo; IETF draft-eastlake-fnv).
    private const uint OffsetBasis = 2_166_136_261;
    private const uint Prime = 16_777_619;

    // The most bytes one Unicode scalar value takes in UTF-8.
    private const int MaxScalarBytes = 4;

    private readonly uint _value;

    /// <summary>Creates the key with the given value, for example one read from a file.</summary>
    /// <param name="value">The hash that <see cref="FromName"/> gives for the region's name. Any value is accepted.</param>
    public SpriteRegionKey(uint value) => _value = value;

    /// <summary>Gets the key's value.</summary>
    /// <value>The hash of the region's name; 0 for <c>default(SpriteRegionKey)</c>.</value>
    public uint Value => _value;

    /// <summary>Computes the key of a region's name.</summary>
    /// <param name="name">The name, of any length. Case matters.</param>
    /// <returns>
    /// The 32-bit FNV-1a hash (offset basis 2166136261, prime 16777619) of the name's UTF-8 bytes, so
    /// <c>0x811C9DC5</c>, the offset basis, for an empty name. A lone surrogate, which has no UTF-8 form, is hashed as
    /// U+FFFD, the replacement character .NET's encoders write for it.
    /// </returns>
    /// <remarks>Never throws, and allocates nothing whatever the name's length.</remarks>
    public static SpriteRegionKey FromName(ReadOnlySpan<char> name)
    {
        uint hash = OffsetBasis;
        Span<byte> utf8 = stackalloc byte[MaxScalarBytes];

        // The enumeration gives U+FFFD for each lone surrogate, and every scalar value fits the buffer.
        foreach (Rune scalar in name.EnumerateRunes())
        {
            int length = scalar.EncodeToUtf8(utf8);
            foreach (byte value in utf8[..length])
            {
                hash = unchecked((hash ^ value) * Prime);
            }
        }

        return new SpriteRegionKey(hash);
    }

    /// <summary>Compares two keys by value.</summary>
    /// <param name="other">The key to compare with.</param>
    /// <returns><see langword="true"/> when both have the same <see cref="Value"/>.</returns>
    public bool Equals(SpriteRegionKey other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SpriteRegionKey other && Equals(other);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(SpriteRegionKey)"/>.</summary>
    /// <returns>The key's <see cref="Value"/>, reinterpreted as an <see cref="int"/>.</returns>
    public override int GetHashCode() => unchecked((int)_value);

    /// <summary>
    /// Returns <c>SpriteRegionKey(0xvalue)</c> with eight upper-case hexadecimal digits, for example
    /// <c>SpriteRegionKey(0x1B3B5C59)</c>, whatever the culture.
    /// </summary>
    /// <returns>A diagnostic string. Allocates.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"SpriteRegionKey(0x{_value:X8})");

    /// <summary>Compares two keys for equality.</summary>
    /// <param name="left">The first key.</param>
    /// <param name="right">The second key.</param>
    /// <returns><see langword="true"/> when both have the same <see cref="Value"/>.</returns>
    public static bool operator ==(SpriteRegionKey left, SpriteRegionKey right) => left.Equals(right);

    /// <summary>Compares two keys for inequality.</summary>
    /// <param name="left">The first key.</param>
    /// <param name="right">The second key.</param>
    /// <returns><see langword="true"/> when their <see cref="Value"/>s differ.</returns>
    public static bool operator !=(SpriteRegionKey left, SpriteRegionKey right) => !left.Equals(right);
}
