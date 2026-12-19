using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// The type of a <see cref="TileProperty"/>'s value, which says which of its getters reads it
/// (docs/design/tilemaps.md sections 1 and 8).
/// </summary>
/// <remarks>
/// <para>
/// The first seven are the property types the asset pipeline imports from Tiled; <see cref="Point"/> and
/// <see cref="Tile"/> are LDtk's point and tile fields. The member values are the cooked format's type byte, part of
/// the public contract, and never change.
/// </para>
/// <para>A plain value: immutable and safe to use from any thread.</para>
/// </remarks>
public enum TilePropertyType
{
    /// <summary>A boolean, read with <see cref="TileProperty.GetBool"/>. The default value.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Tiled's name for the property type, as the design note gives it: it names the value's type.")]
    Bool = 0,

    /// <summary>A 32-bit signed integer, read with <see cref="TileProperty.GetInt"/>.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Tiled's name for the property type, as the design note gives it: it names the value's type.")]
    Int = 1,

    /// <summary>A finite 64-bit floating-point number, read with <see cref="TileProperty.GetFloat"/>.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Tiled's name for the property type, as the design note gives it: it names the value's type.")]
    Float = 2,

    /// <summary>Text, read with <see cref="TileProperty.GetString"/>. LDtk's multi-line and enum fields are strings too.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Tiled's name for the property type, as the design note gives it: it names the value's type.")]
    String = 3,

    /// <summary>A colour as <c>0xRRGGBBAA</c>, read with <see cref="TileProperty.GetColor"/>.</summary>
    Color = 4,

    /// <summary>A file, as the asset id it was imported as, read with <see cref="TileProperty.GetFile"/>.</summary>
    File = 5,

    /// <summary>A reference to an object of the same asset, read with <see cref="TileProperty.GetObject"/>.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "Tiled's name for the property type, as the design note gives it: an object reference.")]
    Object = 6,

    /// <summary>An LDtk point, a cell, read with <see cref="TileProperty.GetPoint"/>.</summary>
    Point = 7,

    /// <summary>An LDtk tile field, a tile cell, read with <see cref="TileProperty.GetTile"/>.</summary>
    Tile = 8,
}
