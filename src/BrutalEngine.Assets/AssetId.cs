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
/// </para>
/// <para>
/// <c>default(AssetId)</c>, the all-zero id, is "no asset" (<see cref="IsNone"/>).
/// </para>
/// <para>This type is immutable and thread-safe. No member allocates, except <see cref="ToString"/>.</para>
/// </remarks>
public readonly struct AssetId : IEquatable<AssetId>
{
    // The length of an id's canonical bytes.
    private const int ByteCount = 16;

    // Canonical bytes 0-7 and 8-15, each read big-endian.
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
        return new AssetId(BinaryPrimitives.ReadUInt64BigEndian(bytes), BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]));
    }

    /// <summary>Returns the id as a <see cref="Guid"/>.</summary>
    /// <returns>The GUID with the same value. <c>default(AssetId)</c> gives <see cref="Guid.Empty"/>.</returns>
    public Guid ToGuid()
    {
        Span<byte> bytes = stackalloc byte[ByteCount];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, _high);
        BinaryPrimitives.WriteUInt64BigEndian(bytes[8..], _low);
        return new Guid(bytes, bigEndian: true);
    }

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
}
