using System;
using System.Buffers;
using System.Globalization;
using System.Text;
using BrutalEngine.Tilemaps.Internal;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// What a tile layer that code adds to a map is made from: its name, what it holds, the cells it has and how it's drawn
/// (docs/design/tilemaps.md section 3).
/// </summary>
/// <remarks>
/// The options hold any value: setting a member checks nothing. <see cref="Tilemap.AddLayer"/> holds them to the limits
/// given with the members, in the order in which they are declared, and throws for the first mistake: an
/// <see cref="ArgumentException"/> for the name and an <see cref="ArgumentOutOfRangeException"/> for another member. The
/// message names the member, and the layer unless its name is missing. An immutable record, safe to use from any thread;
/// equality compares every member.
/// </remarks>
public sealed record TileLayerOptions
{
    private const int MaxNameLength = 256;

    // The most characters of a layer's name that a message shows.
    private const int MaxShownChars = 64;

    /// <summary>Gets the layer's name, for lookups and messages.</summary>
    /// <value>1 to 256 characters.</value>
    public required string Name { get; init; }

    /// <summary>Gets what the layer holds.</summary>
    /// <value>
    /// <see cref="TileLayerKind.Tiles"/>, the default, or <see cref="TileLayerKind.IntGrid"/>. Not
    /// <see cref="TileLayerKind.Objects"/>, because object layers come from map assets only.
    /// </value>
    public TileLayerKind Kind { get; init; }

    /// <summary>Gets the cells the layer has.</summary>
    /// <value>
    /// A rectangle whose cells are all from -1,048,576 to 1,048,575 on both axes; or an empty one, the default, for a layer
    /// without bounds. The position of an empty rectangle doesn't matter.
    /// </value>
    public TileRect Bounds { get; init; }

    /// <summary>Gets how the layer is drawn.</summary>
    /// <value><see cref="TileLayerStyle.Default"/> unless set. The limits of its members are documented there.</value>
    public TileLayerStyle Style { get; init; } = TileLayerStyle.Default;

    /// <summary>Checks every member, <see cref="Style"/> included.</summary>
    /// <exception cref="ArgumentException"><see cref="Name"/> is <see langword="null"/>, empty or too long.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Another member is outside what its documentation allows.</exception>
    /// <remarks>The exceptions name the parameter <c>options</c>, as the method that takes the options calls it.</remarks>
    internal void Validate()
    {
        const string Parameter = "options";
        if (string.IsNullOrEmpty(Name))
        {
            throw new ArgumentException("TileLayerOptions.Name is null or empty, expected 1 to 256 characters", Parameter);
        }

        if (Name.Length > MaxNameLength)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"layer '{Shown(Name)}': TileLayerOptions.Name has {Name.Length} characters, expected 1 to {MaxNameLength}"),
                Parameter);
        }

        if (Kind is not (TileLayerKind.Tiles or TileLayerKind.IntGrid))
        {
            throw new ArgumentOutOfRangeException(
                Parameter,
                string.Create(CultureInfo.InvariantCulture, $"layer '{Shown(Name)}': TileLayerOptions.Kind is {(int)Kind}, expected 0 (Tiles) or 1 (IntGrid); object layers (2) come from map assets only"));
        }

        if (!CellRange.Contains(Bounds))
        {
            throw new ArgumentOutOfRangeException(
                Parameter,
                string.Create(CultureInfo.InvariantCulture, $"layer '{Shown(Name)}': TileLayerOptions.Bounds is {Bounds.Width} x {Bounds.Height} cells at ({Bounds.X}, {Bounds.Y}), expected cells from {CellRange.Min} to {CellRange.Max}"));
        }

        Style.Validate(Name, Parameter);
    }

    /// <summary>
    /// A layer's name as a message shows it: its first 64 characters, then <c>...</c> if there are more. Written as
    /// <c>\uXXXX</c> are control characters, line and paragraph separators, lone surrogates, and the characters that
    /// embed, override or isolate a text direction. So a long or crafted name can't flood a message or forge a log line.
    /// A surrogate pair that the cut would split is left out whole.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The text to show, without quotes around it. Allocates.</returns>
    internal static string Shown(string name)
    {
        int length = Math.Min(name.Length, MaxShownChars);
        if (length < name.Length && char.IsSurrogatePair(name[length - 1], name[length]))
        {
            length--;
        }

        StringBuilder shown = new(length + 3);
        ReadOnlySpan<char> rest = name.AsSpan(0, length);
        while (!rest.IsEmpty)
        {
            // Each of these is one UTF-16 unit, and so is what fails to decode: a lone surrogate.
            bool escaped = Rune.DecodeFromUtf16(rest, out Rune rune, out int used) != OperationStatus.Done
                || Rune.IsControl(rune) || rune.Value is (>= 0x2028 and <= 0x202E) or (>= 0x2066 and <= 0x2069);
            _ = escaped
                ? shown.Append(CultureInfo.InvariantCulture, $"\\u{(int)rest[0]:X4}")
                : shown.Append(rest[..used]);
            rest = rest[used..];
        }

        return length < name.Length ? shown.Append("...").ToString() : shown.ToString();
    }
}
