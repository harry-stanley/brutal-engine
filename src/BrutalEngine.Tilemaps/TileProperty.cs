using System;
using System.Globalization;
using BrutalEngine.Assets;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// One typed custom property of a map, tileset, tile, layer, object or level: a name and a value of one of the nine
/// <see cref="TilePropertyType"/> types (docs/design/tilemaps.md section 8).
/// </summary>
/// <remarks>
/// <para>
/// Read the value with the getter of the property's <see cref="Type"/>. Every other getter throws
/// <see cref="InvalidOperationException"/>, naming the property and both types.
/// </para>
/// <para>
/// <c>default(TileProperty)</c> has an empty <see cref="Name"/> and is a <see cref="TilePropertyType.Bool"/> property
/// whose value is <see langword="false"/>.
/// </para>
/// <para>
/// The tilemap loader makes properties; a game finds them by name through <see cref="TileProperties"/>. A plain value:
/// immutable and safe to use from any thread. No member allocates; only a getter's exception for another type does.
/// </para>
/// </remarks>
public readonly struct TileProperty
{
    private readonly string? _name;

    // The String value; null for every other type.
    private readonly string? _text;

    // The File value; none for every other type.
    private readonly AssetId _file;

    // Bool: 0 or 1. Int, Color, Object: the value. Float: its IEEE 754 bits. Point: X in bits 0-31, Y in bits 32-63.
    // Tile: the cell's raw value. 0 for String and File.
    private readonly long _bits;

    private readonly TilePropertyType _type;

    private TileProperty(string name, TilePropertyType type, long bits, string? text, AssetId file)
    {
        ArgumentNullException.ThrowIfNull(name);
        _name = name;
        _type = type;
        _bits = bits;
        _text = text;
        _file = file;
    }

    /// <summary>Gets the property's name, as its source gives it. Several properties may share one (an array field).</summary>
    /// <value>The name; the empty string for <c>default(TileProperty)</c>.</value>
    public string Name => _name ?? string.Empty;

    /// <summary>Gets the type of the property's value, which says which getter reads it.</summary>
    /// <value>One of the nine <see cref="TilePropertyType"/> values; <see cref="TilePropertyType.Bool"/> by default.</value>
    public TilePropertyType Type => _type;

    /// <summary>Reads a <see cref="TilePropertyType.Bool"/> value.</summary>
    /// <returns>The value; <see langword="false"/> for <c>default(TileProperty)</c>.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public bool GetBool()
    {
        Require(TilePropertyType.Bool);
        return _bits != 0;
    }

    /// <summary>Reads a <see cref="TilePropertyType.Int"/> value.</summary>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public int GetInt()
    {
        Require(TilePropertyType.Int);
        return (int)_bits;
    }

    /// <summary>Reads a <see cref="TilePropertyType.Float"/> value.</summary>
    /// <returns>The value, finite when the loader made it.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public double GetFloat()
    {
        Require(TilePropertyType.Float);
        return BitConverter.Int64BitsToDouble(_bits);
    }

    /// <summary>Reads a <see cref="TilePropertyType.String"/> value.</summary>
    /// <returns>The text, decoded when the asset loaded; never <see langword="null"/>.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public string GetString()
    {
        Require(TilePropertyType.String);
        return _text!;
    }

    /// <summary>Reads a <see cref="TilePropertyType.Color"/> value.</summary>
    /// <returns>The colour as <c>0xRRGGBBAA</c>: red in the top byte, alpha in the bottom one.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public uint GetColor()
    {
        Require(TilePropertyType.Color);
        return (uint)_bits;
    }

    /// <summary>Reads a <see cref="TilePropertyType.File"/> value.</summary>
    /// <returns>
    /// The id of the asset the file was imported as; an id whose <see cref="AssetId.IsNone"/> is
    /// <see langword="true"/> for a file that isn't an asset.
    /// </returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public AssetId GetFile()
    {
        Require(TilePropertyType.File);
        return _file;
    }

    /// <summary>Reads a <see cref="TilePropertyType.Object"/> value: a reference to an object of the same asset.</summary>
    /// <returns>The index of the object in the asset's objects; -1 when the property refers to no object.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public int GetObject()
    {
        Require(TilePropertyType.Object);
        return (int)_bits;
    }

    /// <summary>Reads a <see cref="TilePropertyType.Point"/> value, an LDtk point.</summary>
    /// <returns>The point's cell.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public TileCoord GetPoint()
    {
        Require(TilePropertyType.Point);
        return new TileCoord((int)_bits, (int)(_bits >> 32));
    }

    /// <summary>Reads a <see cref="TilePropertyType.Tile"/> value, an LDtk tile field.</summary>
    /// <returns>The tile cell.</returns>
    /// <exception cref="InvalidOperationException">The property has another type.</exception>
    public TileCell GetTile()
    {
        Require(TilePropertyType.Tile);
        return TileCell.FromRawValue((uint)_bits);
    }

    // The factories below are for the loader and the tests. Each throws ArgumentNullException for a null name.
    internal static TileProperty FromBool(string name, bool value) =>
        new(name, TilePropertyType.Bool, value ? 1 : 0, null, default);

    internal static TileProperty FromInt(string name, int value) =>
        new(name, TilePropertyType.Int, value, null, default);

    internal static TileProperty FromFloat(string name, double value) =>
        new(name, TilePropertyType.Float, BitConverter.DoubleToInt64Bits(value), null, default);

    // ArgumentNullException for a null value too.
    internal static TileProperty FromString(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new TileProperty(name, TilePropertyType.String, 0, value, default);
    }

    internal static TileProperty FromColor(string name, uint value) =>
        new(name, TilePropertyType.Color, value, null, default);

    // A none id: a file that isn't an asset.
    internal static TileProperty FromFile(string name, AssetId value) =>
        new(name, TilePropertyType.File, 0, null, value);

    // -1: no object. ArgumentOutOfRangeException below -1.
    internal static TileProperty FromObject(string name, int index)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(index, -1);
        return new TileProperty(name, TilePropertyType.Object, index, null, default);
    }

    // X goes through uint, so a negative X doesn't sign-extend into Y's bits.
    internal static TileProperty FromPoint(string name, TileCoord value) =>
        new(name, TilePropertyType.Point, (uint)value.X | ((long)value.Y << 32), null, default);

    internal static TileProperty FromTile(string name, TileCell value) =>
        new(name, TilePropertyType.Tile, value.RawValue, null, default);

    private void Require(TilePropertyType requested)
    {
        if (_type != requested)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"The tile property '{Name}' is a {_type} property, so it can't be read as a {requested} property."));
        }
    }
}
