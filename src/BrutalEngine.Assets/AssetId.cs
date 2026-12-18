using System;
using System.Buffers.Binary;
using System.Globalization;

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
/// <para>This type is immutable and thread-safe. No member allocates, except <see cref="ToString"/>.</para>
/// </remarks>
public readonly struct AssetId : IEquatable<AssetId>, IComparable<AssetId>
{
    // The length of an id's canonical bytes.
    private const int ByteCount = 16;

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
}
