using System;
using System.Globalization;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// One stored cell of a tiles layer: which tile it shows and how that tile is flipped, packed into 4 bytes
/// (docs/design/tilemaps.md sections 1 and 7).
/// </summary>
/// <remarks>
/// <para>
/// The cell's only field is its cooked encoding, <see cref="RawValue"/>. <c>0</c> is the empty cell; any other value
/// holds the local tile id in bits 0-15, the tileset index plus 1 (1 to 256) in bits 16-24,
/// <see cref="TileTransform.FlipX"/> in bit 25, <see cref="TileTransform.FlipY"/> in bit 26 and
/// <see cref="TileTransform.Diagonal"/> in bit 27. Bits 28-31 are always 0; bit 28 is reserved for Tiled's hexagonal
/// 120-degree rotation (docs/design/tilemaps.md section 10).
/// </para>
/// <para>
/// <c>default(TileCell)</c> is <see cref="Empty"/>. A plain value: immutable and safe to use from any thread. No member
/// allocates, except <see cref="ToString"/>.
/// </para>
/// </remarks>
public readonly struct TileCell : IEquatable<TileCell>
{
    private const int TilesetShift = 16;
    private const int TransformShift = 25;
    private const uint TileMask = 0xFFFF;
    private const uint TilesetFieldMask = 0x1FF;
    private const uint TransformMask = 0x7;
    private const uint ReservedBits = 0xF000_0000;
    private const uint MaxTilesetField = 256;

    private readonly uint _value;

    /// <summary>Creates a cell that shows a tile of one of the map's tilesets.</summary>
    /// <param name="tileset">The index of the tileset in the map's tilesets, 0 to 255.</param>
    /// <param name="tile">The tile's local id in that tileset, 0 to 65,535.</param>
    /// <param name="transform">
    /// How the tile is flipped: any combination of the three <see cref="TileTransform"/> flags.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="tileset"/> is outside 0 to 255, <paramref name="tile"/> is outside 0 to 65,535, or
    /// <paramref name="transform"/> is above 7 (a bit that isn't one of the three flags). The exception names the
    /// parameter.
    /// </exception>
    public TileCell(int tileset, int tile, TileTransform transform = TileTransform.None)
    {
        // The uint casts send negative values above the limits too, so one comparison checks each range.
        if ((uint)tileset > MaxTilesetField - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(tileset), tileset, "A tileset index must be 0 to 255.");
        }

        if ((uint)tile > TileMask)
        {
            throw new ArgumentOutOfRangeException(nameof(tile), tile, "A local tile id must be 0 to 65,535.");
        }

        if ((uint)transform > TransformMask)
        {
            throw new ArgumentOutOfRangeException(
                nameof(transform),
                transform,
                "A tile transform must combine only FlipX, FlipY and Diagonal (0 to 7).");
        }

        // The tileset is stored plus 1, so that tileset 0, tile 0 with no flip isn't the empty cell's 0.
        _value = (uint)tile | ((uint)(tileset + 1) << TilesetShift) | ((uint)transform << TransformShift);
    }

    private TileCell(uint value) => _value = value;

    /// <summary>Gets the empty cell, which shows no tile. It equals <c>default(TileCell)</c>.</summary>
    public static TileCell Empty => default;

    /// <summary>Gets whether the cell shows no tile.</summary>
    /// <value><see langword="true"/> exactly when <see cref="RawValue"/> is 0.</value>
    public bool IsEmpty => _value == 0;

    /// <summary>Gets the index of the cell's tileset in the map's tilesets.</summary>
    /// <value>0 to 255, or -1 for an empty cell.</value>
    public int Tileset => IsEmpty ? -1 : (int)((_value >> TilesetShift) & TilesetFieldMask) - 1;

    /// <summary>Gets the tile's local id in its tileset.</summary>
    /// <value>0 to 65,535, or -1 for an empty cell.</value>
    public int Tile => IsEmpty ? -1 : (int)(_value & TileMask);

    /// <summary>Gets how the tile is flipped.</summary>
    /// <value>
    /// A combination of the three <see cref="TileTransform"/> flags; <see cref="TileTransform.None"/> for an empty
    /// cell.
    /// </value>
    public TileTransform Transform => (TileTransform)((_value >> TransformShift) & TransformMask);

    /// <summary>
    /// Gets the cell's encoding, as the cooked tilemap format stores it (docs/design/tilemaps.md section 7).
    /// </summary>
    /// <value>
    /// 0 for an empty cell; otherwise the bit layout in the type's remarks. Restore a cell with
    /// <see cref="FromRawValue"/>.
    /// </value>
    public uint RawValue => _value;

    /// <summary>Restores a cell from its cooked encoding, as <see cref="RawValue"/> gives it.</summary>
    /// <param name="value">The encoded cell. 0 gives <see cref="Empty"/>.</param>
    /// <returns>The cell whose <see cref="RawValue"/> is <paramref name="value"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="value"/> isn't a valid encoding: one of the reserved bits 28-31 is set, the tileset field
    /// (bits 16-24) is 257 to 511, or the value is non-zero with a tileset field of 0 (only 0 itself is empty).
    /// </exception>
    public static TileCell FromRawValue(uint value)
    {
        if (value == 0)
        {
            return Empty;
        }

        if ((value & ReservedBits) != 0)
        {
            throw InvalidRawValue(value, "sets one of bits 28-31, which are reserved and must be 0.");
        }

        uint tilesetField = (value >> TilesetShift) & TilesetFieldMask;
        if (tilesetField == 0)
        {
            throw InvalidRawValue(value, "has no tileset in bits 16-24; only 0 means empty.");
        }

        if (tilesetField > MaxTilesetField)
        {
            throw InvalidRawValue(
                value,
                "has a tileset field (bits 16-24) above 256; the tileset index plus 1 is at most 256.");
        }

        return new TileCell(value);
    }

    /// <summary>Compares two cells by their encoding: the same tileset, tile and transform, or both empty.</summary>
    /// <param name="other">The cell to compare with.</param>
    /// <returns><see langword="true"/> when both cells have the same <see cref="RawValue"/>.</returns>
    public bool Equals(TileCell other) => _value == other._value;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is TileCell other && Equals(other);

    /// <summary>Returns a hash of the cell's encoding.</summary>
    /// <returns>The <see cref="RawValue"/> as an <see cref="int"/>, so different cells never share a hash.</returns>
    public override int GetHashCode() => _value.GetHashCode();

    /// <summary>
    /// Returns <c>TileCell(empty)</c>, or the tileset index, the tile id and the transform flags, for example
    /// <c>TileCell(tileset 2, tile 17, FlipX, Diagonal)</c>, with <c>None</c> when no flag is set.
    /// </summary>
    /// <returns>A diagnostic string, formatted with the invariant culture. Allocates.</returns>
    public override string ToString() => IsEmpty
        ? "TileCell(empty)"
        : string.Create(
            CultureInfo.InvariantCulture,
            $"TileCell(tileset {Tileset}, tile {Tile}, {TransformText(Transform)})");

    /// <summary>Compares two cells for equality (the same <see cref="RawValue"/>).</summary>
    /// <param name="left">The first cell.</param>
    /// <param name="right">The second cell.</param>
    /// <returns><see langword="true"/> if both are equal.</returns>
    public static bool operator ==(TileCell left, TileCell right) => left.Equals(right);

    /// <summary>Compares two cells for inequality.</summary>
    /// <param name="left">The first cell.</param>
    /// <param name="right">The second cell.</param>
    /// <returns><see langword="true"/> if they differ.</returns>
    public static bool operator !=(TileCell left, TileCell right) => !left.Equals(right);

    private static ArgumentException InvalidRawValue(uint value, string reason) =>
        new(string.Create(CultureInfo.InvariantCulture, $"Tile cell 0x{value:X8} {reason}"), nameof(value));

    // The flags in the form Enum.ToString gives them, without its reflection; the constructor and FromRawValue keep
    // the transform within 0 to 7.
    private static string TransformText(TileTransform transform) => transform switch
    {
        TileTransform.None => "None",
        TileTransform.FlipX => "FlipX",
        TileTransform.FlipY => "FlipY",
        TileTransform.FlipX | TileTransform.FlipY => "FlipX, FlipY",
        TileTransform.Diagonal => "Diagonal",
        TileTransform.FlipX | TileTransform.Diagonal => "FlipX, Diagonal",
        TileTransform.FlipY | TileTransform.Diagonal => "FlipY, Diagonal",
        _ => "FlipX, FlipY, Diagonal",
    };
}
